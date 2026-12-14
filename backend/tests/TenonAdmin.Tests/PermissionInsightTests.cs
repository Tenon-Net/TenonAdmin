using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Tests;

/// <summary>
/// 权限洞察工作台与角色矩阵批量授权契约测试：
/// 覆盖多角色正向合并与独占贡献、数据范围机构溯源、菜单反向溯源、非超管数据范围隔离、全局健康度以及矩阵批量保存事务与缓存失效。
/// </summary>
public class PermissionInsightTests
{
    private static HttpClient WithToken(HttpClient c, string token)
    {
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    [Fact]
    public async Task InspectUser_ComputesExclusiveMenus_OrgHits_AndDiagnostics()
    {
        using var f = new AdminAppFactory();
        long userId, roleAId, roleBId, roleCId, roleDisabledId;
        const long orgTech = 3;
        const long orgHr = 7;

        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var roles = sp.GetRequiredService<IRepository<SysRole>>();
            var rbac = sp.GetRequiredService<IRbacService>();
            var users = sp.GetRequiredService<IUserService>();

            var rA = new SysRole { Name = "角色A", Code = "ra-" + Guid.CreateVersion7().ToString("N")[..6], Enabled = true };
            var rB = new SysRole { Name = "角色B", Code = "rb-" + Guid.CreateVersion7().ToString("N")[..6], Enabled = true };
            var rC = new SysRole { Name = "角色C", Code = "rc-" + Guid.CreateVersion7().ToString("N")[..6], Enabled = true };
            var rOff = new SysRole { Name = "停用角色", Code = "roff-" + Guid.CreateVersion7().ToString("N")[..6], Enabled = false };
            await roles.InsertAsync(rA);
            await roles.InsertAsync(rB);
            await roles.InsertAsync(rC);
            await roles.InsertAsync(rOff);
            roleAId = rA.Id; roleBId = rB.Id; roleCId = rC.Id; roleDisabledId = rOff.Id;

            // A 独占 11(用户分页), A/B 共有 12(用户新增), B 独占 13(机构列表), C 仅贡献 14(职位分页), 停用角色贡献 31
            await rbac.SetRoleMenusAsync(roleAId, [11, 12]);
            await rbac.SetRoleMenusAsync(roleBId, [12, 13]);
            await rbac.SetRoleMenusAsync(roleCId, [14]);
            await rbac.SetRoleMenusAsync(roleDisabledId, [31]);

            await rbac.SetRoleDataScopeAsync(roleAId, DataScopeType.Org);
            await rbac.SetRoleDataScopeAsync(roleBId, DataScopeType.Custom, [orgHr]);
            await rbac.SetRoleDataScopeAsync(roleCId, DataScopeType.Org);

            var created = await users.AddAsync(new AddUserInput
            {
                Account = "trace-" + Guid.CreateVersion7().ToString("N")[..6],
                Password = "Trace@123456",
                Name = "多角色测试用户",
                Enabled = true,
                OrgId = orgTech,
                RoleIds = [roleAId, roleBId, roleCId, roleDisabledId],
            });
            userId = created.Id;
        }

        using (var scope = f.Services.CreateScope())
        {
            var insight = scope.ServiceProvider.GetRequiredService<IPermissionInsightService>();
            var trace = await insight.InspectUserAsync(userId);

            // 生效菜单 = 启用角色合集 {11, 12, 13, 14}, 不含停用角色的 31
            Assert.Equal([11L, 12L, 13L, 14L], trace.EffectiveMenuIds.OrderBy(x => x).ToArray());

            var detailA = trace.Roles.Single(r => r.RoleId == roleAId);
            var detailB = trace.Roles.Single(r => r.RoleId == roleBId);
            var detailOff = trace.Roles.Single(r => r.RoleId == roleDisabledId);
            Assert.Equal([11L], detailA.ExclusiveMenuIds);
            Assert.Equal([13L], detailB.ExclusiveMenuIds);
            Assert.Empty(detailOff.ExclusiveMenuIds);

            Assert.False(trace.IsScopeUnrestricted);
            Assert.Contains(orgTech, trace.VisibleOrgIds);
            Assert.Contains(orgHr, trace.VisibleOrgIds);
            var techHit = trace.OrgHits.Single(h => h.OrgId == orgTech);
            Assert.Contains(roleAId, techHit.SourceRoleIds);
            Assert.Contains(roleCId, techHit.SourceRoleIds);
            Assert.Contains(nameof(DataScopeType.Org), techHit.RuleKinds);

            Assert.Contains(trace.Diagnostics, d => d.Code == "user.multiRoleOverlap" && d.Count == 3);
            Assert.Contains(trace.Diagnostics, d => d.Code == "user.disabledRolesAttached" && d.Count == 1);
            Assert.Contains(trace.Diagnostics, d => d.Code == "user.roleExclusiveContribution");
        }
    }

    [Fact]
    public async Task InspectMenu_ReturnsGrantingRoles_ExcludesDisabledRoleHolders_AndCountsSuperAdmin()
    {
        using var f = new AdminAppFactory();
        long enabledRoleId, disabledRoleId;
        const long targetMenuId = 130;   // GET:/api/v1/sys/user/export

        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var roles = sp.GetRequiredService<IRepository<SysRole>>();
            var rbac = sp.GetRequiredService<IRbacService>();
            var users = sp.GetRequiredService<IUserService>();

            var rOn = new SysRole { Name = "导出启用角色", Code = "exp-on-" + Guid.CreateVersion7().ToString("N")[..6], Enabled = true };
            var rOff = new SysRole { Name = "导出停用角色", Code = "exp-off-" + Guid.CreateVersion7().ToString("N")[..6], Enabled = false };
            await roles.InsertAsync(rOn);
            await roles.InsertAsync(rOff);
            enabledRoleId = rOn.Id;
            disabledRoleId = rOff.Id;

            await rbac.SetRoleMenusAsync(enabledRoleId, [targetMenuId]);
            await rbac.SetRoleMenusAsync(disabledRoleId, [targetMenuId]);

            await users.AddAsync(new AddUserInput
            {
                Account = "exp-u1-" + Guid.CreateVersion7().ToString("N")[..6],
                Password = "User1@123456",
                Name = "有效导出用户",
                Enabled = true,
                OrgId = 3,
                RoleIds = [enabledRoleId],
            });
            await users.AddAsync(new AddUserInput
            {
                Account = "exp-u2-" + Guid.CreateVersion7().ToString("N")[..6],
                Password = "User2@123456",
                Name = "停用角色用户",
                Enabled = true,
                OrgId = 3,
                RoleIds = [disabledRoleId],
            });
        }

        var c = f.CreateClient();
        WithToken(c, await c.LoginToken("superAdmin", "Test@123456"));
        var env = await (await c.GetAsync($"/api/v1/sys/rbac/insight/menu/{targetMenuId}")).ReadEnvelope();
        Assert.Equal(0, env.GetProperty("code").GetInt32());

        var data = env.GetProperty("data");
        var roleIds = data.GetProperty("grantingRoles").EnumerateArray().Select(x => x.GetProperty("id").GetInt64()).ToList();
        Assert.Contains(enabledRoleId, roleIds);
        Assert.Contains(disabledRoleId, roleIds);

        var holderAccounts = data.GetProperty("holders").EnumerateArray().Select(x => x.GetProperty("name").GetString()).ToList();
        Assert.Contains("有效导出用户", holderAccounts);
        Assert.DoesNotContain("停用角色用户", holderAccounts);
        Assert.True(data.GetProperty("superAdminCount").GetInt32() >= 1);
    }

    [Fact]
    public async Task NonSuperAdmin_Insight_RespectsOrgDataScope()
    {
        const long orgTech = 3;
        const long orgHr = 7;
        const long targetMenuId = 130;
        using var f = new AdminAppFactory();
        long hrUserId, opRoleId;
        string scopedAccount;

        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var roles = sp.GetRequiredService<IRepository<SysRole>>();
            var rbac = sp.GetRequiredService<IRbacService>();
            var users = sp.GetRequiredService<IUserService>();

            var opRole = new SysRole { Name = "分支洞察员", Code = "in-op-" + Guid.CreateVersion7().ToString("N")[..6], Enabled = true };
            await roles.InsertAsync(opRole);
            opRoleId = opRole.Id;
            await rbac.SetRoleMenusAsync(opRole.Id, [159, 160, 161, 162, 163, targetMenuId]);
            await rbac.SetRoleDataScopeAsync(opRole.Id, DataScopeType.Org);

            scopedAccount = "in-tech-" + Guid.CreateVersion7().ToString("N")[..6];
            await users.AddAsync(new AddUserInput
            {
                Account = scopedAccount,
                Password = "Scoped@123456",
                Name = "技术部洞察员",
                Enabled = true,
                OrgId = orgTech,
                RoleIds = [opRole.Id],
            });

            var hrCreated = await users.AddAsync(new AddUserInput
            {
                Account = "in-hr-" + Guid.CreateVersion7().ToString("N")[..6],
                Password = "HrUser@123456",
                Name = "人事部机密用户",
                Enabled = true,
                OrgId = orgHr,
                RoleIds = [opRole.Id],
            });
            hrUserId = hrCreated.Id;
        }

        var c = f.CreateClient();
        WithToken(c, await c.LoginToken(scopedAccount, "Scoped@123456"));

        // 1) 正向直查越权机构用户 → OrgOutOfScope (42030)
        var userResp = await (await c.GetAsync($"/api/v1/sys/rbac/insight/user/{hrUserId}")).ReadEnvelope();
        Assert.Equal((int)ErrorCode.OrgOutOfScope, userResp.GetProperty("code").GetInt32());

        // 2) 反查菜单授权 → 仅返回技术部人员，人事部计入 hiddenHolderCount 且不泄露名单
        var menuResp = await (await c.GetAsync($"/api/v1/sys/rbac/insight/menu/{targetMenuId}")).ReadEnvelope();
        Assert.Equal(0, menuResp.GetProperty("code").GetInt32());
        var data = menuResp.GetProperty("data");
        var names = data.GetProperty("holders").EnumerateArray().Select(x => x.GetProperty("name").GetString()).ToList();
        Assert.Contains("技术部洞察员", names);
        Assert.DoesNotContain("人事部机密用户", names);
        Assert.True(data.GetProperty("hiddenHolderCount").GetInt32() >= 1);

        var page = await (await c.GetAsync($"/api/v1/sys/rbac/insight/users?roleId={opRoleId}")).ReadEnvelope();
        Assert.Equal(0, page.GetProperty("code").GetInt32());
        Assert.Equal(1, page.GetProperty("data").GetProperty("total").GetInt32());
        var visible = Assert.Single(page.GetProperty("data").GetProperty("items").EnumerateArray());
        Assert.Equal(scopedAccount, visible.GetProperty("account").GetString());
    }

    [Fact]
    public async Task SearchUsers_FiltersBeforePagingLargeRole_WithExpiredDisabledAndDeletedAssignments()
    {
        using var f = new AdminAppFactory();
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var insight = sp.GetRequiredService<IPermissionInsightService>();
        var roles = Enumerable.Range(0, 5).Select(i => new SysRole
        {
            Code = $"insight-page-{i}", Name = $"洞察分页角色{i}", Enabled = i != 0, IsDelete = i == 4,
        }).ToList();
        await sp.GetRequiredService<IRepository<SysRole>>().InsertRangeAsync(roles);
        var people = Enumerable.Range(0, 506).Select(i => new SysUser
        {
            Id = 710000 + i, Name = $"分页用户{i}", Account = $"insight-page-{i}",
            Enabled = i != 6, IsSuperAdmin = i == 7, IsDelete = i == 504, OrgId = 3,
        }).ToList();
        await sp.GetRequiredService<IRepository<SysUser>>().InsertRangeAsync(people);
        var past = DateTime.UtcNow.AddDays(-1);
        var future = DateTime.UtcNow.AddDays(1);
        // 角色筛选允许查停用角色的持有人，但该角色不参与活跃角色计数。
        var links = people.Select((u, i) => new SysUserRole
        {
            UserId = u.Id, RoleId = roles[0].Id, ExpiresAt = i == 505 ? past : null,
        }).ToList();
        foreach (var i in new[] { 0, 1, 2, 4 })
        {
            links.Add(new SysUserRole { UserId = people[i].Id, RoleId = roles[1].Id });
            links.Add(new SysUserRole { UserId = people[i].Id, RoleId = roles[2].Id });
            links.Add(new SysUserRole
            {
                UserId = people[i].Id, RoleId = roles[3].Id, IsDelete = i == 2,
                ExpiresAt = i == 1 ? past : future,
            });
        }
        links.Add(new SysUserRole { UserId = people[3].Id, RoleId = roles[4].Id });
        await sp.GetRequiredService<IRepository<SysUserRole>>().InsertRangeAsync(links);

        var input = new InsightUserQueryInput { Keyword = "insight-page-", RoleId = roles[0].Id, Size = 2 };
        var first = await insight.SearchUsersAsync(input with { Size = 3 });
        Assert.Equal(504, first.Total);
        Assert.Equal([3, 2, 2], first.Items.Select(u => u.ActiveRoleIds.Count).ToArray());
        Assert.DoesNotContain(roles[3].Id, first.Items[2].ActiveRoleIds);
        var overlap = await insight.SearchUsersAsync(input with { Filter = " Overlap ", Current = 2, Size = 1 });
        Assert.Equal(2, overlap.Total);
        Assert.Equal(people[4].Id, Assert.Single(overlap.Items).Id);
        var none = await insight.SearchUsersAsync(input with { Filter = "noRole", OrgId = 3 });
        Assert.Equal(498, none.Total);
        Assert.Equal([people[3].Id, people[5].Id], none.Items.Select(u => u.Id).ToArray());
        Assert.All(none.Items, u =>
        {
            Assert.Empty(u.ActiveRoleIds);
            Assert.Equal(roles[0].Id, Assert.Single(u.DisabledRoleIds));
        });
        var empty = await insight.SearchUsersAsync(input with { Filter = "overlap", Current = 3 });
        Assert.Equal(2, empty.Total);
        Assert.Empty(empty.Items);
    }

    [Fact]
    public async Task SetRoleMenusBatch_UpdatesAtomically_AndInvalidatesPermissionCache()
    {
        using var f = new AdminAppFactory();
        long role1Id, role2Id, holderUserId;
        string holderAccount;

        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var roles = sp.GetRequiredService<IRepository<SysRole>>();
            var rbac = sp.GetRequiredService<IRbacService>();
            var users = sp.GetRequiredService<IUserService>();

            var r1 = new SysRole { Name = "矩阵角色1", Code = "m1-" + Guid.CreateVersion7().ToString("N")[..6], Enabled = true };
            var r2 = new SysRole { Name = "矩阵角色2", Code = "m2-" + Guid.CreateVersion7().ToString("N")[..6], Enabled = true };
            await roles.InsertAsync(r1);
            await roles.InsertAsync(r2);
            role1Id = r1.Id;
            role2Id = r2.Id;

            await rbac.SetRoleMenusAsync(role1Id, [2]);
            await rbac.SetRoleMenusAsync(role2Id, [11]);

            holderAccount = "mat-u-" + Guid.CreateVersion7().ToString("N")[..6];
            holderUserId = (await users.AddAsync(new AddUserInput
            {
                Account = holderAccount,
                Password = "Matrix@123456",
                Name = "矩阵联动用户",
                Enabled = true,
                OrgId = 3,
                RoleIds = [role1Id],
            })).Id;

            // 预热权限缓存
            var perms = sp.GetRequiredService<IPermissionProvider>();
            var before = await perms.GetPermissionCodesAsync(holderUserId);
            Assert.Contains("GET:/api/v1/ping", before);
            Assert.DoesNotContain("GET:/api/v1/sys/role/page", before);
        }

        // 先测异常原子回滚：包含不存在的 roleId=999999 → 整批失败且 role1Id 授权未被修改
        using (var scope = f.Services.CreateScope())
        {
            var rbac = scope.ServiceProvider.GetRequiredService<IRbacService>();
            await Assert.ThrowsAsync<AdminException>(() => rbac.SetRoleMenusBatchAsync([
                new SetRoleMenusInput { RoleId = role1Id, MenuIds = [88] },
                new SetRoleMenusInput { RoleId = 999999L, MenuIds = [88] },
            ]));
            var role1AfterFail = (await rbac.GetRoleMenuIdsAsync(role1Id)).ToArray();
            Assert.Equal([2L], role1AfterFail);
        }

        // 正常批量保存：role1 换为 [88], role2 换为 [2, 89]
        using (var scope = f.Services.CreateScope())
        {
            var rbac = scope.ServiceProvider.GetRequiredService<IRbacService>();
            var perms = scope.ServiceProvider.GetRequiredService<IPermissionProvider>();
            await rbac.SetRoleMenusBatchAsync([
                new SetRoleMenusInput { RoleId = role1Id, MenuIds = [88] },
                new SetRoleMenusInput { RoleId = role2Id, MenuIds = [2, 89] },
            ]);

            var r1Menus = (await rbac.GetRoleMenuIdsAsync(role1Id)).ToArray();
            var r2Menus = (await rbac.GetRoleMenuIdsAsync(role2Id)).OrderBy(x => x).ToArray();
            Assert.Equal([88L], r1Menus);
            Assert.Equal([2L, 89L], r2Menus);

            var after = await perms.GetPermissionCodesAsync(holderUserId);
            Assert.Contains("GET:/api/v1/sys/role/page", after);
            Assert.DoesNotContain("GET:/api/v1/ping", after);
        }
    }

    [Fact]
    public async Task Overview_ReportsHealthFindings_AndSearchUsersFilters()
    {
        using var f = new AdminAppFactory();
        long idleRoleId;

        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var roles = sp.GetRequiredService<IRepository<SysRole>>();
            var users = sp.GetRequiredService<IUserService>();

            var idle = new SysRole { Name = "完全闲置角色", Code = "idle-" + Guid.CreateVersion7().ToString("N")[..6], Enabled = true };
            await roles.InsertAsync(idle);
            idleRoleId = idle.Id;

            await users.AddAsync(new AddUserInput
            {
                Account = "norole-" + Guid.CreateVersion7().ToString("N")[..6],
                Password = "NoRole@123456",
                Name = "无角色用户",
                Enabled = true,
                OrgId = 3,
                RoleIds = [],
            });
        }

        using (var scope = f.Services.CreateScope())
        {
            var insight = scope.ServiceProvider.GetRequiredService<IPermissionInsightService>();
            var overview = await insight.GetOverviewAsync();
            Assert.Contains(idleRoleId, overview.Health.UnusedRoleIds);
            Assert.True(overview.Health.UsersWithoutRoleCount >= 1);
            Assert.NotEmpty(overview.Menus);
            Assert.NotEmpty(overview.Orgs);

            var noRolePage = await insight.SearchUsersAsync(new InsightUserQueryInput { Filter = "noRole", Current = 1, Size = 50 });
            Assert.Contains(noRolePage.Items, u => u.Name == "无角色用户");
        }
    }

    [Fact]
    public async Task InspectMenu_DisabledMenu_ReportsZeroActiveHolders_AndExcludesDisabledHighSens()
    {
        using var f = new AdminAppFactory();
        long disabledMenuId, roleId;

        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var menus = sp.GetRequiredService<IRepository<SysMenu>>();
            var roles = sp.GetRequiredService<IRepository<SysRole>>();
            var rbac = sp.GetRequiredService<IRbacService>();
            var users = sp.GetRequiredService<IUserService>();

            var disabledHighSens = new SysMenu
            {
                ParentId = 87,
                Type = MenuType.Button,
                Title = "停用高敏按钮",
                Permission = "PUT:/api/v1/sys/role/menus/batch",
                Sort = 99,
                Enabled = false,
                Visible = true,
            };
            await menus.InsertAsync(disabledHighSens);
            disabledMenuId = disabledHighSens.Id;

            var r = new SysRole { Name = "持停用节点角色", Code = "dis-m-" + Guid.CreateVersion7().ToString("N")[..6], Enabled = true };
            await roles.InsertAsync(r);
            roleId = r.Id;
            await rbac.SetRoleMenusAsync(roleId, [disabledMenuId]);

            await users.AddAsync(new AddUserInput
            {
                Account = "dism-u-" + Guid.CreateVersion7().ToString("N")[..6],
                Password = "DisMenu@123456",
                Name = "挂载停用按钮用户",
                Enabled = true,
                OrgId = 3,
                RoleIds = [roleId],
            });
        }

        using (var scope = f.Services.CreateScope())
        {
            var insight = scope.ServiceProvider.GetRequiredService<IPermissionInsightService>();
            var trace = await insight.InspectMenuAsync(disabledMenuId);

            Assert.Equal(0, trace.Menu.GrantingRoleCount);
            Assert.Equal(0, trace.TotalActiveHolderCount);
            Assert.Empty(trace.Holders);
            Assert.Contains(trace.GrantingRoles, r => r.Id == roleId);

            var overview = await insight.GetOverviewAsync();
            Assert.DoesNotContain(disabledMenuId, overview.Health.HighSensitivityMenuIds);
        }
    }

    [Fact]
    public async Task SetRoleMenusBatch_RejectsInvalidMenuIds_AndChunksLargeMultiRoleBatch()
    {
        using var f = new AdminAppFactory();
        var roleIds = new List<long>();
        List<long> allMenuIds;

        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var roles = sp.GetRequiredService<IRepository<SysRole>>();
            var menus = sp.GetRequiredService<IRepository<SysMenu>>();

            allMenuIds = await menus.AsQueryable().Select(m => m.Id).ToListAsync();
            for (var i = 0; i < 4; i++)
            {
                var r = new SysRole { Name = $"大批量角色{i}", Code = $"chunk-{i}-{Guid.CreateVersion7():N}"[..16], Enabled = true };
                await roles.InsertAsync(r);
                roleIds.Add(r.Id);
            }
        }

        using (var scope = f.Services.CreateScope())
        {
            var rbac = scope.ServiceProvider.GetRequiredService<IRbacService>();

            var ex = await Assert.ThrowsAsync<AdminException>(() => rbac.SetRoleMenusBatchAsync([
                new SetRoleMenusInput { RoleId = roleIds[0], MenuIds = [999999999L] },
            ]));
            Assert.Equal(ErrorCode.MenuNotFound, ex.Code);

            // 4 个角色 × 全量菜单 (> 400 行关联) 验证 PageSize(200) 分批写入完整生效
            var batch = roleIds.Select(rid => new SetRoleMenusInput { RoleId = rid, MenuIds = allMenuIds }).ToList();
            await rbac.SetRoleMenusBatchAsync(batch);

            var saved = await rbac.GetRoleMenuIdsAsync(roleIds[3]);
            Assert.Equal(allMenuIds.Count, saved.Count);
        }
    }
}
