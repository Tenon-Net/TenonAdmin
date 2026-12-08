using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;
using TenonAdmin.Workflow;

namespace TenonAdmin.Tests;

/// <summary>
/// 一人多部门 / 兼职归属（SysUserOrg）全链路测试：
/// 1. 用户 CRUD 读写、去重/剥离主机构、null 保留与 [] 清空语义；
/// 2. 按机构筛选分页/导出纳入兼职成员，同时主属机构数据范围边界与兼职差量权限不越权；
/// 3. DataScopeProvider 与 PermissionInsightService 合并主/兼职机构（及 OrgAndChildren 子孙树）；
/// 4. 机构与职位删除守卫拦住兼职占用，彻底删除用户时清理 SysUserOrg；
/// 5. Workflow PositionApproverProvider 与 OrgLeaderApproverProvider 兼职解析。
/// </summary>
public class UserSecondaryOrgTests
{
    private sealed class CustomFilterUserService(
        IRepository<SysUser> users,
        IRepository<SysOrg> orgs,
        IRepository<SysPosition> positions,
        IPasswordHasher hasher,
        IRbacService rbac,
        ISessionService sessions,
        ILoginLockService loginLock,
        ISecurityPolicyProvider policy,
        AdminSecurityOptions security,
        IPasswordHistoryService? passwordHistory = null,
        ISysUserExternalService? externalBindings = null,
        TimeProvider? time = null,
        AdminExcelOptions? excel = null,
        IAvatarUrlValidator? avatarValidator = null,
        IDataScopeContext? dataScope = null,
        ICurrentUser? currentUser = null,
        ISensitiveFieldMasker? sensitiveMasker = null,
        IPermissionProvider? permissionProvider = null)
        : UserService(users, orgs, positions, hasher, rbac, sessions, loginLock, policy, security, passwordHistory, externalBindings, time, excel, avatarValidator, dataScope, currentUser, sensitiveMasker, permissionProvider)
    {
        protected override ISugarQueryable<UserItem> BuildListQuery(UserPageInput input, List<long>? holders) =>
            base.BuildListQuery(input, holders).Where(u => u.Account != "sec-hidden");
    }
    private static HttpClient WithToken(HttpClient c, string token)
    {
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    private static async Task<(string account, string password)> SeedUserWithRoleAsync(
        AdminAppFactory f,
        long[] menuIds,
        long? orgId,
        DataScopeType scopeType,
        IReadOnlyCollection<UserSecondaryOrgInput>? secondaryOrgs = null)
    {
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var roles = sp.GetRequiredService<IRepository<SysRole>>();
        var rbac = sp.GetRequiredService<IRbacService>();
        var users = sp.GetRequiredService<IUserService>();

        var role = new SysRole
        {
            Name = "多部门测试角色",
            Code = "multi-org-" + Guid.NewGuid().ToString("N")[..12],
            Enabled = true,
        };
        await roles.InsertAsync(role);
        await rbac.SetRoleMenusAsync(role.Id, menuIds);
        await rbac.SetRoleDataScopeAsync(role.Id, scopeType);

        var account = "multi-op-" + Guid.NewGuid().ToString("N")[..12];
        const string password = "MultiOrg@123456";
        await users.AddAsync(new AddUserInput
        {
            Account = account,
            Password = password,
            Name = "多部门操作员",
            OrgId = orgId,
            Enabled = true,
            RoleIds = [role.Id],
            SecondaryOrgs = secondaryOrgs,
        });
        return (account, password);
    }

    [Fact]
    public async Task User_crud_roundtrip_hydrates_dedups_preserves_on_null_and_clears_on_empty()
    {
        using var f = new AdminAppFactory();
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var userService = sp.GetRequiredService<IUserService>();
        var orgRepo = sp.GetRequiredService<IRepository<SysOrg>>();
        var posRepo = sp.GetRequiredService<IRepository<SysPosition>>();

        var orgMain = new SysOrg { ParentId = 0, Name = "主部门", Code = "morg-" + Guid.NewGuid().ToString("N")[..8], Enabled = true };
        var orgSecA = new SysOrg { ParentId = 0, Name = "兼职A", Code = "sorga-" + Guid.NewGuid().ToString("N")[..8], Enabled = true };
        var orgSecB = new SysOrg { ParentId = 0, Name = "兼职B", Code = "sorgb-" + Guid.NewGuid().ToString("N")[..8], Enabled = true };
        await orgRepo.InsertRangeAsync([orgMain, orgSecA, orgSecB]);

        var posLead = new SysPosition { Name = "兼职负责人", Code = "posl-" + Guid.NewGuid().ToString("N")[..8], Enabled = true };
        await posRepo.InsertAsync(posLead);

        // 创建时提交重复 orgSecA 与与主机构 orgMain 相同的项 → 自动剥离主机构并去重
        var added = await userService.AddAsync(new AddUserInput
        {
            Account = "sec-roundtrip",
            Password = "User@123456",
            Name = "双部门测试",
            OrgId = orgMain.Id,
            SecondaryOrgs =
            [
                new UserSecondaryOrgInput { OrgId = orgMain.Id, PositionId = posLead.Id },
                new UserSecondaryOrgInput { OrgId = orgSecA.Id, PositionId = posLead.Id },
                new UserSecondaryOrgInput { OrgId = orgSecA.Id, PositionId = null },
                new UserSecondaryOrgInput { OrgId = orgSecB.Id, PositionId = null },
            ],
            Enabled = true,
        });

        var detail = await userService.GetAsync(added.Id);
        Assert.Equal(2, detail.SecondaryOrgs.Count);
        Assert.Equal(orgSecA.Id, detail.SecondaryOrgs[0].OrgId);
        Assert.Equal("兼职A", detail.SecondaryOrgs[0].OrgName);
        Assert.Equal(posLead.Id, detail.SecondaryOrgs[0].PositionId);
        Assert.Equal("兼职负责人", detail.SecondaryOrgs[0].PositionName);
        Assert.Equal(orgSecB.Id, detail.SecondaryOrgs[1].OrgId);
        Assert.Null(detail.SecondaryOrgs[1].PositionId);

        // 分页批量水合验证
        var page = await userService.PageAsync(new UserPageInput { Account = "sec-roundtrip", Current = 1, Size = 10 });
        var row = Assert.Single(page.Items);
        Assert.Equal(2, row.SecondaryOrgs.Count);

        // UpdateAsync 传 SecondaryOrgs = null → 保留既有兼职归属
        await userService.UpdateAsync(added.Id, new UpdateUserInput
        {
            Name = "双部门已改名",
            OrgId = orgMain.Id,
            Enabled = true,
            SecondaryOrgs = null,
        });
        var preserved = await userService.GetAsync(added.Id);
        Assert.Equal(2, preserved.SecondaryOrgs.Count);

        // UpdateAsync 传空列表 [] → 显式清空全部兼职归属
        await userService.UpdateAsync(added.Id, new UpdateUserInput
        {
            Name = "双部门清空",
            OrgId = orgMain.Id,
            Enabled = true,
            SecondaryOrgs = [],
        });
        var cleared = await userService.GetAsync(added.Id);
        Assert.Empty(cleared.SecondaryOrgs);
    }

    [Fact]
    public async Task Org_filter_includes_secondary_members_while_scope_guards_remain_anchored_to_primary_org()
    {
        using var f = new AdminAppFactory();
        long orgHqId, orgBranchAId, orgBranchBId, hqExecId;
        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var orgRepo = sp.GetRequiredService<IRepository<SysOrg>>();
            var users = sp.GetRequiredService<IUserService>();

            var hq = new SysOrg { ParentId = 0, Name = "总部", Code = "hq-" + Guid.NewGuid().ToString("N")[..8], Enabled = true };
            var branchA = new SysOrg { ParentId = 0, Name = "华东分部", Code = "bra-" + Guid.NewGuid().ToString("N")[..8], Enabled = true };
            var branchB = new SysOrg { ParentId = 0, Name = "华南分部", Code = "brb-" + Guid.NewGuid().ToString("N")[..8], Enabled = true };
            await orgRepo.InsertRangeAsync([hq, branchA, branchB]);
            orgHqId = hq.Id;
            orgBranchAId = branchA.Id;
            orgBranchBId = branchB.Id;

            // 总部高管：主机构 = 总部，兼职 = 华东分部
            hqExecId = (await users.AddAsync(new AddUserInput
            {
                Account = "hq-exec-1",
                Password = "User@123456",
                Name = "总部兼职高管",
                OrgId = orgHqId,
                SecondaryOrgs = [new UserSecondaryOrgInput { OrgId = orgBranchAId }],
                Enabled = true,
            })).Id;
        }

        // 超管按 OrgId = 华东分部 筛选 → 命中主属总部但兼职华东分部的高管
        var superClient = f.CreateClient();
        WithToken(superClient, await superClient.LoginToken("superAdmin", "Test@123456"));
        var filteredItems = (await (await superClient.GetAsync($"/api/v1/sys/user/page?OrgId={orgBranchAId}")).ReadEnvelope())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(filteredItems, x => x.GetProperty("account").GetString() == "hq-exec-1");

        // 华东分部受限管理员：不得编辑/篡改主机构在总部的兼职高管，也不得为本分部员工追加华南分部兼职
        var (branchAdminAcc, branchAdminPwd) = await SeedUserWithRoleAsync(f, [11, 12, 50, 51], orgBranchAId, DataScopeType.Org);
        var branchClient = f.CreateClient();
        WithToken(branchClient, await branchClient.LoginToken(branchAdminAcc, branchAdminPwd));

        var editHqResp = await branchClient.PutJson($"/api/v1/sys/user/{hqExecId}", new
        {
            name = "越权改名",
            orgId = orgHqId,
            enabled = true,
            roleIds = Array.Empty<long>(),
        });
        Assert.Equal((int)ErrorCode.OrgOutOfScope, (await editHqResp.ReadEnvelope()).GetProperty("code").GetInt32());

        // 本分部新建员工：追加华南分部(超出华东管理员范围)兼职应被拒绝；仅挂华东分部主属后后续不得擅加华南兼职
        var addResp = await branchClient.PostJson("/api/v1/sys/user", new
        {
            account = "branch-staff-ok",
            password = "User@123456",
            name = "华东员工",
            orgId = orgBranchAId,
            enabled = true,
            roleIds = Array.Empty<long>(),
        });
        var staffId = (await addResp.ReadEnvelope()).GetProperty("data").GetProperty("id").GetInt64();

        var addOutSecResp = await branchClient.PutJson($"/api/v1/sys/user/{staffId}", new
        {
            name = "华东员工",
            orgId = orgBranchAId,
            secondaryOrgs = new[] { new { orgId = orgBranchBId, positionId = (long?)null } },
            enabled = true,
            roleIds = Array.Empty<long>(),
        });
        Assert.Equal((int)ErrorCode.OrgOutOfScope, (await addOutSecResp.ReadEnvelope()).GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task DataScope_and_PermissionInsight_include_secondary_orgs_and_descendants()
    {
        using var f = new AdminAppFactory();
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var orgRepo = sp.GetRequiredService<IRepository<SysOrg>>();
        var rbac = sp.GetRequiredService<IRbacService>();
        var roles = sp.GetRequiredService<IRepository<SysRole>>();
        var users = sp.GetRequiredService<IUserService>();
        var scopeProvider = sp.GetRequiredService<IDataScopeProvider>();
        var insight = sp.GetRequiredService<IPermissionInsightService>();

        var orgPrimary = new SysOrg { ParentId = 0, Name = "主中心", Code = "pri-" + Guid.NewGuid().ToString("N")[..8], Enabled = true };
        var orgSecRoot = new SysOrg { ParentId = 0, Name = "兼职分部", Code = "secr-" + Guid.NewGuid().ToString("N")[..8], Enabled = true };
        await orgRepo.InsertRangeAsync([orgPrimary, orgSecRoot]);
        var orgSecChild = new SysOrg { ParentId = orgSecRoot.Id, Name = "兼职子科", Code = "secc-" + Guid.NewGuid().ToString("N")[..8], Enabled = true };
        await orgRepo.InsertAsync(orgSecChild);

        var roleOrg = new SysRole { Name = "本机构角色", Code = "rorg-" + Guid.NewGuid().ToString("N")[..8], Enabled = true };
        var roleTree = new SysRole { Name = "本及以下角色", Code = "rtree-" + Guid.NewGuid().ToString("N")[..8], Enabled = true };
        await roles.InsertRangeAsync([roleOrg, roleTree]);
        await rbac.SetRoleDataScopeAsync(roleOrg.Id, DataScopeType.Org);
        await rbac.SetRoleDataScopeAsync(roleTree.Id, DataScopeType.OrgAndChildren);

        var userId = (await users.AddAsync(new AddUserInput
        {
            Account = "scope-sec-u1",
            Password = "User@123456",
            Name = "双部门范围用户",
            OrgId = orgPrimary.Id,
            RoleIds = [roleOrg.Id],
            SecondaryOrgs = [new UserSecondaryOrgInput { OrgId = orgSecRoot.Id }],
            Enabled = true,
        })).Id;

        var orgOnlyScope = await scopeProvider.ResolveAsync(userId);
        Assert.False(orgOnlyScope.IsUnrestricted);
        Assert.Contains(orgPrimary.Id, orgOnlyScope.OrgIds);
        Assert.Contains(orgSecRoot.Id, orgOnlyScope.OrgIds);
        Assert.DoesNotContain(orgSecChild.Id, orgOnlyScope.OrgIds);

        // 切换角色为 OrgAndChildren → 主机构 + 兼职机构及其子科全部命中，且 PermissionInsight 一致
        await users.UpdateAsync(userId, new UpdateUserInput
        {
            Name = "双部门范围用户",
            OrgId = orgPrimary.Id,
            RoleIds = [roleTree.Id],
            Enabled = true,
        });

        var treeScope = await scopeProvider.ResolveAsync(userId);
        Assert.Contains(orgPrimary.Id, treeScope.OrgIds);
        Assert.Contains(orgSecRoot.Id, treeScope.OrgIds);
        Assert.Contains(orgSecChild.Id, treeScope.OrgIds);

        var trace = await insight.InspectUserAsync(userId);
        Assert.Contains(orgPrimary.Id, trace.VisibleOrgIds);
        Assert.Contains(orgSecRoot.Id, trace.VisibleOrgIds);
        Assert.Contains(orgSecChild.Id, trace.VisibleOrgIds);
    }

    [Fact]
    public async Task Delete_guards_block_referenced_secondary_org_and_position_while_purge_cleans_links()
    {
        using var f = new AdminAppFactory();
        long orgId, posId, userId;
        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var orgRepo = sp.GetRequiredService<IRepository<SysOrg>>();
            var posRepo = sp.GetRequiredService<IRepository<SysPosition>>();
            var userService = sp.GetRequiredService<IUserService>();
            var orgService = sp.GetRequiredService<IOrgService>();
            var posService = sp.GetRequiredService<IPositionService>();

            var secOrg = new SysOrg { ParentId = 0, Name = "被兼职部门", Code = "delo-" + Guid.NewGuid().ToString("N")[..8], Enabled = true };
            var secPos = new SysPosition { Name = "被兼职岗位", Code = "delp-" + Guid.NewGuid().ToString("N")[..8], Enabled = true };
            await orgRepo.InsertAsync(secOrg);
            await posRepo.InsertAsync(secPos);
            orgId = secOrg.Id;
            posId = secPos.Id;

            userId = (await userService.AddAsync(new AddUserInput
            {
                Account = "del-guard-sec",
                Password = "User@123456",
                Name = "占位兼职用户",
                OrgId = null,
                SecondaryOrgs = [new UserSecondaryOrgInput { OrgId = orgId, PositionId = posId }],
                Enabled = true,
            })).Id;

            var orgEx = await Assert.ThrowsAsync<AdminException>(() => orgService.DeleteAsync(orgId));
            Assert.Equal(ErrorCode.OrgHasUsers, orgEx.Code);

            var posEx = await Assert.ThrowsAsync<AdminException>(() => posService.DeleteAsync(posId));
            Assert.Equal(ErrorCode.PositionHasUsers, posEx.Code);

            // 软删用户后不再拦截未删除用户校验；经回收站彻底删除用户时物理清理 SysUserOrg
            await userService.DeleteAsync(userId);
            await posService.DeleteAsync(posId);
            await orgService.DeleteAsync(orgId);
        }

        var superClient = f.CreateClient();
        WithToken(superClient, await superClient.LoginToken("superAdmin", "Test@123456"));
        var purgeResp = await superClient.DeleteAsync($"/api/v1/sys/recycle/user/{userId}");
        Assert.Equal(HttpStatusCode.OK, purgeResp.StatusCode);

        using var verifyScope = f.Services.CreateScope();
        var leftover = await verifyScope.ServiceProvider.GetRequiredService<IRepository<SysUserOrg>>()
            .AsQueryable().ClearFilter<ISoftDelete>().Where(uo => uo.UserId == userId).CountAsync();
        Assert.Equal(0, leftover);
    }

    [Fact]
    public async Task Workflow_position_and_org_leader_providers_resolve_secondary_orgs()
    {
        using var wf = new WorkflowAppFactory();
        using var scope = wf.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var orgRepo = sp.GetRequiredService<IRepository<SysOrg>>();
        var posRepo = sp.GetRequiredService<IRepository<SysPosition>>();
        var userService = sp.GetRequiredService<IUserService>();

        var leaderPrimary = (await userService.AddAsync(new AddUserInput { Account = "wf-lead-pri", Password = "User@123456", Name = "主部门领导", Enabled = true })).Id;
        var leaderSec = (await userService.AddAsync(new AddUserInput { Account = "wf-lead-sec", Password = "User@123456", Name = "兼职部门领导", Enabled = true })).Id;

        var orgPrimary = new SysOrg { ParentId = 0, Name = "WF主部", Code = "wfp-" + Guid.NewGuid().ToString("N")[..8], Enabled = true, LeaderUserId = leaderPrimary };
        var orgSec = new SysOrg { ParentId = 0, Name = "WF兼部", Code = "wfs-" + Guid.NewGuid().ToString("N")[..8], Enabled = true, LeaderUserId = leaderSec };
        await orgRepo.InsertRangeAsync([orgPrimary, orgSec]);

        var posReview = new SysPosition { Name = "审批专员", Code = "wfpos-" + Guid.NewGuid().ToString("N")[..8], Enabled = true };
        await posRepo.InsertAsync(posReview);

        // userExplicitSec 在 orgSec 显式兼职 posReview；userInheritSec 主岗位是 posReview 且兼职在 orgSec(无兼职岗位)
        var userExplicitSec = (await userService.AddAsync(new AddUserInput
        {
            Account = "wf-pos-sec-1",
            Password = "User@123456",
            Name = "显式兼职岗",
            OrgId = orgPrimary.Id,
            SecondaryOrgs = [new UserSecondaryOrgInput { OrgId = orgSec.Id, PositionId = posReview.Id }],
            Enabled = true,
        })).Id;
        var userInheritSec = (await userService.AddAsync(new AddUserInput
        {
            Account = "wf-pos-sec-2",
            Password = "User@123456",
            Name = "兼部继承主岗",
            OrgId = orgPrimary.Id,
            PositionId = posReview.Id,
            SecondaryOrgs = [new UserSecondaryOrgInput { OrgId = orgSec.Id }],
            Enabled = true,
        })).Id;

        var resolver = sp.GetRequiredService<IApproverResolver>();
        var posParams = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            $$"""{"positionId": {{posReview.Id}}, "orgId": {{orgSec.Id}}}""")!;
        var posResolved = await resolver.ResolveAsync(ApproverProviderKeys.Position, new ApproverResolveContext
        {
            InitiatorUserId = userExplicitSec,
            InitiatorOrgId = orgPrimary.Id,
            Params = posParams,
        });
        Assert.Contains(userExplicitSec, posResolved);
        Assert.Contains(userInheritSec, posResolved);

        // 默认不传 includeSecondaryOrgs → 仅解析主属机构负责人（向后兼容）
        var primaryOnly = await resolver.ResolveAsync(ApproverProviderKeys.OrgLeader, new ApproverResolveContext
        {
            InitiatorUserId = userExplicitSec,
            InitiatorOrgId = orgPrimary.Id,
        });
        Assert.Equal([leaderPrimary], primaryOnly);

        // 传入 includeSecondaryOrgs: true → 合并解析主机构与兼职机构负责人
        var withSecParams = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            """{"includeSecondaryOrgs": true}""")!;
        var mergedLeaders = await resolver.ResolveAsync(ApproverProviderKeys.OrgLeader, new ApproverResolveContext
        {
            InitiatorUserId = userExplicitSec,
            InitiatorOrgId = orgPrimary.Id,
            Params = withSecParams,
        });
        Assert.Equal([leaderPrimary, leaderSec], mergedLeaders);
    }

    [Fact]
    public async Task BuildListQuery_override_still_applies_to_page_and_export_with_secondary_org_members()
    {
        using var f = new AdminAppFactory
        {
            Overrides = s => s.Replace(ServiceDescriptor.Scoped<IUserService, CustomFilterUserService>()),
        };
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var orgRepo = sp.GetRequiredService<IRepository<SysOrg>>();
        var userService = sp.GetRequiredService<IUserService>();

        var orgMain = new SysOrg { ParentId = 0, Name = "覆写主机构", Code = "ovm-" + Guid.NewGuid().ToString("N")[..8], Enabled = true };
        var orgSec = new SysOrg { ParentId = 0, Name = "覆写兼职机构", Code = "ovs-" + Guid.NewGuid().ToString("N")[..8], Enabled = true };
        await orgRepo.InsertRangeAsync([orgMain, orgSec]);

        await userService.AddAsync(new AddUserInput
        {
            Account = "sec-visible",
            Password = "User@123456",
            Name = "可见兼职",
            OrgId = orgMain.Id,
            SecondaryOrgs = [new UserSecondaryOrgInput { OrgId = orgSec.Id }],
            Enabled = true,
        });
        await userService.AddAsync(new AddUserInput
        {
            Account = "sec-hidden",
            Password = "User@123456",
            Name = "应被子类覆写过滤的兼职",
            OrgId = orgMain.Id,
            SecondaryOrgs = [new UserSecondaryOrgInput { OrgId = orgSec.Id }],
            Enabled = true,
        });

        var page = await userService.PageAsync(new UserPageInput { OrgId = orgSec.Id, Current = 1, Size = 10 });
        Assert.Collection(page.Items, u => Assert.Equal("sec-visible", u.Account));

        var exported = await userService.ExportAsync(new UserPageInput { OrgId = orgSec.Id });
        Assert.Collection(exported, u => Assert.Equal("sec-visible", u.Account));
    }
}
