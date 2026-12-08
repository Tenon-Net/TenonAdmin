using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Tests;

/// <summary>
/// 角色复制（克隆）的 HTTP 级回归测试：
/// 覆盖菜单与数据范围同事务克隆、不复制成员、默认/自定义名称编码去重与 64 字符上限、
/// 选择性复制开关、重复编码拦截、缺角不存在与非超管拦截。
/// </summary>
public class RoleCopyTests
{
    private static async Task<HttpClient> SuperAdminClient(AdminAppFactory f)
    {
        var c = f.CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await c.LoginToken("superAdmin", "Test@123456"));
        return c;
    }

    private static async Task<long> CreateSourceRoleAsync(
        HttpClient c,
        string name = "运维审计",
        string code = "ops_audit",
        bool isDelegatable = true,
        long[]? menuIds = null,
        DataScopeType scopeType = DataScopeType.Custom,
        long[]? customOrgIds = null)
    {
        var add = await (await c.PostJson("/api/v1/sys/role/add", new
        {
            name,
            code,
            sort = 9,
            enabled = true,
            remark = "源角色备注",
            isDelegatable,
        })).ReadEnvelope();
        Assert.Equal(0, add.GetProperty("code").GetInt32());
        var roleId = add.GetProperty("data").GetInt64();

        if (menuIds is { Length: > 0 })
        {
            var menuRes = await (await c.PutJson("/api/v1/sys/role/menu", new { roleId, menuIds })).ReadEnvelope();
            Assert.Equal(0, menuRes.GetProperty("code").GetInt32());
        }

        var dsRes = await (await c.PutJson("/api/v1/sys/role/datascope", new
        {
            roleId,
            scopeType = (int)scopeType,
            customOrgIds = customOrgIds ?? [],
        })).ReadEnvelope();
        Assert.Equal(0, dsRes.GetProperty("code").GetInt32());

        return roleId;
    }

    [Fact]
    public async Task Copy_clones_menus_data_scope_and_metadata_without_users()
    {
        using var f = new AdminAppFactory();
        var c = await SuperAdminClient(f);

        var sourceId = await CreateSourceRoleAsync(
            c,
            name: "区域运营",
            code: "regional_ops",
            isDelegatable: true,
            menuIds: [11L, 12L],
            scopeType: DataScopeType.Custom,
            customOrgIds: [3L, 7L]);

        // 源角色挂接一个成员，验证复制不会把成员一起带走
        var userRes = await (await c.PostJson("/api/v1/sys/user", new
        {
            account = "copy_src_user",
            password = "Test@123456",
            name = "成员A",
            enabled = true,
            roleIds = new[] { sourceId },
        })).ReadEnvelope();
        Assert.Equal(0, userRes.GetProperty("code").GetInt32());
        var memberId = userRes.GetProperty("data").GetProperty("id").GetInt64();

        var copyEnv = await (await c.PostJson($"/api/v1/sys/role/{sourceId}/copy", new { })).ReadEnvelope();
        Assert.Equal(0, copyEnv.GetProperty("code").GetInt32());
        var copyId = copyEnv.GetProperty("data").GetInt64();
        Assert.NotEqual(sourceId, copyId);

        // 验证基本信息 + 可转授标志 + 备注 + 排序
        var detail = (await (await c.GetAsync($"/api/v1/sys/role/{copyId}")).ReadEnvelope()).GetProperty("data");
        Assert.Equal("区域运营-副本", detail.GetProperty("name").GetString());
        Assert.Equal("regional_ops_copy", detail.GetProperty("code").GetString());
        Assert.Equal(9, detail.GetProperty("sort").GetInt32());
        Assert.True(detail.GetProperty("enabled").GetBoolean());
        Assert.True(detail.GetProperty("isDelegatable").GetBoolean());
        Assert.Equal("源角色备注", detail.GetProperty("remark").GetString());

        // 验证菜单克隆一致
        var clonedMenus = (await (await c.GetAsync($"/api/v1/sys/role/{copyId}/menus")).ReadEnvelope())
            .GetProperty("data").EnumerateArray().Select(x => x.GetInt64()).OrderBy(x => x).ToArray();
        Assert.Equal([11L, 12L], clonedMenus);

        // 验证数据范围与自定义机构一致
        var clonedScope = (await (await c.GetAsync($"/api/v1/sys/role/{copyId}/datascope")).ReadEnvelope()).GetProperty("data");
        Assert.Equal((int)DataScopeType.Custom, clonedScope.GetProperty("scopeType").GetInt32());
        var orgIds = clonedScope.GetProperty("customOrgIds").GetString()!
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(long.Parse)
            .OrderBy(x => x)
            .ToArray();
        Assert.Equal([3L, 7L], orgIds);

        // 验证用户未复制，且源角色成员完好
        var copyUsers = (await (await c.GetAsync($"/api/v1/sys/role/{copyId}/users")).ReadEnvelope())
            .GetProperty("data").EnumerateArray().Select(x => x.GetInt64()).ToArray();
        Assert.Empty(copyUsers);

        var sourceUsers = (await (await c.GetAsync($"/api/v1/sys/role/{sourceId}/users")).ReadEnvelope())
            .GetProperty("data").EnumerateArray().Select(x => x.GetInt64()).ToArray();
        Assert.Equal([memberId], sourceUsers);
    }

    [Fact]
    public async Task Copy_disambiguates_codes_and_respects_64_char_limit_and_custom_input()
    {
        using var f = new AdminAppFactory();
        var c = await SuperAdminClient(f);

        var longName = new string('角', 64);
        var longCode = new string('c', 64);
        var sourceId = await CreateSourceRoleAsync(c, name: longName, code: longCode, menuIds: [11L]);

        var firstCopyId = (await (await c.PostJson($"/api/v1/sys/role/{sourceId}/copy", new { })).ReadEnvelope())
            .GetProperty("data").GetInt64();
        var secondCopyId = (await (await c.PostJson($"/api/v1/sys/role/{sourceId}/copy", new { })).ReadEnvelope())
            .GetProperty("data").GetInt64();

        var first = (await (await c.GetAsync($"/api/v1/sys/role/{firstCopyId}")).ReadEnvelope()).GetProperty("data");
        var second = (await (await c.GetAsync($"/api/v1/sys/role/{secondCopyId}")).ReadEnvelope()).GetProperty("data");
        Assert.Equal(64, first.GetProperty("name").GetString()!.Length);
        Assert.Equal(64, first.GetProperty("code").GetString()!.Length);
        Assert.EndsWith("-副本", first.GetProperty("name").GetString());
        Assert.EndsWith("_copy", first.GetProperty("code").GetString());
        Assert.EndsWith("_copy2", second.GetProperty("code").GetString());

        // 自定义名称编码 + 选择性关闭菜单/数据范围复制
        var selectiveId = (await (await c.PostJson($"/api/v1/sys/role/{sourceId}/copy", new
        {
            name = "纯壳角色",
            code = "shell_only",
            copyMenus = false,
            copyDataScope = false,
        })).ReadEnvelope()).GetProperty("data").GetInt64();

        var selective = (await (await c.GetAsync($"/api/v1/sys/role/{selectiveId}")).ReadEnvelope()).GetProperty("data");
        Assert.Equal("纯壳角色", selective.GetProperty("name").GetString());
        Assert.Equal("shell_only", selective.GetProperty("code").GetString());

        var selectiveMenus = (await (await c.GetAsync($"/api/v1/sys/role/{selectiveId}/menus")).ReadEnvelope())
            .GetProperty("data").EnumerateArray().ToArray();
        Assert.Empty(selectiveMenus);

        var selectiveScope = (await (await c.GetAsync($"/api/v1/sys/role/{selectiveId}/datascope")).ReadEnvelope())
            .GetProperty("data");
        Assert.Equal(JsonValueKind.Null, selectiveScope.ValueKind);
    }

    [Fact]
    public async Task Copy_rejects_duplicate_code_and_missing_role()
    {
        using var f = new AdminAppFactory();
        var c = await SuperAdminClient(f);

        var sourceId = await CreateSourceRoleAsync(c, name: "源角色", code: "dup_copy_src");
        await CreateSourceRoleAsync(c, name: "已占用", code: "taken_code");

        var dupEnv = await (await c.PostJson($"/api/v1/sys/role/{sourceId}/copy", new { code = "taken_code" })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.RoleCodeExists, dupEnv.GetProperty("code").GetInt32());

        var missingEnv = await (await c.PostJson("/api/v1/sys/role/999999999/copy", new { })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.RoleNotFound, missingEnv.GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task NonSuperAdmin_cannot_copy_role_even_with_route_menu()
    {
        using var f = new AdminAppFactory();
        long sourceRoleId;
        var opAccount = "copy_op_" + Guid.CreateVersion7().ToString("N")[..6];
        const string opPassword = "Op@123456";

        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var roles = sp.GetRequiredService<IRepository<SysRole>>();
            var menus = sp.GetRequiredService<IRepository<SysMenu>>();
            var rbac = sp.GetRequiredService<IRbacService>();
            var users = sp.GetRequiredService<IUserService>();

            var srcRole = new SysRole { Name = "被复制目标", Code = "copy_tgt_" + Guid.CreateVersion7().ToString("N")[..6], Enabled = true };
            var opRole = new SysRole { Name = "非超管操作者", Code = "copy_op_" + Guid.CreateVersion7().ToString("N")[..6], Enabled = true };
            await roles.InsertAsync(srcRole);
            await roles.InsertAsync(opRole);
            sourceRoleId = srcRole.Id;

            var allMenuIds = await menus.AsQueryable().Select(m => m.Id).ToListAsync();
            await rbac.SetRoleMenusAsync(opRole.Id, allMenuIds);
            await users.AddAsync(new AddUserInput
            {
                Account = opAccount,
                Password = opPassword,
                Name = "操作者",
                Enabled = true,
                RoleIds = [opRole.Id],
            });
        }

        var c = f.CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await c.LoginToken(opAccount, opPassword));
        var env = await (await c.PostJson($"/api/v1/sys/role/{sourceRoleId}/copy", new { })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.SuperAdminRequired, env.GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Copy_reads_and_writes_menus_and_data_scope_through_custom_IRbacService()
    {
        var probe = new ExternalRbacSpy([101L, 102L], DataScopeType.Custom, "10,20");
        using var f = new AdminAppFactory
        {
            Overrides = services =>
            {
                var descriptor = services.Single(d => d.ServiceType == typeof(IRbacService));
                services.Remove(descriptor);
                services.AddScoped<IRbacService>(_ => probe);
            },
        };
        var c = await SuperAdminClient(f);

        var sourceId = (await (await c.PostJson("/api/v1/sys/role/add", new
        {
            name = "外部授权源",
            code = "ext_rbac_src",
            sort = 1,
            enabled = true,
        })).ReadEnvelope()).GetProperty("data").GetInt64();

        var copyId = (await (await c.PostJson($"/api/v1/sys/role/{sourceId}/copy", new { })).ReadEnvelope())
            .GetProperty("data").GetInt64();

        Assert.Equal([sourceId], probe.ReadMenusFor);
        Assert.Equal([sourceId], probe.ReadScopeFor);
        Assert.Single(probe.WrittenMenus, x => x.RoleId == copyId && x.MenuIds.SequenceEqual([101L, 102L]));
        Assert.Single(probe.WrittenScopes, x => x.RoleId == copyId && x.ScopeType == DataScopeType.Custom && x.OrgIds.SequenceEqual([10L, 20L]));
    }

    private sealed class ExternalRbacSpy(long[] sourceMenus, DataScopeType scopeType, string customOrgCsv) : IRbacService
    {
        public List<long> ReadMenusFor { get; } = [];
        public List<long> ReadScopeFor { get; } = [];
        public List<(long RoleId, long[] MenuIds)> WrittenMenus { get; } = [];
        public List<(long RoleId, DataScopeType ScopeType, long[] OrgIds)> WrittenScopes { get; } = [];

        public Task<IReadOnlyCollection<long>> GetRoleMenuIdsAsync(long roleId)
        {
            ReadMenusFor.Add(roleId);
            return Task.FromResult<IReadOnlyCollection<long>>(sourceMenus);
        }

        public Task SetRoleMenusAsync(long roleId, IReadOnlyCollection<long> menuIds)
        {
            WrittenMenus.Add((roleId, [.. menuIds]));
            return Task.CompletedTask;
        }

        public Task<SysRoleDataScope?> GetRoleDataScopeAsync(long roleId)
        {
            ReadScopeFor.Add(roleId);
            return Task.FromResult<SysRoleDataScope?>(new SysRoleDataScope
            {
                RoleId = roleId,
                ScopeType = scopeType,
                CustomOrgIds = customOrgCsv,
            });
        }

        public Task SetRoleDataScopeAsync(long roleId, DataScopeType st, IReadOnlyCollection<long>? customOrgIds = null)
        {
            WrittenScopes.Add((roleId, st, customOrgIds is null ? [] : [.. customOrgIds]));
            return Task.CompletedTask;
        }

        public Task SetUserRolesAsync(long userId, IReadOnlyCollection<long> roleIds) => Task.CompletedTask;
        public Task<IReadOnlyCollection<long>> GetUserRoleIdsAsync(long userId) => Task.FromResult<IReadOnlyCollection<long>>([]);
        public Task<IReadOnlyCollection<long>> GetRoleUserIdsAsync(long roleId) => Task.FromResult<IReadOnlyCollection<long>>([]);
        public Task SetRoleUsersAsync(long roleId, IReadOnlyCollection<long> userIds) => Task.CompletedTask;
        public Task InvalidatePermissionsByMenuAsync(long menuId) => Task.CompletedTask;
        public Task InvalidateAllScopesAsync() => Task.CompletedTask;
        public Task InvalidateByRoleAsync(long roleId) => Task.CompletedTask;
        public Task OnRoleDeletedAsync(long roleId) => Task.CompletedTask;
    }
}
