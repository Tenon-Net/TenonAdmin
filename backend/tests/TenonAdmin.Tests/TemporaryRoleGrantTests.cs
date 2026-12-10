using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;
using TenonAdmin.Workflow;

namespace TenonAdmin.Tests;

/// <summary>
/// 临时角色授权（<see cref="SysUserRole.ExpiresAt"/>）全链路回归测试：
/// 覆盖时间校验、HTTP 路由鉴权、DataScopeProvider、MenuService、UserService 过滤/详情、
/// PermissionInsight 溯源与过期剔除、缓存 TTL 截断、Workflow 角色审批人与抄送节点，
/// 以及旧接口保底不升格和防越权续期约束。
/// </summary>
public class TemporaryRoleGrantTests
{
    private static HttpClient WithToken(HttpClient c, string token)
    {
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    [Fact]
    public async Task Past_or_current_expiry_is_rejected_across_user_role_and_rbac_apis()
    {
        var clock = new ControlledUtcClock(DateTimeOffset.UtcNow);
        using var f = new AdminAppFactory
        {
            Overrides = services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
            },
        };
        var admin = WithToken(f.CreateClient(), await f.CreateClient().LoginToken("superAdmin", "Test@123456"));

        var roleId = (await (await admin.PostJson("/api/v1/sys/role/add", new
        {
            name = "临时测试角色",
            code = "tmp_val_" + Guid.CreateVersion7().ToString("N")[..6],
            sort = 1,
            enabled = true,
        })).ReadEnvelope()).GetProperty("data").GetInt64();

        var pastUtc = clock.GetUtcNow().UtcDateTime.AddMinutes(-1);
        var nowUtc = clock.GetUtcNow().UtcDateTime;

        // 1. 新增用户携带过期时间 <= now 被拒绝
        var addRes = await (await admin.PostJson("/api/v1/sys/user", new
        {
            account = "tmp_invalid_u1",
            password = "Test@123456",
            name = "用户1",
            enabled = true,
            roleAssignments = new[] { new { roleId, expiresAt = pastUtc } },
        })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.RoleGrantExpiryInvalid, addRes.GetProperty("code").GetInt32());

        // 2. 创建合法用户，再通过 PUT /api/v1/sys/user/{id} 与 PUT /api/v1/sys/role/users 校验
        var createOk = await (await admin.PostJson("/api/v1/sys/user", new
        {
            account = "tmp_valid_u1",
            password = "Test@123456",
            name = "合法用户",
            enabled = true,
            roleIds = Array.Empty<long>(),
        })).ReadEnvelope();
        Assert.Equal(0, createOk.GetProperty("code").GetInt32());
        var userId = createOk.GetProperty("data").GetProperty("id").GetInt64();

        var updRes = await (await admin.PutJson($"/api/v1/sys/user/{userId}", new
        {
            name = "合法用户",
            enabled = true,
            roleAssignments = new[] { new { roleId, expiresAt = nowUtc } },
        })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.RoleGrantExpiryInvalid, updRes.GetProperty("code").GetInt32());

        var roleUsersRes = await (await admin.PutJson("/api/v1/sys/role/users", new
        {
            roleId,
            assignments = new[] { new { userId, expiresAt = pastUtc } },
        })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.RoleGrantExpiryInvalid, roleUsersRes.GetProperty("code").GetInt32());

        // 3. IRbacService 直接调用也拒绝
        using var scope = f.Services.CreateScope();
        var rbac = scope.ServiceProvider.GetRequiredService<IRbacService>();
        var ex = await Assert.ThrowsAsync<AdminException>(() =>
            rbac.SetUserRoleAssignmentsAsync(userId, [new UserRoleAssignment { RoleId = roleId, ExpiresAt = nowUtc }]));
        Assert.Equal(ErrorCode.RoleGrantExpiryInvalid, ex.Code);
    }

    [Fact]
    public async Task Advancing_clock_past_expiry_revokes_http_permissions_data_scope_menus_user_filter_and_insight()
    {
        var clock = new ControlledUtcClock(DateTimeOffset.UtcNow);
        var cache = new ClockAwareCacheProvider(clock);
        using var f = new AdminAppFactory
        {
            Overrides = services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
                services.RemoveAll<ICacheProvider>();
                services.AddSingleton<ICacheProvider>(cache);
            },
        };

        long permRoleId, tempRoleId, userId, inOrgTargetId, outOrgTargetId;
        var userAccount = "tmp_exec_" + Guid.CreateVersion7().ToString("N")[..6];
        const string userPwd = "TmpExec@123456";

        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var roles = sp.GetRequiredService<IRepository<SysRole>>();
            var rbac = sp.GetRequiredService<IRbacService>();
            var users = sp.GetRequiredService<IUserService>();

            // 常驻基础角色：仅用户分页(11) + 仅本机构(Org)
            var baseRole = new SysRole { Name = "基础角色", Code = "base_" + Guid.CreateVersion7().ToString("N")[..6], Enabled = true };
            // 临时提权角色：配置分页(24) + 权限视图用户查看(161) + 全局数据范围(All)
            var tmpRole = new SysRole { Name = "临时救火", Code = "temp_" + Guid.CreateVersion7().ToString("N")[..6], Enabled = true };
            await roles.InsertAsync(baseRole);
            await roles.InsertAsync(tmpRole);
            permRoleId = baseRole.Id;
            tempRoleId = tmpRole.Id;

            await rbac.SetRoleMenusAsync(permRoleId, [11L]);
            await rbac.SetRoleDataScopeAsync(permRoleId, DataScopeType.Org);

            await rbac.SetRoleMenusAsync(tempRoleId, [24L, 161L]);
            await rbac.SetRoleDataScopeAsync(tempRoleId, DataScopeType.All);

            // 在宿主完成首次建库/初始化后再计算未来到期时间，避免慢库启动耗时吃掉相对时间窗
            var expiryUtc = clock.GetUtcNow().UtcDateTime.AddMinutes(5);
            var u = await users.AddAsync(new AddUserInput
            {
                Account = userAccount,
                Password = userPwd,
                Name = "临时授权用户",
                Enabled = true,
                OrgId = 1,
                RoleAssignments =
                [
                    new UserRoleAssignment { RoleId = permRoleId, ExpiresAt = null },
                    new UserRoleAssignment { RoleId = tempRoleId, ExpiresAt = expiryUtc },
                ],
            });
            userId = u.Id;

            var inOrg = await users.AddAsync(new AddUserInput
            {
                Account = "org1_" + Guid.CreateVersion7().ToString("N")[..6],
                Password = "Test@123456",
                Name = "同机构用户",
                Enabled = true,
                OrgId = 1,
                RoleIds = [],
            });
            inOrgTargetId = inOrg.Id;

            var outOrg = await users.AddAsync(new AddUserInput
            {
                Account = "org7_" + Guid.CreateVersion7().ToString("N")[..6],
                Password = "Test@123456",
                Name = "异机构用户",
                Enabled = true,
                OrgId = 7,
                RoleIds = [],
            });
            outOrgTargetId = outOrg.Id;
        }

        var admin = WithToken(f.CreateClient(), await f.CreateClient().LoginToken("superAdmin", "Test@123456"));
        var userClient = WithToken(f.CreateClient(), await f.CreateClient().LoginToken(userAccount, userPwd));

        // --- 到期前：全部权限与洞察正常可见 ---
        var cfgBefore = await userClient.GetAsync("/api/v1/sys/config/page?Current=1&Size=10");
        Assert.Equal(HttpStatusCode.OK, cfgBefore.StatusCode);

        var pageBefore = (await (await userClient.GetAsync("/api/v1/sys/user/page?Current=1&Size=100")).ReadEnvelope()).GetProperty("data");
        var visibleIdsBefore = pageBefore.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetInt64()).ToList();
        Assert.Contains(inOrgTargetId, visibleIdsBefore);
        Assert.Contains(outOrgTargetId, visibleIdsBefore);

        var filterBefore = (await (await admin.GetAsync($"/api/v1/sys/user/page?Current=1&Size=50&roleId={tempRoleId}")).ReadEnvelope()).GetProperty("data");
        Assert.Contains(userId, filterBefore.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetInt64()));

        var detailBefore = (await (await admin.GetAsync($"/api/v1/sys/user/{userId}")).ReadEnvelope()).GetProperty("data");
        var assignmentsBefore = detailBefore.GetProperty("roleAssignments").EnumerateArray().ToList();
        Assert.Equal(2, assignmentsBefore.Count);
        var tempAssign = assignmentsBefore.Single(a => a.GetProperty("roleId").GetInt64() == tempRoleId);
        Assert.Equal(JsonValueKind.String, tempAssign.GetProperty("expiresAt").ValueKind);

        long builtinModuleId;
        using (var scope = f.Services.CreateScope())
        {
            var menus = scope.ServiceProvider.GetRequiredService<IMenuService>();
            var myModulesBefore = await menus.GetMyModulesAsync(userId, isSuperAdmin: false);
            builtinModuleId = myModulesBefore.First().Id;
            var myMenusBefore = await menus.GetMyMenuTreeAsync(userId, isSuperAdmin: false, builtinModuleId);
            Assert.True(TreeContainsId(myMenusBefore, 55L)); // 系统配置页由 Id=24 带出

            var insight = scope.ServiceProvider.GetRequiredService<IPermissionInsightService>();
            var traceBefore = await insight.InspectUserAsync(userId);
            var tempTrace = traceBefore.Roles.Single(r => r.RoleId == tempRoleId);
            Assert.NotNull(tempTrace.ExpiresAt);
            Assert.Contains(24L, traceBefore.EffectiveMenuIds);
            Assert.True(traceBefore.IsScopeUnrestricted);

            var roleTraceBefore = await insight.InspectRoleAsync(tempRoleId);
            Assert.Contains(roleTraceBefore.Holders, h => h.Id == userId);

            var menuTraceBefore = await insight.InspectMenuAsync(24L);
            Assert.Equal(1, menuTraceBefore.TotalActiveHolderCount);
        }

        // --- 推进时钟越过到期时间 ---
        clock.Advance(TimeSpan.FromMinutes(6));

        // 1. 端点鉴权与缓存：TTL 已按到期时间截断，越过到期时间立即被 403 拦截
        var cfgAfter = await userClient.GetAsync("/api/v1/sys/config/page?Current=1&Size=10");
        Assert.Equal(HttpStatusCode.Forbidden, cfgAfter.StatusCode);

        // 2. 数据范围回落到常驻角色（仅 Org=1，不再看到 Org=7 用户）
        var pageAfter = (await (await userClient.GetAsync("/api/v1/sys/user/page?Current=1&Size=100")).ReadEnvelope()).GetProperty("data");
        var visibleIdsAfter = pageAfter.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetInt64()).ToList();
        Assert.Contains(inOrgTargetId, visibleIdsAfter);
        Assert.DoesNotContain(outOrgTargetId, visibleIdsAfter);

        // 3. 按角色筛选用户不再返回已过期授予；用户详情 roleIds / roleAssignments 仅余有效角色
        var filterAfter = (await (await admin.GetAsync($"/api/v1/sys/user/page?Current=1&Size=50&roleId={tempRoleId}")).ReadEnvelope()).GetProperty("data");
        Assert.DoesNotContain(userId, filterAfter.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetInt64()));

        var detailAfter = (await (await admin.GetAsync($"/api/v1/sys/user/{userId}")).ReadEnvelope()).GetProperty("data");
        Assert.Equal([permRoleId], detailAfter.GetProperty("roleIds").EnumerateArray().Select(x => x.GetInt64()).ToArray());
        Assert.Single(detailAfter.GetProperty("roleAssignments").EnumerateArray());

        // 4. 菜单树与权限洞察剔除已过期角色
        using (var scope = f.Services.CreateScope())
        {
            var menus = scope.ServiceProvider.GetRequiredService<IMenuService>();
            var myMenusAfter = await menus.GetMyMenuTreeAsync(userId, isSuperAdmin: false, builtinModuleId);
            Assert.False(TreeContainsId(myMenusAfter, 55L));

            var insight = scope.ServiceProvider.GetRequiredService<IPermissionInsightService>();
            var traceAfter = await insight.InspectUserAsync(userId);
            Assert.DoesNotContain(traceAfter.Roles, r => r.RoleId == tempRoleId);
            Assert.DoesNotContain(24L, traceAfter.EffectiveMenuIds);
            Assert.False(traceAfter.IsScopeUnrestricted);

            var roleTraceAfter = await insight.InspectRoleAsync(tempRoleId);
            Assert.DoesNotContain(roleTraceAfter.Holders, h => h.Id == userId);

            var menuTraceAfter = await insight.InspectMenuAsync(24L);
            Assert.Equal(0, menuTraceAfter.TotalActiveHolderCount);
        }
    }

    [Fact]
    public async Task Cache_providers_clamp_ttl_to_earliest_active_expiry()
    {
        var clock = new ControlledUtcClock(DateTimeOffset.UtcNow);
        var spyCache = new ClockAwareCacheProvider(clock);
        using var f = new AdminAppFactory
        {
            Overrides = services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
                services.RemoveAll<ICacheProvider>();
                services.AddSingleton<ICacheProvider>(spyCache);
            },
        };

        long roleId, userId;

        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var roles = sp.GetRequiredService<IRepository<SysRole>>();
            var rbac = sp.GetRequiredService<IRbacService>();
            var users = sp.GetRequiredService<IUserService>();

            var role = new SysRole { Name = "短时TTL", Code = "ttl_" + Guid.CreateVersion7().ToString("N")[..6], Enabled = true };
            await roles.InsertAsync(role);
            roleId = role.Id;
            await rbac.SetRoleMenusAsync(roleId, [11L]);
            await rbac.SetRoleDataScopeAsync(roleId, DataScopeType.Org);

            // 在宿主与角色完成初始化后再取当前时钟，避免 CI 首次建库耗时导致 +60s 在 AddAsync 前过期
            var expiryUtc = clock.GetUtcNow().UtcDateTime.AddSeconds(60);
            var u = await users.AddAsync(new AddUserInput
            {
                Account = "ttl_u_" + Guid.CreateVersion7().ToString("N")[..6],
                Password = "Test@123456",
                Name = "TTL测试",
                Enabled = true,
                RoleAssignments = [new UserRoleAssignment { RoleId = roleId, ExpiresAt = expiryUtc }],
            });
            userId = u.Id;
        }

        spyCache.RecordedSets.Clear();
        using (var scope = f.Services.CreateScope())
        {
            var perm = scope.ServiceProvider.GetRequiredService<IPermissionProvider>();
            var ds = scope.ServiceProvider.GetRequiredService<IDataScopeProvider>();
            _ = await perm.GetPermissionCodesAsync(userId);
            _ = await ds.ResolveAsync(userId);
        }

        var permSet = spyCache.RecordedSets.Single(s => s.Key.StartsWith("perm:", StringComparison.Ordinal));
        var dsSet = spyCache.RecordedSets.Single(s => s.Key.StartsWith("scope:", StringComparison.Ordinal));
        Assert.NotNull(permSet.Expiry);
        Assert.NotNull(dsSet.Expiry);
        Assert.InRange(permSet.Expiry!.Value.TotalSeconds, 1, 61);
        Assert.InRange(dsSet.Expiry!.Value.TotalSeconds, 1, 61);
    }

    [Fact]
    public async Task Legacy_apis_preserve_active_expiry_and_non_superadmin_cannot_extend_non_delegatable_temp_grant()
    {
        var clock = new ControlledUtcClock(DateTimeOffset.UtcNow);
        using var f = new AdminAppFactory
        {
            Overrides = services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
            },
        };

        long nonDelegatableRoleId, targetUserId;
        DateTime expectedOrigExpiry, origExpiryWithSubSecond, shorterExpiry, extendedExpiry;
        var opAccount = "tmp_op_" + Guid.CreateVersion7().ToString("N")[..6];
        const string opPassword = "Op@123456";

        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var roles = sp.GetRequiredService<IRepository<SysRole>>();
            var menus = sp.GetRequiredService<IRepository<SysMenu>>();
            var rbac = sp.GetRequiredService<IRbacService>();
            var users = sp.GetRequiredService<IUserService>();

            var ndRole = new SysRole { Name = "不可转授临时", Code = "ndl_tmp_" + Guid.CreateVersion7().ToString("N")[..6], Enabled = true, IsDelegatable = false };
            var opRole = new SysRole { Name = "授权操作员", Code = "op_tmp_" + Guid.CreateVersion7().ToString("N")[..6], Enabled = true, IsDelegatable = true };
            await roles.InsertAsync(ndRole);
            await roles.InsertAsync(opRole);
            nonDelegatableRoleId = ndRole.Id;

            var allMenus = await menus.AsQueryable()
                .Where(m => m.Permission == "PUT:/api/v1/sys/user/{id}" || m.Permission == "PUT:/api/v1/sys/role/users")
                .Select(m => m.Id)
                .ToListAsync();
            await rbac.SetRoleMenusAsync(opRole.Id, allMenus);
            await rbac.SetRoleDataScopeAsync(opRole.Id, DataScopeType.All);

            var t0 = clock.GetUtcNow().UtcDateTime;
            expectedOrigExpiry = FloorSecondsUtc(t0).AddMinutes(30);
            // 显式携带跨库最容易发生舍入/截断偏差的小数尾（.9796770s），验证全库统一向下取整到整秒
            origExpiryWithSubSecond = expectedOrigExpiry.AddMilliseconds(979).AddTicks(6770);
            shorterExpiry = expectedOrigExpiry.AddMinutes(-20);
            extendedExpiry = expectedOrigExpiry.AddMinutes(30);

            await users.AddAsync(new AddUserInput { Account = opAccount, Password = opPassword, Name = "操作员", Enabled = true, RoleIds = [opRole.Id] });
            var tgt = await users.AddAsync(new AddUserInput
            {
                Account = "tmp_tgt_" + Guid.CreateVersion7().ToString("N")[..6],
                Password = "Test@123456",
                Name = "目标用户",
                Enabled = true,
                RoleAssignments = [new UserRoleAssignment { RoleId = nonDelegatableRoleId, ExpiresAt = origExpiryWithSubSecond }],
            });
            targetUserId = tgt.Id;

            // 1. 旧版 SetUserRolesAsync 保活同一角色，不得洗白成永久授权，且跨库读回与整秒预期严格一致
            await rbac.SetUserRolesAsync(targetUserId, [nonDelegatableRoleId]);
            var preserved = await rbac.GetUserRoleAssignmentsAsync(targetUserId);
            var preservedItem = Assert.Single(preserved);
            Assert.Equal(expectedOrigExpiry, preservedItem.ExpiresAt);
        }

        var opClient = WithToken(f.CreateClient(), await f.CreateClient().LoginToken(opAccount, opPassword));

        // 1.5 非超管携带同整秒亚秒尾巴（未延长期限）原样重提不可转授临时角色 → 放行，不得误判 41004
        var preserveSubSecond = await (await opClient.PutJson($"/api/v1/sys/user/{targetUserId}", new
        {
            name = "目标用户",
            enabled = true,
            roleAssignments = new[] { new { roleId = nonDelegatableRoleId, expiresAt = origExpiryWithSubSecond } },
        })).ReadEnvelope();
        Assert.Equal(0, preserveSubSecond.GetProperty("code").GetInt32());
        using (var verifyScope = f.Services.CreateScope())
        {
            var rbac = verifyScope.ServiceProvider.GetRequiredService<IRbacService>();
            var preservedItem = Assert.Single(await rbac.GetUserRoleAssignmentsAsync(targetUserId));
            Assert.Equal(expectedOrigExpiry, preservedItem.ExpiresAt);
        }

        // 2. 非超管尝试将不可转授临时角色转永久或延长期限 → 41004 RoleNotDelegatable
        var makePermanent = await (await opClient.PutJson($"/api/v1/sys/user/{targetUserId}", new
        {
            name = "目标用户",
            enabled = true,
            roleAssignments = new[] { new { roleId = nonDelegatableRoleId, expiresAt = (DateTime?)null } },
        })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.RoleNotDelegatable, makePermanent.GetProperty("code").GetInt32());

        var extend = await (await opClient.PutJson("/api/v1/sys/role/users", new
        {
            roleId = nonDelegatableRoleId,
            assignments = new[] { new { userId = targetUserId, expiresAt = extendedExpiry } },
        })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.RoleNotDelegatable, extend.GetProperty("code").GetInt32());

        // 3. 非超管缩短现有不可转授临时角色的期限 → 允许
        var shorten = await (await opClient.PutJson($"/api/v1/sys/user/{targetUserId}", new
        {
            name = "目标用户",
            enabled = true,
            roleAssignments = new[] { new { roleId = nonDelegatableRoleId, expiresAt = shorterExpiry } },
        })).ReadEnvelope();
        Assert.Equal(0, shorten.GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Workflow_role_approver_provider_excludes_expired_temporary_holders()
    {
        var clock = new ControlledUtcClock(DateTimeOffset.UtcNow);
        using var f = new WorkflowAppFactory
        {
            Overrides = services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
            },
        };

        long roleId, permUserId, tempUserId, expiredUserId;

        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var roles = sp.GetRequiredService<IRepository<SysRole>>();
            var users = sp.GetRequiredService<IUserService>();

            var role = new SysRole { Name = "审批组", Code = "wf_tmp_" + Guid.CreateVersion7().ToString("N")[..6], Enabled = true };
            await roles.InsertAsync(role);
            roleId = role.Id;

            var expiryUtc = clock.GetUtcNow().UtcDateTime.AddMinutes(5);
            permUserId = (await users.AddAsync(new AddUserInput
            {
                Account = "wf_perm_" + Guid.CreateVersion7().ToString("N")[..6],
                Password = "Test@123456",
                Name = "常驻审批人",
                Enabled = true,
                RoleAssignments = [new UserRoleAssignment { RoleId = roleId, ExpiresAt = null }],
            })).Id;

            tempUserId = (await users.AddAsync(new AddUserInput
            {
                Account = "wf_tmpu_" + Guid.CreateVersion7().ToString("N")[..6],
                Password = "Test@123456",
                Name = "临时审批人",
                Enabled = true,
                RoleAssignments = [new UserRoleAssignment { RoleId = roleId, ExpiresAt = expiryUtc }],
            })).Id;

            expiredUserId = (await users.AddAsync(new AddUserInput
            {
                Account = "wf_expu_" + Guid.CreateVersion7().ToString("N")[..6],
                Password = "Test@123456",
                Name = "已过期审批人",
                Enabled = true,
                RoleAssignments = [new UserRoleAssignment { RoleId = roleId, ExpiresAt = expiryUtc.AddMinutes(-2) }],
            })).Id;

            var provider = sp.GetServices<IApproverProvider>().OfType<RoleApproverProvider>().Single();
            var ctx = new ApproverResolveContext
            {
                InitiatorUserId = 1,
                Params = new Dictionary<string, JsonElement>
                {
                    ["roleId"] = JsonSerializer.SerializeToElement(roleId),
                },
            };

            var activeApprovers = await provider.ResolveAsync(ctx);
            Assert.Contains(permUserId, activeApprovers);
            Assert.Contains(tempUserId, activeApprovers);
            Assert.Contains(expiredUserId, activeApprovers);

            // 推进 4 分钟：expiredUserId (t0+3m) 已过期，tempUserId (t0+5m) 仍有效
            clock.Advance(TimeSpan.FromMinutes(4));
            var midApprovers = await provider.ResolveAsync(ctx);
            Assert.Contains(permUserId, midApprovers);
            Assert.Contains(tempUserId, midApprovers);
            Assert.DoesNotContain(expiredUserId, midApprovers);

            // 再推进 2 分钟：仅余常驻审批人
            clock.Advance(TimeSpan.FromMinutes(2));
            var finalApprovers = await provider.ResolveAsync(ctx);
            Assert.Equal([permUserId], finalApprovers.OrderBy(x => x).ToArray());
        }
    }

    [Fact]
    public async Task Custom_IRbacService_without_expiry_override_rejects_non_null_expiresAt_instead_of_dropping()
    {
        IRbacService customRbac = new LegacyOnlyRbacService();
        await customRbac.SetUserRoleAssignmentsAsync(1L, [new UserRoleAssignment { RoleId = 2L, ExpiresAt = null }]);
        await customRbac.SetRoleUserAssignmentsAsync(2L, [new RoleUserAssignment { UserId = 1L, ExpiresAt = null }]);

        var future = DateTime.UtcNow.AddHours(1);
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            customRbac.SetUserRoleAssignmentsAsync(1L, [new UserRoleAssignment { RoleId = 2L, ExpiresAt = future }]));
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            customRbac.SetRoleUserAssignmentsAsync(2L, [new RoleUserAssignment { UserId = 1L, ExpiresAt = future }]));
    }

    [Fact]
    public async Task Stale_legacy_role_users_and_user_roles_reject_expired_grants_while_explicit_assignments_clear_and_regrant()
    {
        var clock = new ControlledUtcClock(DateTimeOffset.UtcNow);
        using var f = new AdminAppFactory
        {
            Overrides = services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
            },
        };
        var admin = WithToken(f.CreateClient(), await f.CreateClient().LoginToken("superAdmin", "Test@123456"));

        var roleId = (await (await admin.PostJson("/api/v1/sys/role/add", new
        {
            name = "过期复核角色",
            code = "stale_exp_" + Guid.CreateVersion7().ToString("N")[..6],
            sort = 1,
            enabled = true,
        })).ReadEnvelope()).GetProperty("data").GetInt64();

        var exp1 = clock.GetUtcNow().UtcDateTime.AddMinutes(5);
        var exp2 = clock.GetUtcNow().UtcDateTime.AddMinutes(30);
        var userA = (await (await admin.PostJson("/api/v1/sys/user", new
        {
            account = "stale_u1_" + Guid.CreateVersion7().ToString("N")[..6],
            password = "Test@123456",
            name = "用户A",
            enabled = true,
            roleAssignments = new[] { new { roleId, expiresAt = exp1 } },
        })).ReadEnvelope()).GetProperty("data").GetProperty("id").GetInt64();

        var userB = (await (await admin.PostJson("/api/v1/sys/user", new
        {
            account = "stale_u2_" + Guid.CreateVersion7().ToString("N")[..6],
            password = "Test@123456",
            name = "用户B",
            enabled = true,
            roleIds = Array.Empty<long>(),
        })).ReadEnvelope()).GetProperty("data").GetProperty("id").GetInt64();

        // 给用户B也授临时角色（有效期更长，稍后测试在表单内将其清回永久）
        var setB = await (await admin.PutJson($"/api/v1/sys/user/{userB}", new
        {
            name = "用户B",
            enabled = true,
            roleAssignments = new[] { new { roleId, expiresAt = exp2 } },
        })).ReadEnvelope();
        Assert.Equal(0, setB.GetProperty("code").GetInt32());

        // 清回永久：未过期前把 expiresAt 设为 null，应覆盖为永久有效而非沿用旧到期时间
        var clearB = await (await admin.PutJson($"/api/v1/sys/user/{userB}", new
        {
            name = "用户B",
            enabled = true,
            roleAssignments = new[] { new { roleId, expiresAt = (DateTime?)null } },
        })).ReadEnvelope();
        Assert.Equal(0, clearB.GetProperty("code").GetInt32());
        var detailB = (await (await admin.GetAsync($"/api/v1/sys/user/{userB}")).ReadEnvelope()).GetProperty("data");
        Assert.Equal(JsonValueKind.Null, detailB.GetProperty("roleAssignments")[0].GetProperty("expiresAt").ValueKind);

        // 再建一个长时临时授权用户C，用于验证角色页 explicitUserIds 重授过期用户A时保留用户C的有效期限
        var exp3 = clock.GetUtcNow().UtcDateTime.AddMinutes(45);
        var userC = (await (await admin.PostJson("/api/v1/sys/user", new
        {
            account = "stale_u3_" + Guid.CreateVersion7().ToString("N")[..6],
            password = "Test@123456",
            name = "用户C",
            enabled = true,
            roleAssignments = new[] { new { roleId, expiresAt = exp3 } },
        })).ReadEnvelope()).GetProperty("data").GetProperty("id").GetInt64();

        // 推进时钟使用户A过期（用户C仍余 39 分钟有效）
        clock.Advance(TimeSpan.FromMinutes(6));

        var staleRoleUsers = await (await admin.PutJson("/api/v1/sys/role/users", new
        {
            roleId,
            userIds = new[] { userA, userB, userC },
        })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.RoleGrantExpiryInvalid, staleRoleUsers.GetProperty("code").GetInt32());

        using (var scope = f.Services.CreateScope())
        {
            var rbac = scope.ServiceProvider.GetRequiredService<IRbacService>();
            var ex = await Assert.ThrowsAsync<AdminException>(() => rbac.SetUserRolesAsync(userA, [roleId]));
            Assert.Equal(ErrorCode.RoleGrantExpiryInvalid, ex.Code);
        }

        // 角色页授权用户弹窗显式新勾选已过期用户A（带 explicitUserIds=[userA]）：A 重授为永久，C 保留原临时到期时间
        var reauthViaRolePage = await (await admin.PutJson("/api/v1/sys/role/users", new
        {
            roleId,
            userIds = new[] { userA, userB, userC },
            explicitUserIds = new[] { userA },
        })).ReadEnvelope();
        Assert.Equal(0, reauthViaRolePage.GetProperty("code").GetInt32());

        var detailAAfterRolePage = (await (await admin.GetAsync($"/api/v1/sys/user/{userA}")).ReadEnvelope()).GetProperty("data");
        Assert.Equal([roleId], detailAAfterRolePage.GetProperty("roleIds").EnumerateArray().Select(x => x.GetInt64()).ToArray());
        Assert.Equal(JsonValueKind.Null, detailAAfterRolePage.GetProperty("roleAssignments")[0].GetProperty("expiresAt").ValueKind);

        var detailCAfterRolePage = (await (await admin.GetAsync($"/api/v1/sys/user/{userC}")).ReadEnvelope()).GetProperty("data");
        Assert.Equal(JsonValueKind.String, detailCAfterRolePage.GetProperty("roleAssignments")[0].GetProperty("expiresAt").ValueKind);

        // 再置回过期并验证显式用户表单 RoleAssignments 重授同样可用
        clock.Advance(TimeSpan.FromMinutes(50)); // 顺带使用户C过期
        var explicitRegrant = await (await admin.PutJson($"/api/v1/sys/user/{userC}", new
        {
            name = "用户C",
            enabled = true,
            roleAssignments = new[] { new { roleId, expiresAt = (DateTime?)null } },
        })).ReadEnvelope();
        Assert.Equal(0, explicitRegrant.GetProperty("code").GetInt32());
        var detailCRegranted = (await (await admin.GetAsync($"/api/v1/sys/user/{userC}")).ReadEnvelope()).GetProperty("data");
        Assert.Equal([roleId], detailCRegranted.GetProperty("roleIds").EnumerateArray().Select(x => x.GetInt64()).ToArray());
        Assert.Equal(JsonValueKind.Null, detailCRegranted.GetProperty("roleAssignments")[0].GetProperty("expiresAt").ValueKind);
    }

    [Fact]
    public async Task UserService_GetAsync_omits_role_that_expired_between_GetUserRoleIdsAsync_and_GetUserRoleAssignmentsAsync()
    {
        var clock = new ControlledUtcClock(DateTimeOffset.UtcNow);
        using var f = new AdminAppFactory
        {
            Overrides = services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
                services.RemoveAll<IRbacService>();
                services.AddScoped<IRbacService>(sp => new ClockAdvancingGetRoleIdsRbac(
                    () => clock.Advance(TimeSpan.FromMinutes(6)),
                    sp.GetRequiredService<IRepository<SysRole>>(),
                    sp.GetRequiredService<IRepository<SysUser>>(),
                    sp.GetRequiredService<IRepository<SysUserRole>>(),
                    sp.GetRequiredService<IRepository<SysRoleMenu>>(),
                    sp.GetRequiredService<IRepository<SysRoleDataScope>>(),
                    sp.GetRequiredService<ICacheProvider>(),
                    sp.GetService<IRoleGrantPolicy>(),
                    sp.GetService<ICurrentUser>(),
                    sp.GetService<TimeProvider>()));
            },
        };
        var admin = WithToken(f.CreateClient(), await f.CreateClient().LoginToken("superAdmin", "Test@123456"));

        var permRoleId = (await (await admin.PostJson("/api/v1/sys/role/add", new
        {
            name = "详情常驻角色",
            code = "det_perm_" + Guid.CreateVersion7().ToString("N")[..6],
            sort = 1,
            enabled = true,
        })).ReadEnvelope()).GetProperty("data").GetInt64();
        var tempRoleId = (await (await admin.PostJson("/api/v1/sys/role/add", new
        {
            name = "详情临界过期角色",
            code = "det_tmp_" + Guid.CreateVersion7().ToString("N")[..6],
            sort = 2,
            enabled = true,
        })).ReadEnvelope()).GetProperty("data").GetInt64();

        var expiryUtc = clock.GetUtcNow().UtcDateTime.AddMinutes(3);
        var userId = (await (await admin.PostJson("/api/v1/sys/user", new
        {
            account = "det_race_" + Guid.CreateVersion7().ToString("N")[..6],
            password = "Test@123456",
            name = "边界竞态用户",
            enabled = true,
            roleAssignments = new[]
            {
                new { roleId = permRoleId, expiresAt = (DateTime?)null },
                new { roleId = tempRoleId, expiresAt = (DateTime?)expiryUtc },
            },
        })).ReadEnvelope()).GetProperty("data").GetProperty("id").GetInt64();

        // GetAsync 内先调 GetUserRoleIdsAsync 返回 [permRoleId, tempRoleId]，随即推进 6m 使 tempRoleId 在二次读取前过期；
        // 最终详情必须剔除已过期的 tempRoleId，不得将其变成 expiresAt=null 永久回显。
        using var scope = f.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserService>();
        var detail = await users.GetAsync(userId);
        Assert.Equal([permRoleId], detail.RoleIds.ToArray());
        var onlyAssignment = Assert.Single(detail.RoleAssignments);
        Assert.Equal(permRoleId, onlyAssignment.RoleId);
        Assert.Null(onlyAssignment.ExpiresAt);
    }

    private sealed class ClockAdvancingGetRoleIdsRbac(
        Action onAfterGetRoleIds,
        IRepository<SysRole> roles,
        IRepository<SysUser> users,
        IRepository<SysUserRole> userRoles,
        IRepository<SysRoleMenu> roleMenus,
        IRepository<SysRoleDataScope> roleScopes,
        ICacheProvider cache,
        IRoleGrantPolicy? grantPolicy,
        ICurrentUser? currentUser,
        TimeProvider? timeProvider)
        : RbacService(roles, users, userRoles, roleMenus, roleScopes, cache, grantPolicy, currentUser, timeProvider)
    {
        public override async Task<IReadOnlyCollection<long>> GetUserRoleIdsAsync(long userId)
        {
            var ids = await base.GetUserRoleIdsAsync(userId);
            onAfterGetRoleIds();
            return ids;
        }
    }

    [Fact]
    public async Task UserService_permanent_roleAssignments_still_invoke_SetUserRolesAsync_override_on_RbacService_subclass()
    {
        var calls = new List<long>();
        using var f = new AdminAppFactory
        {
            Overrides = services =>
            {
                services.RemoveAll<IRbacService>();
                services.AddScoped<IRbacService>(sp => new RecordingRbacSubclass(
                    calls,
                    sp.GetRequiredService<IRepository<SysRole>>(),
                    sp.GetRequiredService<IRepository<SysUser>>(),
                    sp.GetRequiredService<IRepository<SysUserRole>>(),
                    sp.GetRequiredService<IRepository<SysRoleMenu>>(),
                    sp.GetRequiredService<IRepository<SysRoleDataScope>>(),
                    sp.GetRequiredService<ICacheProvider>(),
                    sp.GetService<IRoleGrantPolicy>(),
                    sp.GetService<ICurrentUser>(),
                    sp.GetService<TimeProvider>()));
            },
        };
        var admin = WithToken(f.CreateClient(), await f.CreateClient().LoginToken("superAdmin", "Test@123456"));

        var roleId = (await (await admin.PostJson("/api/v1/sys/role/add", new
        {
            name = "继承覆写角色",
            code = "sub_rbac_" + Guid.CreateVersion7().ToString("N")[..6],
            sort = 1,
            enabled = true,
        })).ReadEnvelope()).GetProperty("data").GetInt64();

        var addEnv = await (await admin.PostJson("/api/v1/sys/user", new
        {
            account = "sub_u_" + Guid.CreateVersion7().ToString("N")[..6],
            password = "Test@123456",
            name = "继承验证用户",
            enabled = true,
            roleIds = new[] { roleId },
            roleAssignments = new[] { new { roleId, expiresAt = (DateTime?)null } },
        })).ReadEnvelope();
        Assert.Equal(0, addEnv.GetProperty("code").GetInt32());
        var userId = addEnv.GetProperty("data").GetProperty("id").GetInt64();
        Assert.Equal([userId], calls);

        var updEnv = await (await admin.PutJson($"/api/v1/sys/user/{userId}", new
        {
            name = "继承验证用户2",
            enabled = true,
            roleIds = new[] { roleId },
            roleAssignments = new[] { new { roleId, expiresAt = (DateTime?)null } },
        })).ReadEnvelope();
        Assert.Equal(0, updEnv.GetProperty("code").GetInt32());
        Assert.Equal([userId, userId], calls);

        // 同步验证 GetAsync 尊重子类覆写的 GetUserRoleIdsAsync
        var detail = (await (await admin.GetAsync($"/api/v1/sys/user/{userId}")).ReadEnvelope()).GetProperty("data");
        Assert.Equal([9991L, roleId], detail.GetProperty("roleIds").EnumerateArray().Select(x => x.GetInt64()).ToArray());
        var gotAssignments = detail.GetProperty("roleAssignments").EnumerateArray().ToList();
        Assert.Equal([9991L, roleId], gotAssignments.Select(a => a.GetProperty("roleId").GetInt64()).ToArray());
    }

    private sealed class RecordingRbacSubclass(
        List<long> recordedUserIds,
        IRepository<SysRole> roles,
        IRepository<SysUser> users,
        IRepository<SysUserRole> userRoles,
        IRepository<SysRoleMenu> roleMenus,
        IRepository<SysRoleDataScope> roleScopes,
        ICacheProvider cache,
        IRoleGrantPolicy? grantPolicy,
        ICurrentUser? currentUser,
        TimeProvider? timeProvider)
        : RbacService(roles, users, userRoles, roleMenus, roleScopes, cache, grantPolicy, currentUser, timeProvider)
    {
        public override Task SetUserRolesAsync(long userId, IReadOnlyCollection<long> roleIds)
        {
            recordedUserIds.Add(userId);
            return base.SetUserRolesAsync(userId, roleIds);
        }

        public override async Task<IReadOnlyCollection<long>> GetUserRoleIdsAsync(long userId)
        {
            var baseIds = await base.GetUserRoleIdsAsync(userId);
            return [9991L, .. baseIds];
        }
    }

    private sealed class LegacyOnlyRbacService : IRbacService
    {
        public Task SetRoleMenusAsync(long roleId, IReadOnlyCollection<long> menuIds) => Task.CompletedTask;
        public Task SetUserRolesAsync(long userId, IReadOnlyCollection<long> roleIds) => Task.CompletedTask;
        public Task<IReadOnlyCollection<long>> GetRoleMenuIdsAsync(long roleId) => Task.FromResult<IReadOnlyCollection<long>>([]);
        public Task<IReadOnlyCollection<long>> GetUserRoleIdsAsync(long userId) => Task.FromResult<IReadOnlyCollection<long>>([]);
        public Task<IReadOnlyCollection<long>> GetRoleUserIdsAsync(long roleId) => Task.FromResult<IReadOnlyCollection<long>>([]);
        public Task SetRoleUsersAsync(long roleId, IReadOnlyCollection<long> userIds) => Task.CompletedTask;
        public Task SetRoleDataScopeAsync(long roleId, DataScopeType scopeType, IReadOnlyCollection<long>? customOrgIds = null) => Task.CompletedTask;
        public Task<SysRoleDataScope?> GetRoleDataScopeAsync(long roleId) => Task.FromResult<SysRoleDataScope?>(null);
        public Task InvalidatePermissionsByMenuAsync(long menuId) => Task.CompletedTask;
        public Task InvalidateAllScopesAsync() => Task.CompletedTask;
        public Task InvalidateByRoleAsync(long roleId) => Task.CompletedTask;
        public Task OnRoleDeletedAsync(long roleId) => Task.CompletedTask;
    }

    private static DateTime FloorSecondsUtc(DateTime utc) =>
        new(utc.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, DateTimeKind.Utc);

    private static bool TreeContainsId(IEnumerable<MenuNode> nodes, long id)
    {
        foreach (var n in nodes)
        {
            if (n.Id == id || TreeContainsId(n.Children, id)) return true;
        }
        return false;
    }

    private sealed class ClockAwareCacheProvider(TimeProvider time) : ICacheProvider
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, (object? Value, DateTimeOffset? ExpiresAtUtc)> _store = [];
        public List<(string Key, TimeSpan? Expiry)> RecordedSets { get; } = [];

        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_store.TryGetValue(key, out var entry)) return Task.FromResult<T?>(default);
                if (entry.ExpiresAtUtc is { } exp && exp <= time.GetUtcNow())
                {
                    _store.Remove(key);
                    return Task.FromResult<T?>(default);
                }
                return Task.FromResult((T?)entry.Value);
            }
        }

        public Task SetAsync<T>(string key, T value, TimeSpan? expiry = null, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                RecordedSets.Add((key, expiry));
                var expiresAtUtc = expiry is { } e ? time.GetUtcNow() + e : (DateTimeOffset?)null;
                _store[key] = (value, expiresAtUtc);
            }
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                _store.Remove(key);
            }
            return Task.CompletedTask;
        }

        public Task<long> IncrementAsync(string key, TimeSpan? expiry = null, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                var current = _store.TryGetValue(key, out var entry) && entry.Value is long n ? n : 0L;
                var next = current + 1;
                var expiresAtUtc = expiry is { } e ? time.GetUtcNow() + e : (DateTimeOffset?)null;
                _store[key] = (next, expiresAtUtc);
                return Task.FromResult(next);
            }
        }

        public Task<T?> GetAndRemoveAsync<T>(string key, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_store.TryGetValue(key, out var entry)) return Task.FromResult<T?>(default);
                _store.Remove(key);
                if (entry.ExpiresAtUtc is { } exp && exp <= time.GetUtcNow())
                    return Task.FromResult<T?>(default);
                return Task.FromResult((T?)entry.Value);
            }
        }
    }
}

file sealed class ControlledUtcClock(DateTimeOffset start) : TimeProvider
{
    // 保持实时递进以免 SnowflakeIdGenerator 同毫秒内发号超过 64 个时在 SpinUntil 死等
    private TimeSpan _offset = start - DateTimeOffset.UtcNow;

    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + _offset;

    public void Advance(TimeSpan delta) => _offset += delta;
}
