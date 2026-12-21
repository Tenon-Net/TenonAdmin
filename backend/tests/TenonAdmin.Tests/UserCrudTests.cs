using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Tests;

/// <summary>
/// 用户管理基础 CRUD + 账号唯一 + 超管护栏(设计 §4)。
/// 密码相关安全细节见 <c>PasswordResetSecurityTests</c>/<c>ForcedPasswordChangeTests</c>,
/// 角色反查分页见 <c>UserRoleFilterTests</c>,资料扩展字段见 <c>UserProfileFieldsTests</c> —— 此处不重复覆盖。
/// </summary>
public class UserCrudTests
{
    private static async Task<HttpClient> SuperAdminClient(AdminAppFactory f)
    {
        var c = f.CreateClient();
        c.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await c.LoginToken("superAdmin", "Test@123456"));
        return c;
    }

    [Fact]
    public async Task Add_user_then_get_detail_returns_matching_account()
    {
        using var f = new AdminAppFactory();
        var admin = await SuperAdminClient(f);

        var add = await (await admin.PostJson("/api/v1/sys/user",
            new { account = "crud-add", password = "Test@123456", name = "Add Me", enabled = true, roleIds = Array.Empty<long>() })).ReadEnvelope();
        Assert.Equal(0, add.GetProperty("code").GetInt32());
        var data = add.GetProperty("data");
        var id = data.GetProperty("id").GetInt64();
        Assert.True(id > 0);
        Assert.Equal("Test@123456", data.GetProperty("initialPassword").GetString());   // 显式指定口令 → 原样回传

        var detail = await (await admin.GetAsync($"/api/v1/sys/user/{id}")).ReadEnvelope();
        Assert.Equal(0, detail.GetProperty("code").GetInt32());
        Assert.Equal("crud-add", detail.GetProperty("data").GetProperty("account").GetString());
    }

    [Fact]
    public async Task Add_user_with_existing_account_returns_AccountExists()
    {
        using var f = new AdminAppFactory();
        var admin = await SuperAdminClient(f);

        await (await admin.PostJson("/api/v1/sys/user",
            new { account = "dup-account", password = "Test@123456", name = "First", enabled = true, roleIds = Array.Empty<long>() })).ReadEnvelope();

        var second = await (await admin.PostJson("/api/v1/sys/user",
            new { account = "dup-account", password = "Test@123456", name = "Second", enabled = true, roleIds = Array.Empty<long>() })).ReadEnvelope();

        Assert.Equal((int)ErrorCode.AccountExists, second.GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task User_landline_can_be_added_edited_preserved_and_cleared()
    {
        using var f = new AdminAppFactory();
        var admin = await SuperAdminClient(f);

        var add = await (await admin.PostJson("/api/v1/sys/user",
            new { account = "crud-update", password = "Test@123456", name = "Old Name", tel = " 010-12345678-02 ", enabled = true, roleIds = Array.Empty<long>() })).ReadEnvelope();
        var id = add.GetProperty("data").GetProperty("id").GetInt64();
        var url = $"/api/v1/sys/user/{id}";
        var added = await (await admin.GetAsync(url)).ReadEnvelope();
        Assert.Equal("010-12345678-02", added.GetProperty("data").GetProperty("tel").GetString());

        var update = await (await admin.PutJson(url,
            new { name = "New Name", enabled = true, roleIds = Array.Empty<long>() })).ReadEnvelope();
        Assert.Equal(0, update.GetProperty("code").GetInt32());

        var detail = await (await admin.GetAsync(url)).ReadEnvelope();
        Assert.Equal("New Name", detail.GetProperty("data").GetProperty("name").GetString());
        Assert.Equal("010-12345678-02", detail.GetProperty("data").GetProperty("tel").GetString());

        var tooLong = await (await admin.PutJson(url,
            new { name = "New Name", tel = new string('0', 33), enabled = true })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.UserTelTooLong, tooLong.GetProperty("code").GetInt32());

        using var scope = f.Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IRepository<SysUser>>();
        var stale = await repo.GetByIdAsync(id);
        var changed = await (await admin.PutJson(url,
            new { name = "New Name", tel = "021-87654321", enabled = true })).ReadEnvelope();
        Assert.Equal(0, changed.GetProperty("code").GetInt32());
        // 使用更新前抓取的实体模拟其它资料写入，不得回滚座机。
        await repo.UpdateAsync(stale!);
        var revealed = await (await admin.GetAsync($"{url}/sensitive")).ReadEnvelope();
        Assert.Equal("021-87654321", revealed.GetProperty("data").GetProperty("tel").GetString());

        var cleared = await (await admin.PutJson(url,
            new { name = "New Name", tel = (string?)null, enabled = true })).ReadEnvelope();
        Assert.Equal(0, cleared.GetProperty("code").GetInt32());
        var afterClear = await (await admin.GetAsync(url)).ReadEnvelope();
        Assert.Null(afterClear.GetProperty("data").GetProperty("tel").GetString());
    }

    [Fact]
    public async Task User_remark_can_be_added_edited_preserved_and_cleared()
    {
        using var f = new AdminAppFactory();
        var admin = await SuperAdminClient(f);

        var add = await (await admin.PostJson("/api/v1/sys/user",
            new { account = "crud-remark", password = "Test@123456", name = "Remark User", remark = "  外派驻场人员  ", enabled = true, roleIds = Array.Empty<long>() })).ReadEnvelope();
        Assert.Equal(0, add.GetProperty("code").GetInt32());
        var id = add.GetProperty("data").GetProperty("id").GetInt64();
        var url = $"/api/v1/sys/user/{id}";

        var added = await (await admin.GetAsync(url)).ReadEnvelope();
        Assert.Equal("外派驻场人员", added.GetProperty("data").GetProperty("remark").GetString());

        var page = await (await admin.GetAsync("/api/v1/sys/user/page?Account=crud-remark")).ReadEnvelope();
        var row = Assert.Single(page.GetProperty("data").GetProperty("items").EnumerateArray());
        Assert.Equal("外派驻场人员", row.GetProperty("remark").GetString());

        // 省略 remark 字段更新其余资料时保留原备注
        var preserved = await (await admin.PutJson(url,
            new { name = "Remark User 2", enabled = true, roleIds = Array.Empty<long>() })).ReadEnvelope();
        Assert.Equal(0, preserved.GetProperty("code").GetInt32());
        var afterPreserve = await (await admin.GetAsync(url)).ReadEnvelope();
        Assert.Equal("Remark User 2", afterPreserve.GetProperty("data").GetProperty("name").GetString());
        Assert.Equal("外派驻场人员", afterPreserve.GetProperty("data").GetProperty("remark").GetString());

        // 超长备注返回业务码 UserRemarkTooLong
        var tooLong = await (await admin.PutJson(url,
            new { name = "Remark User 2", remark = new string('a', 257), enabled = true })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.UserRemarkTooLong, tooLong.GetProperty("code").GetInt32());

        // 显式更新与清空
        var updated = await (await admin.PutJson(url,
            new { name = "Remark User 2", remark = "  已调回总部  ", enabled = true })).ReadEnvelope();
        Assert.Equal(0, updated.GetProperty("code").GetInt32());
        var afterUpdate = await (await admin.GetAsync(url)).ReadEnvelope();
        Assert.Equal("已调回总部", afterUpdate.GetProperty("data").GetProperty("remark").GetString());

        var cleared = await (await admin.PutJson(url,
            new { name = "Remark User 2", remark = (string?)null, enabled = true })).ReadEnvelope();
        Assert.Equal(0, cleared.GetProperty("code").GetInt32());
        var afterClear = await (await admin.GetAsync(url)).ReadEnvelope();
        Assert.Null(afterClear.GetProperty("data").GetProperty("remark").GetString());
    }

    [Fact]
    public async Task Delete_user_removes_it_from_page()
    {
        using var f = new AdminAppFactory();
        var admin = await SuperAdminClient(f);

        var add = await (await admin.PostJson("/api/v1/sys/user",
            new { account = "crud-delete", password = "Test@123456", name = "Delete Me", enabled = true, roleIds = Array.Empty<long>() })).ReadEnvelope();
        var id = add.GetProperty("data").GetProperty("id").GetInt64();

        var delete = await (await admin.DeleteAsync($"/api/v1/sys/user/{id}")).ReadEnvelope();
        Assert.Equal(0, delete.GetProperty("code").GetInt32());

        var page = await (await admin.GetAsync("/api/v1/sys/user/page?Current=1&Size=100")).ReadEnvelope();
        var accounts = page.GetProperty("data").GetProperty("items").EnumerateArray()
            .Select(m => m.GetProperty("account").GetString()).ToList();
        Assert.DoesNotContain("crud-delete", accounts);
    }

    [Fact]
    public async Task Delete_super_admin_is_protected()
    {
        using var f = new AdminAppFactory();
        var admin = await SuperAdminClient(f);

        var delete = await (await admin.DeleteAsync("/api/v1/sys/user/1")).ReadEnvelope();
        Assert.Equal((int)ErrorCode.SuperAdminProtected, delete.GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Batch_delete_containing_super_admin_rejects_whole_batch()
    {
        using var f = new AdminAppFactory();
        var admin = await SuperAdminClient(f);

        var add = await (await admin.PostJson("/api/v1/sys/user",
            new { account = "crud-batch", password = "Test@123456", name = "Batch Me", enabled = true, roleIds = Array.Empty<long>() })).ReadEnvelope();
        var id = add.GetProperty("data").GetProperty("id").GetInt64();

        var batch = await (await admin.PostJson("/api/v1/sys/user/batch-delete",
            new { ids = new[] { id, 1L } })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.SuperAdminProtected, batch.GetProperty("code").GetInt32());

        // 整批拒绝:随批的普通用户也不该被删掉(不是"删其余、跳超管"的部分成功)
        var page = await (await admin.GetAsync("/api/v1/sys/user/page?Current=1&Size=100")).ReadEnvelope();
        var accounts = page.GetProperty("data").GetProperty("items").EnumerateArray()
            .Select(m => m.GetProperty("account").GetString()).ToList();
        Assert.Contains("crud-batch", accounts);
    }

    [Fact]
    public async Task Set_enabled_disable_then_enable_flips_flag_on_normal_user()
    {
        using var f = new AdminAppFactory();
        var admin = await SuperAdminClient(f);

        var add = await (await admin.PostJson("/api/v1/sys/user",
            new { account = "crud-toggle", password = "Test@123456", name = "Toggle Me", enabled = true, roleIds = Array.Empty<long>() })).ReadEnvelope();
        var id = add.GetProperty("data").GetProperty("id").GetInt64();

        var disable = await (await admin.PutJson($"/api/v1/sys/user/{id}/enabled", new { enabled = false })).ReadEnvelope();
        Assert.Equal(0, disable.GetProperty("code").GetInt32());
        var afterDisable = await (await admin.GetAsync($"/api/v1/sys/user/{id}")).ReadEnvelope();
        Assert.False(afterDisable.GetProperty("data").GetProperty("enabled").GetBoolean());

        var enable = await (await admin.PutJson($"/api/v1/sys/user/{id}/enabled", new { enabled = true })).ReadEnvelope();
        Assert.Equal(0, enable.GetProperty("code").GetInt32());
        var afterEnable = await (await admin.GetAsync($"/api/v1/sys/user/{id}")).ReadEnvelope();
        Assert.True(afterEnable.GetProperty("data").GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task Set_enabled_disable_on_super_admin_is_protected()
    {
        using var f = new AdminAppFactory();
        var admin = await SuperAdminClient(f);

        var disable = await (await admin.PutJson("/api/v1/sys/user/1/enabled", new { enabled = false })).ReadEnvelope();
        Assert.Equal((int)ErrorCode.SuperAdminProtected, disable.GetProperty("code").GetInt32());
    }
}
