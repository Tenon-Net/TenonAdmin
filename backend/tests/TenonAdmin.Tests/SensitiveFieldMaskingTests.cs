using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TenonAdmin.Core;
using TenonAdmin.Excel;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Tests;

/// <summary>
/// 敏感字段展示脱敏与受审计按需揭敏闭环测试：
/// 覆盖默认脱敏规则、DI 前置替换、用户分页/详情/导出脱敏、无敏权编辑保留原值、以及揭敏端点的权限/数据范围/操作日志。
/// </summary>
public class SensitiveFieldMaskingTests
{
    private static HttpClient WithToken(HttpClient c, string token)
    {
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    private static void UseRealExcelCodecs(IServiceCollection s)
    {
        s.Replace(ServiceDescriptor.Singleton<IExcelReader, MiniExcelReader>());
        s.Replace(ServiceDescriptor.Singleton<IExcelWriter, MiniExcelWriter>());
        s.Replace(ServiceDescriptor.Singleton<IExcelTemplateBuilder, OpenXmlTemplateBuilder>());
    }

    private sealed class CustomMasker : ISensitiveFieldMasker
    {
        public string? Mask(string? value, SensitiveMaskKind kind = SensitiveMaskKind.Generic) =>
            string.IsNullOrEmpty(value) ? value : $"MASK:{kind}";
    }

    private static async Task<(string account, string password)> SeedOperatorAsync(
        AdminAppFactory f,
        long[] menuIds,
        long orgId = 3,
        DataScopeType scopeType = DataScopeType.All)
    {
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var roles = sp.GetRequiredService<IRepository<SysRole>>();
        var rbac = sp.GetRequiredService<IRbacService>();
        var users = sp.GetRequiredService<IUserService>();

        var role = new SysRole
        {
            Name = "敏感测试角色",
            Code = "sens-role-" + Guid.NewGuid().ToString("N")[..12],
            Enabled = true,
        };
        await roles.InsertAsync(role);
        await rbac.SetRoleMenusAsync(role.Id, menuIds);
        await rbac.SetRoleDataScopeAsync(role.Id, scopeType);

        var account = "sens-op-" + Guid.NewGuid().ToString("N")[..12];
        const string password = "Sens@123456";
        await users.AddAsync(new AddUserInput
        {
            Account = account,
            Password = password,
            Name = "脱敏测试操作员",
            OrgId = orgId,
            Enabled = true,
            RoleIds = [role.Id],
        });
        return (account, password);
    }

    private static async Task<long> AddTargetUserAsync(
        AdminAppFactory f,
        string account,
        string? phone,
        string? email,
        long orgId = 3,
        string? tel = null)
    {
        using var scope = f.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserService>();
        var added = await users.AddAsync(new AddUserInput
        {
            Account = account,
            Password = "Target@123456",
            Name = "目标用户",
            Phone = phone,
            Tel = tel,
            Email = email,
            OrgId = orgId,
            Enabled = true,
        });
        return added.Id;
    }

    [Fact]
    public void DefaultSensitiveFieldMasker_masks_all_kinds_and_edge_cases()
    {
        var masker = new DefaultSensitiveFieldMasker();

        Assert.Null(masker.Mask(null, SensitiveMaskKind.Phone));
        Assert.Equal("", masker.Mask("", SensitiveMaskKind.Email));
        Assert.Equal("   ", masker.Mask("   ", SensitiveMaskKind.Generic));

        // 手机号不同长度
        Assert.Equal("138****8000", masker.Mask("13800138000", SensitiveMaskKind.Phone));
        Assert.Equal("12****67", masker.Mask("1234567", SensitiveMaskKind.Phone));
        Assert.Equal("1****", masker.Mask("123", SensitiveMaskKind.Phone));
        Assert.Equal("*", masker.Mask("9", SensitiveMaskKind.Phone));

        // 邮箱本地部分不同长度与非法回落
        Assert.Equal("al***@example.com", masker.Mask("alice@example.com", SensitiveMaskKind.Email));
        Assert.Equal("a*@example.com", masker.Mask("ab@example.com", SensitiveMaskKind.Email));
        Assert.Equal("*@example.com", masker.Mask("a@example.com", SensitiveMaskKind.Email));
        Assert.Equal("no****in", masker.Mask("no-domain", SensitiveMaskKind.Email));

        // 身份证号 & 银行卡号 & 姓名（含 CJK 与 Unicode 代理对） & 通用
        Assert.Equal("110***********123X", masker.Mask("11010119900101123X", SensitiveMaskKind.IdCard));
        Assert.Equal("6222****0123", masker.Mask("6222020200000123", SensitiveMaskKind.BankCard));
        Assert.Equal("张*", masker.Mask("张三", SensitiveMaskKind.Name));
        Assert.Equal("欧*娜", masker.Mask("欧阳娜", SensitiveMaskKind.Name));
        Assert.Equal("张*丰", masker.Mask("张三丰", SensitiveMaskKind.Name));
        Assert.Equal("𠀀*丰", masker.Mask("𠀀三丰", SensitiveMaskKind.Name));
        Assert.Equal("se****et", masker.Mask("secret", SensitiveMaskKind.Generic));
    }

    [Fact]
    public async Task PreRegistered_ISensitiveFieldMasker_wins_over_default_and_shapes_UserService()
    {
        var id = $"maskdi-{Guid.NewGuid():N}";
        var dbFile = Path.Combine(Path.GetTempPath(), $"tenon-{id}.db");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new AdminCacheOptions());
        services.AddSingleton(new AdminIdOptions { WorkerId = 0 });
        services.AddSingleton(new AdminJobsOptions());
        services.AddSingleton<ISensitiveFieldMasker, CustomMasker>();

        var dbOptions = new AdminDatabaseOptions { DbType = TestDb.DbType, ConnectionString = TestDb.ConnectionString(id, dbFile) };
        services.AddSingleton(dbOptions);
        services.AddTenonAdminSqlSugar(dbOptions, [typeof(ServicesSetup).Assembly]);
        services.AddTenonAdminServices();

        await using var sp = services.BuildServiceProvider();
        Assert.IsType<CustomMasker>(sp.GetRequiredService<ISensitiveFieldMasker>());
        TestDb.Cleanup(id, dbFile);

        using var f = new AdminAppFactory
        {
            Overrides = s => s.Replace(ServiceDescriptor.Singleton<ISensitiveFieldMasker, CustomMasker>()),
        };
        using var scope = f.Services.CreateScope();
        var userService = scope.ServiceProvider.GetRequiredService<IUserService>();
        await userService.AddAsync(new AddUserInput
        {
            Account = "custom-mask-u",
            Password = "User@123456",
            Name = "自定义脱敏",
            Phone = "13800138000",
            Email = "custom@example.com",
            Enabled = true,
        });

        var page = await userService.PageAsync(new UserPageInput { Account = "custom-mask-u", Current = 1, Size = 10 });
        var row = Assert.Single(page.Items);
        Assert.Equal("MASK:Phone", row.Phone);
        Assert.Equal("MASK:Email", row.Email);
    }

    [Fact]
    public async Task Page_masks_by_default_even_for_superAdmin_while_detail_depends_on_permission()
    {
        using var f = new AdminAppFactory();
        var targetId = await AddTargetUserAsync(f, "mask-target-1", "13800138000", "alice@example.com", tel: "010-12345678");

        // 1. 超管调分页默认脱敏；调详情仍返回明文且 sensitiveMasked=false
        var superClient = f.CreateClient();
        WithToken(superClient, await superClient.LoginToken("superAdmin", "Test@123456"));

        var pageData = (await (await superClient.GetAsync("/api/v1/sys/user/page?account=mask-target-1")).ReadEnvelope())
            .GetProperty("data").GetProperty("items");
        var pageRow = Assert.Single(pageData.EnumerateArray());
        Assert.Equal("138****8000", pageRow.GetProperty("phone").GetString());
        Assert.Equal("al***@example.com", pageRow.GetProperty("email").GetString());
        Assert.False(pageRow.TryGetProperty("tel", out _));

        var superDetail = (await (await superClient.GetAsync($"/api/v1/sys/user/{targetId}")).ReadEnvelope()).GetProperty("data");
        Assert.Equal("13800138000", superDetail.GetProperty("phone").GetString());
        Assert.Equal("alice@example.com", superDetail.GetProperty("email").GetString());
        Assert.Equal("010-12345678", superDetail.GetProperty("tel").GetString());
        Assert.False(superDetail.GetProperty("sensitiveMasked").GetBoolean());

        // 通过详情端点读取明文也必须留痕操作日志（且不泄露明文联系方式进 ParamJson）
        using (var detailLogScope = f.Services.CreateScope())
        {
            var detailLogs = await detailLogScope.ServiceProvider.GetRequiredService<IRepository<SysOpLog>>()
                .AsQueryable()
                .Where(l => l.Title == "查看用户详情" && l.HttpMethod == "GET" && l.Path == $"/api/v1/sys/user/{targetId}")
                .ToListAsync();
            var detailLog = Assert.Single(detailLogs);
            Assert.DoesNotContain("13800138000", detailLog.ParamJson ?? "");
            Assert.DoesNotContain("alice@example.com", detailLog.ParamJson ?? "");
        }

        // 2. 只有详情权(50)、没有揭敏权(167)的操作员 → 详情脱敏且 sensitiveMasked=true
        var (noRevealAcc, noRevealPwd) = await SeedOperatorAsync(f, [11, 50]);
        var noRevealClient = f.CreateClient();
        WithToken(noRevealClient, await noRevealClient.LoginToken(noRevealAcc, noRevealPwd));

        var maskedDetail = (await (await noRevealClient.GetAsync($"/api/v1/sys/user/{targetId}")).ReadEnvelope()).GetProperty("data");
        Assert.Equal("138****8000", maskedDetail.GetProperty("phone").GetString());
        Assert.Equal("al***@example.com", maskedDetail.GetProperty("email").GetString());
        Assert.Equal("010****5678", maskedDetail.GetProperty("tel").GetString());
        Assert.True(maskedDetail.GetProperty("sensitiveMasked").GetBoolean());

        // 3. 授予揭敏权(167)后 → 详情返回明文且 sensitiveMasked=false
        var (withRevealAcc, withRevealPwd) = await SeedOperatorAsync(f, [11, 50, 167]);
        var withRevealClient = f.CreateClient();
        WithToken(withRevealClient, await withRevealClient.LoginToken(withRevealAcc, withRevealPwd));

        var plainDetail = (await (await withRevealClient.GetAsync($"/api/v1/sys/user/{targetId}")).ReadEnvelope()).GetProperty("data");
        Assert.Equal("13800138000", plainDetail.GetProperty("phone").GetString());
        Assert.Equal("alice@example.com", plainDetail.GetProperty("email").GetString());
        Assert.Equal("010-12345678", plainDetail.GetProperty("tel").GetString());
        Assert.False(plainDetail.GetProperty("sensitiveMasked").GetBoolean());
    }

    [Fact]
    public async Task Export_masks_when_lacking_reveal_permission_and_returns_plaintext_when_granted()
    {
        using var f = new AdminAppFactory { Overrides = UseRealExcelCodecs };
        await AddTargetUserAsync(f, "export-sens-1", "13912345678", "bob@example.com");

        // 只有导出权(130)无揭敏权(167) → 导出的 xlsx 中手机号和邮箱被脱敏
        var (noRevealAcc, noRevealPwd) = await SeedOperatorAsync(f, [130]);
        var noRevealClient = f.CreateClient();
        WithToken(noRevealClient, await noRevealClient.LoginToken(noRevealAcc, noRevealPwd));

        var maskedResp = await noRevealClient.GetAsync("/api/v1/sys/user/export?account=export-sens-1&columns=Account,Phone,Email");
        Assert.Equal(HttpStatusCode.OK, maskedResp.StatusCode);
        var exportMap = new Dictionary<string, string>
        {
            ["登录账号"] = "Account",
            ["手机号"] = "Phone",
            ["邮箱"] = "Email",
        };
        await using (var ms = new MemoryStream(await maskedResp.Content.ReadAsByteArrayAsync()))
        {
            using var scope = f.Services.CreateScope();
            var reader = scope.ServiceProvider.GetRequiredService<IExcelReader>();
            var rows = new List<IReadOnlyDictionary<string, string?>>();
            await foreach (var r in reader.ReadRowsAsync(ms, exportMap))
                rows.Add(r);
            var row = Assert.Single(rows);
            Assert.Equal("139****5678", row["Phone"]);
            Assert.Equal("bo***@example.com", row["Email"]);
        }

        // 拥有揭敏权(167) → 导出返回明文
        var (withRevealAcc, withRevealPwd) = await SeedOperatorAsync(f, [130, 167]);
        var withRevealClient = f.CreateClient();
        WithToken(withRevealClient, await withRevealClient.LoginToken(withRevealAcc, withRevealPwd));

        var plainResp = await withRevealClient.GetAsync("/api/v1/sys/user/export?account=export-sens-1&columns=Account,Phone,Email");
        Assert.Equal(HttpStatusCode.OK, plainResp.StatusCode);
        await using (var ms = new MemoryStream(await plainResp.Content.ReadAsByteArrayAsync()))
        {
            using var scope = f.Services.CreateScope();
            var reader = scope.ServiceProvider.GetRequiredService<IExcelReader>();
            var rows = new List<IReadOnlyDictionary<string, string?>>();
            await foreach (var r in reader.ReadRowsAsync(ms, exportMap))
                rows.Add(r);
            var row = Assert.Single(rows);
            Assert.Equal("13912345678", row["Phone"]);
            Assert.Equal("bob@example.com", row["Email"]);
        }
    }

    [Fact]
    public async Task Update_without_reveal_permission_preserves_original_phone_and_email_on_masked_echo()
    {
        using var f = new AdminAppFactory();
        var targetId = await AddTargetUserAsync(f, "edit-echo-1", "13700009999", "carol@example.com");

        // 有详情(50)与更新(51)权，但无揭敏权(167)
        var (acc, pwd) = await SeedOperatorAsync(f, [50, 51]);
        var opClient = f.CreateClient();
        WithToken(opClient, await opClient.LoginToken(acc, pwd));

        var detail = (await (await opClient.GetAsync($"/api/v1/sys/user/{targetId}")).ReadEnvelope()).GetProperty("data");
        var maskedPhone = detail.GetProperty("phone").GetString();
        var maskedEmail = detail.GetProperty("email").GetString();
        Assert.Equal("137****9999", maskedPhone);
        Assert.Equal("ca***@example.com", maskedEmail);

        // 回送脱敏回显串并修改姓名
        var updateResp = await opClient.PutJson($"/api/v1/sys/user/{targetId}", new
        {
            name = "已改名保留敏感字段",
            nickname = "新昵称",
            phone = maskedPhone,
            email = maskedEmail,
            enabled = true,
            roleIds = Array.Empty<long>(),
        });
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
        Assert.Equal(0, (await updateResp.ReadEnvelope()).GetProperty("code").GetInt32());

        // 数据库原始手机号和邮箱必须完好保留
        using var scope = f.Services.CreateScope();
        var saved = await scope.ServiceProvider.GetRequiredService<IRepository<SysUser>>().GetByIdAsync(targetId);
        Assert.NotNull(saved);
        Assert.Equal("已改名保留敏感字段", saved!.Name);
        Assert.Equal("13700009999", saved.Phone);
        Assert.Equal("carol@example.com", saved.Email);
    }

    [Fact]
    public async Task PreserveSensitiveFields_prevents_stale_mask_overwrite_even_when_phone_changed_or_permission_granted()
    {
        using var f = new AdminAppFactory();
        var targetId = await AddTargetUserAsync(f, "edit-race-1", "13700001111", "race@example.com", tel: "010-12345678");

        // 1. 管理员打开表单时仅拿到脱敏值
        var (acc, pwd) = await SeedOperatorAsync(f, [50, 51]);
        var opClient = f.CreateClient();
        WithToken(opClient, await opClient.LoginToken(acc, pwd));
        var detail = (await (await opClient.GetAsync($"/api/v1/sys/user/{targetId}")).ReadEnvelope()).GetProperty("data");
        Assert.True(detail.GetProperty("sensitiveMasked").GetBoolean());

        // 2. 编辑期间用户自己修改了新手机号（或他人已更新为新号码）
        using (var midScope = f.Services.CreateScope())
        {
            var repo = midScope.ServiceProvider.GetRequiredService<IRepository<SysUser>>();
            var entity = await repo.GetByIdAsync(targetId);
            entity!.Phone = "13988887777";
            entity.Email = "updated-race@example.com";
            await repo.UpdateAsync(entity);
        }

        // 3. 管理员携带过时脱敏回显 + preserveSensitiveFields=true 提交更新 → 新真值仍被保留，不会写成 **** 掩码
        var updateResp = await opClient.PutJson($"/api/v1/sys/user/{targetId}", new
        {
            name = "竞态安全更新",
            phone = detail.GetProperty("phone").GetString(),
            tel = detail.GetProperty("tel").GetString(),
            email = detail.GetProperty("email").GetString(),
            preserveSensitiveFields = true,
            enabled = true,
            roleIds = Array.Empty<long>(),
        });
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);

        // 4. 超管同样带 preserveSensitiveFields=true 更新 → 即使超管可看明文也保留库中原值
        var superClient = f.CreateClient();
        WithToken(superClient, await superClient.LoginToken("superAdmin", "Test@123456"));
        var superUpdate = await superClient.PutJson($"/api/v1/sys/user/{targetId}", new
        {
            name = "超管也保留敏感字段",
            phone = (string?)null,
            tel = (string?)null,
            email = (string?)null,
            preserveSensitiveFields = true,
            enabled = true,
            roleIds = Array.Empty<long>(),
        });
        Assert.Equal(HttpStatusCode.OK, superUpdate.StatusCode);

        using var verifyScope = f.Services.CreateScope();
        var finalUser = await verifyScope.ServiceProvider.GetRequiredService<IRepository<SysUser>>().GetByIdAsync(targetId);
        Assert.NotNull(finalUser);
        Assert.Equal("超管也保留敏感字段", finalUser!.Name);
        Assert.Equal("13988887777", finalUser.Phone);
        Assert.Equal("010-12345678", finalUser.Tel);
        Assert.Equal("updated-race@example.com", finalUser.Email);
    }

    [Fact]
    public async Task Reveal_endpoint_enforces_permission_data_scope_and_writes_audit_log()
    {
        using var f = new AdminAppFactory();
        var inScopeId = await AddTargetUserAsync(f, "reveal-in-org", "13611112222", "inorg@example.com", orgId: 3);
        var outOfScopeId = await AddTargetUserAsync(f, "reveal-out-org", "13633334444", "outorg@example.com", orgId: 7);

        // 1. 缺揭敏权限 → 403 + 41001
        var (noPermAcc, noPermPwd) = await SeedOperatorAsync(f, [11, 50]);
        var noPermClient = f.CreateClient();
        WithToken(noPermClient, await noPermClient.LoginToken(noPermAcc, noPermPwd));

        var forbidden = await noPermClient.GetAsync($"/api/v1/sys/user/{inScopeId}/sensitive");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(41001, (await forbidden.ReadEnvelope()).GetProperty("code").GetInt32());

        // 2. 拥有揭敏权(167)但机构范围受限于本机构(3) → 本机构返回明文并落操作日志，跨机构(7)被拒绝
        var (scopedAcc, scopedPwd) = await SeedOperatorAsync(f, [167], orgId: 3, scopeType: DataScopeType.Org);
        var scopedClient = f.CreateClient();
        WithToken(scopedClient, await scopedClient.LoginToken(scopedAcc, scopedPwd));

        var outResp = await scopedClient.GetAsync($"/api/v1/sys/user/{outOfScopeId}/sensitive");
        var outEnv = await outResp.ReadEnvelope();
        Assert.Equal((int)ErrorCode.OrgOutOfScope, outEnv.GetProperty("code").GetInt32());

        var inResp = await scopedClient.GetAsync($"/api/v1/sys/user/{inScopeId}/sensitive");
        Assert.Equal(HttpStatusCode.OK, inResp.StatusCode);
        var data = (await inResp.ReadEnvelope()).GetProperty("data");
        Assert.Equal("13611112222", data.GetProperty("phone").GetString());
        Assert.Equal("inorg@example.com", data.GetProperty("email").GetString());

        // 3. 验证 SysOpLog 记入操作日志，且 ParamJson 不含手机号/邮箱明文
        using var scope = f.Services.CreateScope();
        var opLogs = await scope.ServiceProvider.GetRequiredService<IRepository<SysOpLog>>()
            .AsQueryable()
            .Where(l => l.Title == "查看用户敏感信息" && l.HttpMethod == "GET" && l.Path.Contains("/sensitive"))
            .ToListAsync();
        var log = Assert.Single(opLogs, l => l.ResultCode == 0 && l.Path == $"/api/v1/sys/user/{inScopeId}/sensitive");
        Assert.DoesNotContain("13611112222", log.ParamJson ?? "");
        Assert.DoesNotContain("inorg@example.com", log.ParamJson ?? "");
    }
}
