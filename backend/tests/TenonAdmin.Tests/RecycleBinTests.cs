using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Tests;

/// <summary>
/// 回收站(<c>/sys/recycle/{type}</c>)——此前零测试,而 Purge 是<b>不可逆硬删</b>。
/// 锁死:非法 type 拒绝、软删→列表→恢复回环、恢复撞唯一键报专用码、硬删真的删掉、硬删留操作日志。
/// </summary>
public class RecycleBinTests
{
    private static async Task<HttpClient> SuperAdminClient(AdminAppFactory f)
    {
        var c = f.CreateClient();
        c.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await c.LoginToken("superAdmin", "Test@123456"));
        return c;
    }

    private static async Task<long> AddRole(HttpClient c, string name, string code) =>
        (await (await c.PostJson("/api/v1/sys/role/add",
            new { name, code, sort = 0, enabled = true, remark = "" })).ReadEnvelope())
            .GetProperty("data").GetInt64();

    private static async Task<List<JsonElement>> RecyclePage(HttpClient c, string type) =>
        (await (await c.GetAsync($"/api/v1/sys/recycle/{type}/page?Current=1&Size=100")).ReadEnvelope())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();

    [Fact]
    public async Task Invalid_type_is_rejected()
    {
        using var f = new AdminAppFactory();
        var admin = await SuperAdminClient(f);

        var env = await (await admin.GetAsync("/api/v1/sys/recycle/nonsense/page?Current=1&Size=10")).ReadEnvelope();
        Assert.Equal((int)ErrorCode.RecycleInvalidType, env.GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Soft_deleted_row_appears_then_restore_brings_it_back()
    {
        using var f = new AdminAppFactory();
        var admin = await SuperAdminClient(f);

        var id = await AddRole(admin, "temp", "temp-code");
        await admin.DeleteAsync($"/api/v1/sys/role/{id}");   // 软删

        // 正常分页看不到,回收站看得到
        var recycled = await RecyclePage(admin, "role");
        Assert.Contains(recycled, e => e.GetProperty("id").GetInt64() == id);

        // 恢复 → 回到正常查询
        var restore = await (await admin.PostJson($"/api/v1/sys/recycle/role/{id}/restore", new { })).ReadEnvelope();
        Assert.Equal(0, restore.GetProperty("code").GetInt32());

        var detail = await (await admin.GetAsync($"/api/v1/sys/role/{id}")).ReadEnvelope();
        Assert.Equal(0, detail.GetProperty("code").GetInt32());
        Assert.Equal("temp", detail.GetProperty("data").GetProperty("name").GetString());
        Assert.DoesNotContain(await RecyclePage(admin, "role"), e => e.GetProperty("id").GetInt64() == id);
    }

    [Fact]
    public async Task Restore_conflicting_unique_code_is_rejected()
    {
        using var f = new AdminAppFactory();
        var admin = await SuperAdminClient(f);

        var first = await AddRole(admin, "first", "dup");
        await admin.DeleteAsync($"/api/v1/sys/role/{first}");   // 软删 → 释放 Code 唯一占位
        await AddRole(admin, "second", "dup");                  // 新的活行占用 "dup"

        // 恢复被删的那个 → 想把 Code 改回 "dup" 却撞上活行 → 专用码,不是原生 500
        var env = await (await admin.PostJson($"/api/v1/sys/recycle/role/{first}/restore", new { })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.RecycleUniqueConflict, env.GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Purge_hard_deletes_and_is_audit_logged()
    {
        using var f = new AdminAppFactory();
        var admin = await SuperAdminClient(f);

        var id = await AddRole(admin, "doomed", "doomed-code");
        await admin.DeleteAsync($"/api/v1/sys/role/{id}");   // 软删

        var purge = await (await admin.DeleteAsync($"/api/v1/sys/recycle/role/{id}")).ReadEnvelope();
        Assert.Equal(0, purge.GetProperty("code").GetInt32());

        // 硬删后连回收站也看不到了
        Assert.DoesNotContain(await RecyclePage(admin, "role"), e => e.GetProperty("id").GetInt64() == id);

        // 不可逆硬删必须留操作日志
        var logs = (await (await admin.GetAsync("/api/v1/sys/log/op/page?Current=1&Size=100")).ReadEnvelope())
            .GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(logs, l => l.GetProperty("httpMethod").GetString() == "DELETE"
            && l.GetProperty("path").GetString() == $"/api/v1/sys/recycle/role/{id}");
    }

    // ── QA23: soft-delete preserves associations, purge cleans them ──────

    [Fact]
    public async Task Soft_delete_user_preserves_role_association()
    {
        using var f = new AdminAppFactory();
        var admin = await SuperAdminClient(f);

        var roleId = await AddRole(admin, "qa23-role", "qa23-role-code");

        // add a user with the role
        var addResult = await (await admin.PostJson("/api/v1/sys/user", new
        {
            account = "qa23user",
            name = "QA23",
            password = "Test@123456!",
            roleIds = new[] { roleId },
            enabled = true,
        })).ReadEnvelope();
        var userId = addResult.GetProperty("data").GetProperty("id").GetInt64();

        // soft-delete the user
        await admin.DeleteAsync($"/api/v1/sys/user/{userId}");

        // user_role row should still exist (bypass soft-delete filter to see user)
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var userRoles = await db.Queryable<SysUserRole>()
            .Where(ur => ur.UserId == userId)
            .ToListAsync();
        Assert.NotEmpty(userRoles);

        // restore the user
        var restore = await (await admin.PostJson($"/api/v1/sys/recycle/user/{userId}/restore", new { })).ReadEnvelope();
        Assert.Equal(0, restore.GetProperty("code").GetInt32());

        // purge the user → associations should be cleaned
        await admin.DeleteAsync($"/api/v1/sys/user/{userId}");   // soft-delete again
        var purge = await (await admin.DeleteAsync($"/api/v1/sys/recycle/user/{userId}")).ReadEnvelope();
        Assert.Equal(0, purge.GetProperty("code").GetInt32());

        var userRolesAfterPurge = await db.Queryable<SysUserRole>()
            .Where(ur => ur.UserId == userId)
            .ToListAsync();
        Assert.Empty(userRolesAfterPurge);
    }

    [Fact]
    public async Task Soft_delete_role_preserves_associations_purge_cleans()
    {
        using var f = new AdminAppFactory();
        var admin = await SuperAdminClient(f);

        var roleId = await AddRole(admin, "qa23-delrole", "qa23-dr-code");

        // add a user with the role
        var addResult = await (await admin.PostJson("/api/v1/sys/user", new
        {
            account = "qa23roleuser",
            name = "QA23RU",
            password = "Test@123456!",
            roleIds = new[] { roleId },
            enabled = true,
        })).ReadEnvelope();
        var userId = addResult.GetProperty("data").GetProperty("id").GetInt64();

        // soft-delete the role
        await admin.DeleteAsync($"/api/v1/sys/role/{roleId}");

        // user_role row should still exist
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var userRoles = await db.Queryable<SysUserRole>()
            .Where(ur => ur.RoleId == roleId)
            .ToListAsync();
        Assert.NotEmpty(userRoles);

        // purge the role → associations cleaned
        var purge = await (await admin.DeleteAsync($"/api/v1/sys/recycle/role/{roleId}")).ReadEnvelope();
        Assert.Equal(0, purge.GetProperty("code").GetInt32());

        var userRolesAfterPurge = await db.Queryable<SysUserRole>()
            .Where(ur => ur.RoleId == roleId)
            .ToListAsync();
        Assert.Empty(userRolesAfterPurge);
    }

    [Fact]
    public async Task Purge_rejects_online_and_protected_records_and_preserves_associations()
    {
        using var f = new AdminAppFactory();
        var admin = await SuperAdminClient(f);

        // 1. 在线受保护记录：superAdmin(Id=1)、种子配置(Id=1)、内置模块(Id=1)
        var superPurge = await (await admin.DeleteAsync("/api/v1/sys/recycle/user/1")).ReadEnvelope();
        Assert.Equal((int)ErrorCode.SuperAdminProtected, superPurge.GetProperty("code").GetInt32());

        var seedConfigPurge = await (await admin.DeleteAsync("/api/v1/sys/recycle/config/1")).ReadEnvelope();
        Assert.Equal((int)ErrorCode.SeedDataProtected, seedConfigPurge.GetProperty("code").GetInt32());

        var builtinModulePurge = await (await admin.DeleteAsync("/api/v1/sys/recycle/module/1")).ReadEnvelope();
        Assert.Equal((int)ErrorCode.ModuleProtected, builtinModulePurge.GetProperty("code").GetInt32());

        // 2. 在线普通记录（IsDelete == false）：机构、角色（含菜单/数据范围）、用户（含角色/兼职机构）、自定义配置
        var orgEnv = await (await admin.PostJson("/api/v1/sys/org/add",
            new { parentId = 0, name = "在线机构", code = "online-org", sort = 1, enabled = true })).ReadEnvelope();
        var orgId = orgEnv.GetProperty("data").GetInt64();

        var secOrgEnv = await (await admin.PostJson("/api/v1/sys/org/add",
            new { parentId = 0, name = "兼职机构", code = "online-sec-org", sort = 2, enabled = true })).ReadEnvelope();
        var secOrgId = secOrgEnv.GetProperty("data").GetInt64();

        var roleId = await AddRole(admin, "在线角色", "online-role");
        await admin.PutJson("/api/v1/sys/role/menu", new { roleId, menuIds = new long[] { 110 } });
        await admin.PutJson("/api/v1/sys/role/datascope", new { roleId, scopeType = (int)DataScopeType.Org });

        var userEnv = await (await admin.PostJson("/api/v1/sys/user", new
        {
            account = "online_purge_target",
            name = "在线用户",
            password = "Test@123456!",
            orgId,
            secondaryOrgs = new[] { new { orgId = secOrgId } },
            roleIds = new[] { roleId },
            enabled = true,
        })).ReadEnvelope();
        var userId = userEnv.GetProperty("data").GetProperty("id").GetInt64();

        var cfgEnv = await (await admin.PostJson("/api/v1/sys/config", new
        {
            configKey = "custom.online.key",
            configValue = "v1",
            name = "在线配置",
            groupCode = "biz",
            sort = 1,
        })).ReadEnvelope();
        var cfgId = cfgEnv.GetProperty("data").GetInt64();

        foreach (var (type, id) in new[] { ("user", userId), ("org", orgId), ("role", roleId), ("config", cfgId) })
        {
            var resp = await (await admin.DeleteAsync($"/api/v1/sys/recycle/{type}/{id}")).ReadEnvelope();
            Assert.Equal((int)ErrorCode.RecycleNotFound, resp.GetProperty("code").GetInt32());
        }

        // 原记录及关联表必须完好无损（绝未在未软删态下提前清理关联表）
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        Assert.NotNull(await db.Queryable<SysUser>().Where(u => u.Id == 1).FirstAsync());
        Assert.NotNull(await db.Queryable<SysUser>().Where(u => u.Id == userId).FirstAsync());
        Assert.NotNull(await db.Queryable<SysOrg>().Where(o => o.Id == orgId).FirstAsync());
        Assert.NotNull(await db.Queryable<SysRole>().Where(r => r.Id == roleId).FirstAsync());
        Assert.NotNull(await db.Queryable<SysConfig>().Where(c => c.Id == cfgId).FirstAsync());
        Assert.NotEmpty(await db.Queryable<SysUserRole>().Where(ur => ur.UserId == userId && ur.RoleId == roleId).ToListAsync());
        Assert.NotEmpty(await db.Queryable<SysUserOrg>().Where(uo => uo.UserId == userId && uo.OrgId == secOrgId).ToListAsync());
        Assert.NotEmpty(await db.Queryable<SysRoleMenu>().Where(rm => rm.RoleId == roleId).ToListAsync());
        Assert.NotNull(await db.Queryable<SysRoleDataScope>().Where(rs => rs.RoleId == roleId).FirstAsync());
    }

    [Fact]
    public async Task Restore_validates_parent_org_user_org_position_and_menu_references_and_invalidates_caches()
    {
        using var f = new AdminAppFactory();
        var admin = await SuperAdminClient(f);

        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ISqlSugarClient>();
        var cache = sp.GetRequiredService<ICacheProvider>();

        // 1. 父子机构：父机构软删后拒绝恢复子机构；父机构恢复触发全量数据范围缓存失效后可恢复子机构
        var parentOrgId = (await (await admin.PostJson("/api/v1/sys/org/add",
            new { parentId = 0, name = "父机构", code = "restore-parent-org", sort = 1, enabled = true })).ReadEnvelope())
            .GetProperty("data").GetInt64();
        var childOrgId = (await (await admin.PostJson("/api/v1/sys/org/add",
            new { parentId = parentOrgId, name = "子机构", code = "restore-child-org", sort = 2, enabled = true })).ReadEnvelope())
            .GetProperty("data").GetInt64();

        await admin.DeleteAsync($"/api/v1/sys/org/{childOrgId}");
        await admin.DeleteAsync($"/api/v1/sys/org/{parentOrgId}");

        var childFail = await (await admin.PostJson($"/api/v1/sys/recycle/org/{childOrgId}/restore", new { })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.OrgNotFound, childFail.GetProperty("code").GetInt32());

        await cache.SetAsync(CacheKeys.UserDataScope(1), "cached-scope", TimeSpan.FromMinutes(5));
        var parentOk = await (await admin.PostJson($"/api/v1/sys/recycle/org/{parentOrgId}/restore", new { })).ReadEnvelope();
        Assert.Equal(0, parentOk.GetProperty("code").GetInt32());
        Assert.Null(await cache.GetAsync<string>(CacheKeys.UserDataScope(1)));

        var childOk = await (await admin.PostJson($"/api/v1/sys/recycle/org/{childOrgId}/restore", new { })).ReadEnvelope();
        Assert.Equal(0, childOk.GetProperty("code").GetInt32());

        // 2. 用户引用：主属机构、职位及兼职机构软删时均拒绝恢复用户；引用恢复后可正常恢复并失效用户缓存
        var secOrgId = (await (await admin.PostJson("/api/v1/sys/org/add",
            new { parentId = 0, name = "兼职机构", code = "restore-sec-org", sort = 3, enabled = true })).ReadEnvelope())
            .GetProperty("data").GetInt64();
        var posId = (await (await admin.PostJson("/api/v1/sys/position/add",
            new { name = "测试岗位", code = "restore-pos", sort = 1, enabled = true })).ReadEnvelope())
            .GetProperty("data").GetInt64();

        var userId = (await (await admin.PostJson("/api/v1/sys/user", new
        {
            account = "restore_ref_user",
            name = "引用校验用户",
            password = "Test@123456!",
            orgId = childOrgId,
            positionId = posId,
            secondaryOrgs = new[] { new { orgId = secOrgId } },
            roleIds = Array.Empty<long>(),
            enabled = true,
        })).ReadEnvelope()).GetProperty("data").GetProperty("id").GetInt64();

        await admin.DeleteAsync($"/api/v1/sys/user/{userId}");
        await admin.DeleteAsync($"/api/v1/sys/org/{childOrgId}");

        var userFailOrg = await (await admin.PostJson($"/api/v1/sys/recycle/user/{userId}/restore", new { })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.OrgNotFound, userFailOrg.GetProperty("code").GetInt32());

        await admin.PostJson($"/api/v1/sys/recycle/org/{childOrgId}/restore", new { });
        await admin.DeleteAsync($"/api/v1/sys/position/{posId}");

        var userFailPos = await (await admin.PostJson($"/api/v1/sys/recycle/user/{userId}/restore", new { })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.PositionNotFound, userFailPos.GetProperty("code").GetInt32());

        await admin.PostJson($"/api/v1/sys/recycle/position/{posId}/restore", new { });
        await admin.DeleteAsync($"/api/v1/sys/org/{secOrgId}");

        var userFailSecOrg = await (await admin.PostJson($"/api/v1/sys/recycle/user/{userId}/restore", new { })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.OrgNotFound, userFailSecOrg.GetProperty("code").GetInt32());

        await admin.PostJson($"/api/v1/sys/recycle/org/{secOrgId}/restore", new { });
        await cache.SetAsync(CacheKeys.UserPermissions(userId), "cached-perm", TimeSpan.FromMinutes(5));
        await cache.SetAsync(CacheKeys.UserDataScope(userId), "cached-scope", TimeSpan.FromMinutes(5));
        var genBeforeUser = await cache.GetAsync<long>(CacheKeys.PortalGeneration);

        var userOk = await (await admin.PostJson($"/api/v1/sys/recycle/user/{userId}/restore", new { })).ReadEnvelope();
        Assert.Equal(0, userOk.GetProperty("code").GetInt32());
        Assert.Null(await cache.GetAsync<string>(CacheKeys.UserPermissions(userId)));
        Assert.Null(await cache.GetAsync<string>(CacheKeys.UserDataScope(userId)));
        Assert.True(await cache.GetAsync<long>(CacheKeys.PortalGeneration) > genBeforeUser);

        // 3. 菜单引用：顶级目录校验非空 ModuleId；子菜单(ModuleId==null)校验 ParentId，且恢复后触发菜单权限与 portal:gen 失效
        var menus = sp.GetRequiredService<IMenuService>();
        var modules = sp.GetRequiredService<IModuleService>();
        var moduleId = await modules.AddAsync(new ModuleInput { Code = "restore-mod", Title = "恢复测试模块", Enabled = true });
        var rootMenuId = await menus.CreateAsync(new MenuInput
        {
            ParentId = 0,
            Type = MenuType.Catalog,
            Title = "恢复根目录",
            ModuleId = moduleId,
            Enabled = true,
        });
        var childMenuId = await menus.CreateAsync(new MenuInput
        {
            ParentId = rootMenuId,
            Type = MenuType.Button,
            Title = "恢复子按钮",
            Permission = "GET:/api/v1/test/restore-menu",
            Enabled = true,
        });
        var roleId = await AddRole(admin, "菜单恢复角色", "restore-menu-role");
        await admin.PutJson("/api/v1/sys/role/menu", new { roleId, menuIds = new[] { childMenuId } });
        await admin.PutJson("/api/v1/sys/role/users", new { roleId, userIds = new[] { userId } });

        await menus.DeleteAsync(childMenuId);
        await menus.DeleteAsync(rootMenuId);
        await modules.DeleteAsync(moduleId);

        var childMenuFail = await (await admin.PostJson($"/api/v1/sys/recycle/menu/{childMenuId}/restore", new { })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.MenuInvalidParent, childMenuFail.GetProperty("code").GetInt32());

        var rootMenuFail = await (await admin.PostJson($"/api/v1/sys/recycle/menu/{rootMenuId}/restore", new { })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.ModuleNotFound, rootMenuFail.GetProperty("code").GetInt32());

        Assert.Equal(0, (await (await admin.PostJson($"/api/v1/sys/recycle/module/{moduleId}/restore", new { })).ReadEnvelope()).GetProperty("code").GetInt32());
        Assert.Equal(0, (await (await admin.PostJson($"/api/v1/sys/recycle/menu/{rootMenuId}/restore", new { })).ReadEnvelope()).GetProperty("code").GetInt32());

        await cache.SetAsync(CacheKeys.UserPermissions(userId), "cached-perm", TimeSpan.FromMinutes(5));
        var genBeforeMenu = await cache.GetAsync<long>(CacheKeys.PortalGeneration);
        var childMenuOk = await (await admin.PostJson($"/api/v1/sys/recycle/menu/{childMenuId}/restore", new { })).ReadEnvelope();
        Assert.Equal(0, childMenuOk.GetProperty("code").GetInt32());
        Assert.Null(await cache.GetAsync<string>(CacheKeys.UserPermissions(userId)));
        Assert.True(await cache.GetAsync<long>(CacheKeys.PortalGeneration) > genBeforeMenu);
        Assert.Null((await db.Queryable<SysMenu>().Where(m => m.Id == childMenuId).FirstAsync()).ModuleId);
    }

    [Fact]
    public async Task Custom_recycle_policies_roll_back_restore_and_purge_atomically_without_dirty_cache_invalidation()
    {
        var orgPolicy = new ConfigurableRecyclePolicy<SysOrg>();
        var userPolicy = new ConfigurableRecyclePolicy<SysUser>();

        using var f = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.AddSingleton<IRecyclePolicy<SysOrg>>(orgPolicy);
                s.AddSingleton<IRecyclePolicy<SysUser>>(userPolicy);
            },
        };
        var admin = await SuperAdminClient(f);

        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var cache = scope.ServiceProvider.GetRequiredService<ICacheProvider>();

        var orgId = (await (await admin.PostJson("/api/v1/sys/org/add",
            new { parentId = 0, name = "策略机构", code = "policy-org", sort = 1, enabled = true })).ReadEnvelope())
            .GetProperty("data").GetInt64();
        var roleId = await AddRole(admin, "策略角色", "policy-role");
        var userId = (await (await admin.PostJson("/api/v1/sys/user", new
        {
            account = "policy_user",
            name = "策略用户",
            password = "Test@123456!",
            roleIds = new[] { roleId },
            enabled = true,
        })).ReadEnvelope()).GetProperty("data").GetProperty("id").GetInt64();

        await admin.DeleteAsync($"/api/v1/sys/org/{orgId}");
        await admin.DeleteAsync($"/api/v1/sys/user/{userId}");

        // 1. BeforeRestoreAsync 抛异常 -> 事务回滚，IsDelete 仍为 true，唯一列保持 _del_{id}，缓存未失效
        orgPolicy.OnBeforeRestore = deleted =>
        {
            Assert.True(deleted.IsDelete);
            Assert.Equal($"policy-org_del_{orgId}", deleted.Code);
            throw new AdminException((ErrorCode)60101);
        };
        await cache.SetAsync(CacheKeys.UserDataScope(1), "keep-scope-1", TimeSpan.FromMinutes(5));

        var beforeOrgResp = await (await admin.PostJson($"/api/v1/sys/recycle/org/{orgId}/restore", new { })).ReadEnvelope();
        Assert.Equal(60101, beforeOrgResp.GetProperty("code").GetInt32());

        var orgAfterBeforeFail = await db.Queryable<SysOrg>().ClearFilter<ISoftDelete>().Where(o => o.Id == orgId).FirstAsync();
        Assert.True(orgAfterBeforeFail.IsDelete);
        Assert.Equal($"policy-org_del_{orgId}", orgAfterBeforeFail.Code);
        Assert.Equal("keep-scope-1", await cache.GetAsync<string>(CacheKeys.UserDataScope(1)));
        orgPolicy.OnBeforeRestore = null;

        // 2. AfterRestoreAsync 在同一事务内可见已还原行（IsDelete==false 且唯一列无后缀），抛异常后整笔事务回滚且缓存回调不触发
        var sawVisibleRestoredUserInTx = false;
        userPolicy.OnAfterRestore = async restored =>
        {
            Assert.False(restored.IsDelete);
            Assert.Equal("policy_user", restored.Account);
            sawVisibleRestoredUserInTx = await db.Queryable<SysUser>()
                .Where(u => u.Id == userId && u.Account == "policy_user")
                .AnyAsync();
            throw new AdminException((ErrorCode)60102);
        };
        await cache.SetAsync(CacheKeys.UserPermissions(userId), "keep-perm", TimeSpan.FromMinutes(5));
        await cache.SetAsync(CacheKeys.UserDataScope(userId), "keep-scope-user", TimeSpan.FromMinutes(5));
        var genBefore = await cache.GetAsync<long>(CacheKeys.PortalGeneration);

        var afterUserResp = await (await admin.PostJson($"/api/v1/sys/recycle/user/{userId}/restore", new { })).ReadEnvelope();
        Assert.Equal(60102, afterUserResp.GetProperty("code").GetInt32());
        Assert.True(sawVisibleRestoredUserInTx);

        var userAfterRollback = await db.Queryable<SysUser>().ClearFilter<ISoftDelete>().Where(u => u.Id == userId).FirstAsync();
        Assert.True(userAfterRollback.IsDelete);
        Assert.Equal($"policy_user_del_{userId}", userAfterRollback.Account);
        Assert.Equal("keep-perm", await cache.GetAsync<string>(CacheKeys.UserPermissions(userId)));
        Assert.Equal("keep-scope-user", await cache.GetAsync<string>(CacheKeys.UserDataScope(userId)));
        Assert.Equal(genBefore, await cache.GetAsync<long>(CacheKeys.PortalGeneration));
        userPolicy.OnAfterRestore = null;

        // 3. BeforePurgeAsync 抛异常 -> 软删行与关联行均不被物理删除
        userPolicy.OnBeforePurge = deleted =>
        {
            Assert.True(deleted.IsDelete);
            throw new AdminException((ErrorCode)60103);
        };
        var purgeUserResp = await (await admin.DeleteAsync($"/api/v1/sys/recycle/user/{userId}")).ReadEnvelope();
        Assert.Equal(60103, purgeUserResp.GetProperty("code").GetInt32());
        Assert.NotNull(await db.Queryable<SysUser>().ClearFilter<ISoftDelete>().Where(u => u.Id == userId).FirstAsync());
        Assert.NotEmpty(await db.Queryable<SysUserRole>().Where(ur => ur.UserId == userId).ToListAsync());
        userPolicy.OnBeforePurge = null;

        // 4. 策略放行后正常恢复成功并触发提交后缓存失效
        var restoreOk = await (await admin.PostJson($"/api/v1/sys/recycle/user/{userId}/restore", new { })).ReadEnvelope();
        Assert.Equal(0, restoreOk.GetProperty("code").GetInt32());
        Assert.Null(await cache.GetAsync<string>(CacheKeys.UserPermissions(userId)));
        Assert.Null(await cache.GetAsync<string>(CacheKeys.UserDataScope(userId)));
        Assert.True(await cache.GetAsync<long>(CacheKeys.PortalGeneration) > genBefore);
    }

    private sealed class ConfigurableRecyclePolicy<TEntity> : IRecyclePolicy<TEntity>
        where TEntity : SqlSugar.BaseEntity
    {
        public Action<TEntity>? OnBeforeRestore { get; set; }
        public Func<TEntity, Task>? OnAfterRestore { get; set; }
        public Action<TEntity>? OnBeforePurge { get; set; }

        public Task BeforeRestoreAsync(TEntity deletedEntity, CancellationToken cancellationToken = default)
        {
            OnBeforeRestore?.Invoke(deletedEntity);
            return Task.CompletedTask;
        }

        public Task AfterRestoreAsync(TEntity restoredEntity, CancellationToken cancellationToken = default) =>
            OnAfterRestore?.Invoke(restoredEntity) ?? Task.CompletedTask;

        public Task BeforePurgeAsync(TEntity deletedEntity, CancellationToken cancellationToken = default)
        {
            OnBeforePurge?.Invoke(deletedEntity);
            return Task.CompletedTask;
        }
    }
}
