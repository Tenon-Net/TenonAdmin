extern alias mcphost;

using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TenonAdmin.Core;
using TenonAdmin.Mcp;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Tests;

public partial class McpHttpTests
{
    private const long LargeId = 9_007_199_254_740_993L;
    private const string LargeIdText = "9007199254740993";
    private const string Protocol = "2025-11-25";
    private const string CurrentUserTool = "get_current_user";
    private const string InspectUserTool = "inspect_user_permissions";
    private const string UnknownTool = "unregistered-tool";
    private const string PersonalPath = "/api/v1/personal/mcp";
    private const string AdminPath = "/api/v1/sys/mcp";
    private const string TestPassword = "Test@123456";

    [Fact]
    public async Task Uninstalled_satellite_exposes_neither_management_nor_mcp()
    {
        using var host = new AdminAppFactory();
        using var admin = await AuthProbe.SuperAdmin(host);
        using var personal = await admin.GetAsync(PersonalPath);
        using var rpc = await SendMcpAsync(admin, null, new { jsonrpc = "2.0", id = 17, method = "tools/list" });
        Assert.Equal(HttpStatusCode.NotFound, personal.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, rpc.StatusCode);
    }

    [Fact]
    public async Task Http_lifecycle_scopes_tools_and_preserves_large_user_ids()
    {
        using var host = new McpFactory();
        using var mcp = host.NewClient();
        using var admin = await LoginAsync(host, "superAdmin");
        await SeedUserAsync(host.Services, LargeId, "large-id");

        Assert.True((await ReadOkAsync(await admin.GetAsync("/api/v1/personal/profile"))).GetProperty("mcpEnabled").GetBoolean());
        var overview = await ReadOkAsync(await admin.GetAsync(PersonalPath));
        Assert.Equal("https://localhost/mcp", overview.GetProperty("resourceUrl").GetString());
        Assert.False(overview.GetProperty("oAuthEnabled").GetBoolean());
        Assert.Contains(overview.GetProperty("tools").EnumerateArray(), tool => tool.GetProperty("name").GetString() == InspectUserTool);

        await AssertMcpUnauthorizedAsync(mcp, null);
        await AssertMcpUnauthorizedAsync(mcp, "invalid-credential");
        await AssertMcpUnauthorizedAsync(mcp, admin.DefaultRequestHeaders.Authorization!.Parameter);

        var grant = await IssueAsync(admin, "permission-diagnostics", InspectUserTool);
        Assert.True(grant.SessionBound);
        using (var forbiddenOrigin = await SendMcpAsync(mcp, grant.Token,
            new { jsonrpc = "2.0", id = 18, method = "tools/list" }, "https://untrusted.test"))
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenOrigin.StatusCode);
        using var invalidManagement = host.NewClient();
        invalidManagement.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", grant.Token);
        using var managementResponse = await invalidManagement.GetAsync(PersonalPath);
        Assert.Equal(HttpStatusCode.Unauthorized, managementResponse.StatusCode);

        var initialize = await RpcAsync(mcp, grant.Token, "initialize", new
        {
            protocolVersion = Protocol,
            capabilities = new { },
            clientInfo = new { name = "tenon-http-tests", version = "1.0" },
        });
        Assert.Equal("2.0", initialize.GetProperty("jsonrpc").GetString());
        Assert.Equal(Protocol, initialize.GetProperty("result").GetProperty("protocolVersion").GetString());
        using (var initialized = await SendMcpAsync(mcp, grant.Token, new { jsonrpc = "2.0", method = "notifications/initialized" }))
            Assert.Equal(HttpStatusCode.Accepted, initialized.StatusCode);

        Assert.Equal(InspectUserTool, Assert.Single(await ToolsAsync(mcp, grant.Token)));
        var denied = await CallAsync(mcp, grant.Token, CurrentUserTool, new { });
        Assert.Equal(-32602, denied.GetProperty("error").GetProperty("code").GetInt32());
        var unknown = await CallAsync(mcp, grant.Token, UnknownTool, new { });
        Assert.Equal(-32602, unknown.GetProperty("error").GetProperty("code").GetInt32());
        var result = await CallAsync(mcp, grant.Token, InspectUserTool, new { userId = LargeIdText });
        Assert.Equal(LargeIdText, ToolOutput(result).GetProperty("user").GetProperty("id").GetString());

        var response = await admin.GetAsync(PersonalPath);
        var view = await ReadOkAsync(response);
        Assert.True(view.GetProperty("grants").EnumerateArray().Single(item => ReadId(item) == grant.Id).GetProperty("active").GetBoolean());
        Assert.False(view.GetRawText().Contains(grant.Token, StringComparison.Ordinal), "授权清单不能回显令牌。");
        Assert.True((await ReadOkAsync(await admin.DeleteAsync($"{PersonalPath}/{grant.Id}"))).GetBoolean());
        await AssertMcpUnauthorizedAsync(mcp, grant.Token);

        using var scope = host.Services.CreateScope();
        var grantId = long.Parse(grant.Id, CultureInfo.InvariantCulture);
        var services = scope.ServiceProvider;
        var persisted = await services.GetRequiredService<IRepository<McpGrant>>().GetByIdAsync(grantId);
        var expectedDigest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(grant.Token)));
        Assert.True(persisted is not null && persisted.TokenHash == expectedDigest, "个人令牌应只保存校验摘要。");
        Assert.False(JsonSerializer.Serialize(persisted).Contains(grant.Token, StringComparison.Ordinal), "授权记录不能保存令牌原文。");
        var audit = await services.GetRequiredService<IRepository<McpAudit>>().AsQueryable()
            .Where(row => row.GrantId == grantId).ToListAsync();
        Assert.Contains(audit, row => row.UserId.HasValue && row.Tool == InspectUserTool
            && row.ResultCode == 0 && !string.IsNullOrEmpty(row.TraceId));
        Assert.Equal(2, audit.Count(row => row.Action == "tools/call" && row.UserId.HasValue
            && row.Tool is null && row.ResultCode == (int)ErrorCode.NoPermission));
        Assert.False(JsonSerializer.Serialize(audit).Contains(grant.Token, StringComparison.Ordinal), "审计不能记录令牌原文。");
    }

    [Fact]
    public async Task Logout_revokes_only_grants_bound_to_that_web_session()
    {
        using var host = new McpFactory();
        using var mcp = host.NewClient();
        using var admin = await LoginAsync(host, "superAdmin");
        using var secondAdmin = await LoginAsync(host, "superAdmin");
        await SeedUserAsync(host.Services, LargeId, "developer");
        using var developer = await LoginAsync(host, "developer");

        var bound = await IssueAsync(admin, "admin-client", CurrentUserTool);
        var independent = await IssueAsync(developer, "developer-client", CurrentUserTool);
        Assert.True(bound.SessionBound);
        Assert.False(independent.SessionBound);

        _ = await ReadOkAsync(await secondAdmin.PostJson("/api/v1/auth/logout", new { }));
        Assert.Equal(CurrentUserTool, Assert.Single(await ToolsAsync(mcp, bound.Token)));

        _ = await ReadOkAsync(await admin.PostJson("/api/v1/auth/logout", new { }));
        await AssertMcpUnauthorizedAsync(mcp, bound.Token);

        _ = await ReadOkAsync(await developer.PostJson("/api/v1/auth/logout", new { }));
        var result = await CallAsync(mcp, independent.Token, CurrentUserTool, new { });
        Assert.Equal(LargeIdText, ToolOutput(result).GetProperty("user").GetProperty("id").GetString());

        using var newAdmin = await LoginAsync(host, "superAdmin");
        await AssertMcpUnauthorizedAsync(mcp, bound.Token);
        var fresh = await IssueAsync(newAdmin, "fresh-session", CurrentUserTool);
        Assert.Equal(CurrentUserTool, Assert.Single(await ToolsAsync(mcp, fresh.Token)));
    }

    [Fact]
    public async Task Admin_revocation_targets_one_client_or_every_client_of_a_user()
    {
        using var host = new McpFactory();
        using var mcp = host.NewClient();
        using var admin = await LoginAsync(host, "superAdmin");
        await SeedUserAsync(host.Services, LargeId, "developer");
        using var developer = await LoginAsync(host, "developer");

        var first = await IssueAsync(developer, "qoder", CurrentUserTool);
        var second = await IssueAsync(developer, "other-client", CurrentUserTool);
        var path = $"{AdminPath}/{LargeIdText}";
        using (var denied = await developer.GetAsync(path))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using (var denied = await developer.DeleteAsync(path))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        var grants = await ReadOkAsync(await admin.GetAsync(path));
        Assert.Equal(new[] { "other-client", "qoder" }, grants.EnumerateArray()
            .Select(item => item.GetProperty("clientName").GetString()).Order(StringComparer.Ordinal).ToArray());
        Assert.False(grants.GetRawText().Contains(first.Token, StringComparison.Ordinal), "管理员清单不能回显令牌。");
        Assert.False(grants.GetRawText().Contains(second.Token, StringComparison.Ordinal), "管理员清单不能回显令牌。");

        Assert.True((await ReadOkAsync(await admin.DeleteAsync($"{path}/{first.Id}"))).GetBoolean());
        await AssertMcpUnauthorizedAsync(mcp, first.Token);
        Assert.Equal(CurrentUserTool, Assert.Single(await ToolsAsync(mcp, second.Token)));

        Assert.True((await ReadOkAsync(await admin.DeleteAsync(path))).GetBoolean());
        await AssertMcpUnauthorizedAsync(mcp, second.Token);
        _ = await ReadOkAsync(await developer.GetAsync("/api/v1/personal/profile"));
    }

    [Fact]
    public async Task Bound_and_independent_personal_grants_expire_at_their_original_deadlines()
    {
        var clock = new MutableTime(DateTimeOffset.UtcNow);
        using var host = new McpFactory { Clock = clock };
        using var mcp = host.NewClient();
        using var admin = await LoginAsync(host, "superAdmin");
        await SeedUserAsync(host.Services, LargeId, "developer");
        using var developer = await LoginAsync(host, "developer");
        var bound = await IssueAsync(admin, "admin", CurrentUserTool);
        var independent = await IssueAsync(developer, "developer", CurrentUserTool);

        clock.Advance(TimeSpan.FromHours(8) - TimeSpan.FromSeconds(1));
        Assert.Equal(CurrentUserTool, Assert.Single(await ToolsAsync(mcp, bound.Token)));
        clock.Advance(TimeSpan.FromSeconds(1));
        await AssertMcpUnauthorizedAsync(mcp, bound.Token);
        clock.Advance(TimeSpan.FromDays(7) - TimeSpan.FromHours(8) - TimeSpan.FromSeconds(1));
        Assert.Equal(CurrentUserTool, Assert.Single(await ToolsAsync(mcp, independent.Token)));
        clock.Advance(TimeSpan.FromSeconds(1));
        await AssertMcpUnauthorizedAsync(mcp, independent.Token);
    }

    [Fact]
    public async Task Requiring_sessions_permanently_retires_even_unused_independent_grants()
    {
        using var host = new McpFactory();
        using var admin = await LoginAsync(host, "superAdmin");
        using var mcp = host.NewClient();
        await SeedUserAsync(host.Services, LargeId, "developer");
        using var developer = await LoginAsync(host, "developer");
        var independent = await IssueAsync(developer, "before", CurrentUserTool);
        var dormant = await IssueAsync(developer, "unused", CurrentUserTool);
        var bound = await IssueAsync(admin, "bound", CurrentUserTool);
        Assert.Equal(CurrentUserTool, Assert.Single(await ToolsAsync(mcp, independent.Token)));
        using var scope = host.Services.CreateScope();
        var records = scope.ServiceProvider.GetRequiredService<IRepository<McpGrant>>();
        var now = DateTime.UtcNow;
        // 补入足以跨批次的 OAuth 授权，确保没有客户端重连也会持久撤销。
        await records.InsertRangeAsync(Enumerable.Range(0, 100).Select(i => new McpGrant
        {
            UserId = LargeId, ClientName = $"other-{i}", OAuthClientId = $"oauth-{i}",
            IssuedAt = now, ExpiresAt = now.AddDays(1), ToolsJson = "[\"get_current_user\"]",
        }).ToList());

        using (var strict = new McpFactory { DbPath = host.DbPath, InitializeDatabase = false, RequireSession = true })
        using (var client = strict.NewClient())
        {
            await AssertMcpUnauthorizedAsync(client, independent.Token);
            Assert.Equal(CurrentUserTool, Assert.Single(await ToolsAsync(client, bound.Token)));
        }

        // 原副本仍使用宽松策略，两个旧令牌都不能恢复，绑定授权和新批准的独立授权不受影响。
        await AssertMcpUnauthorizedAsync(mcp, independent.Token);
        await AssertMcpUnauthorizedAsync(mcp, dormant.Token);
        Assert.Equal(CurrentUserTool, Assert.Single(await ToolsAsync(mcp, bound.Token)));
        var overview = await ReadOkAsync(await developer.GetAsync(PersonalPath));
        Assert.Equal(102, overview.GetProperty("grants").GetArrayLength());
        Assert.All(overview.GetProperty("grants").EnumerateArray(), grant =>
        {
            Assert.False(grant.GetProperty("active").GetBoolean());
            Assert.False(grant.GetProperty("revocable").GetBoolean());
        });
        var audit = scope.ServiceProvider.GetRequiredService<IRepository<McpAudit>>();
        Assert.Equal(102, await audit.AsQueryable().Where(row => row.UserId == LargeId && row.Action == "revoke").CountAsync());
        var fresh = await IssueAsync(developer, "after", CurrentUserTool);
        Assert.False(fresh.SessionBound);
        Assert.Equal(CurrentUserTool, Assert.Single(await ToolsAsync(mcp, fresh.Token)));
    }

    [Fact]
    public async Task Administrator_password_reset_revokes_independent_grants()
    {
        using var host = new McpFactory();
        using var admin = await LoginAsync(host, "superAdmin");
        await SeedUserAsync(host.Services, LargeId, "developer");
        using var developer = await LoginAsync(host, "developer");
        using var mcp = host.NewClient();
        var grant = await IssueAsync(developer, "developer", CurrentUserTool);
        Assert.False(grant.SessionBound);
        _ = await ReadOkAsync(await admin.PutJson($"/api/v1/sys/user/{LargeIdText}/password", new { }));
        await AssertMcpUnauthorizedAsync(mcp, grant.Token);
    }

    [Fact]
    public async Task Separate_clients_get_only_their_own_log_summaries_from_the_host()
    {
        using var host = new McpFactory();
        using var admin = await LoginAsync(host, "superAdmin");
        using var mcp = host.NewClient();
        var first = await IssueAsync(admin, "errors", "query_exception_logs");
        var second = await IssueAsync(admin, "operations", "query_operation_logs");
        const string template = "/api/v1/sys/user/{id}";
        const string path = "/api/v1/sys/user/12345";
        using (var scope = host.Services.CreateScope())
        {
            var logs = scope.ServiceProvider.GetRequiredService<ILogService>();
            await logs.RecordExceptionAsync(new ExceptionLogEntry
            {
                HttpMethod = "GET", Path = path, ExceptionType = "System.InvalidOperationException",
                Message = "private-message", StackTrace = "private-stack", TraceId = "trace-123",
            });
            await logs.RecordOperationAsync(new OperationLogEntry
            {
                HttpMethod = "GET", Path = path, Title = "private-title", ParamJson = "private-args",
                ExceptionMessage = "private-message", ResultCode = 123, ElapsedMs = 45,
            });
            // 同一静态前缀下有更新的其他路由，跨过整页候选记录仍应找到上面的详情日志。
            for (var i = 0; i < 51; i++)
            {
                await logs.RecordExceptionAsync(new ExceptionLogEntry
                {
                    HttpMethod = "GET", Path = "/api/v1/sys/user/page", ExceptionType = "System.Exception",
                });
                await logs.RecordOperationAsync(new OperationLogEntry
                {
                    HttpMethod = "GET", Path = "/api/v1/sys/user/page", Title = "page", ResultCode = 456,
                });
            }
        }

        Assert.Equal("query_exception_logs", Assert.Single(await ToolsAsync(mcp, first.Token)));
        Assert.Equal("query_operation_logs", Assert.Single(await ToolsAsync(mcp, second.Token)));
        var errors = await CallAsync(mcp, first.Token, "query_exception_logs", new { path = template, limit = 1 });
        var error = Assert.Single(ToolOutput(errors).GetProperty("items").EnumerateArray());
        Assert.Equal(template, error.GetProperty("path").GetString());
        Assert.Equal("trace-123", error.GetProperty("traceId").GetString());
        Assert.DoesNotContain("private-", errors.GetRawText());
        Assert.DoesNotContain(path, errors.GetRawText());

        await ReadOkAsync(await admin.DeleteAsync($"{PersonalPath}/{first.Id}"));
        await AssertMcpUnauthorizedAsync(mcp, first.Token);
        var operations = await CallAsync(mcp, second.Token, "query_operation_logs", new { path = template, success = false, limit = 1 });
        var operation = Assert.Single(ToolOutput(operations).GetProperty("items").EnumerateArray());
        Assert.Equal(template, operation.GetProperty("path").GetString());
        Assert.Equal(123, operation.GetProperty("resultCode").GetInt32());
        Assert.DoesNotContain("private-", operations.GetRawText());
        Assert.DoesNotContain(path, operations.GetRawText());
    }

    [Fact]
    public async Task Disabling_log_module_also_excludes_log_tools_on_another_replica()
    {
        using var host = new McpFactory();
        using var admin = await LoginAsync(host, "superAdmin");
        var grant = await IssueAsync(admin, "admin", CurrentUserTool, "query_operation_logs", "query_exception_logs");
        using var replica = new McpFactory { DbPath = host.DbPath, InitializeDatabase = false, DisableLogs = true };
        using var mcp = replica.NewClient();
        Assert.Equal(CurrentUserTool, Assert.Single(await ToolsAsync(mcp, grant.Token)));
        var denied = await CallAsync(mcp, grant.Token, "query_exception_logs", new { });
        Assert.Equal(-32602, denied.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Tool_calls_do_not_extend_the_bound_web_sessions_idle_timeout()
    {
        var clock = new MutableTime(DateTimeOffset.UtcNow);
        using var host = new McpFactory { Clock = clock, IdleMinutes = 5 };
        using var mcp = host.NewClient();
        using var admin = await LoginAsync(host, "superAdmin");
        var grant = await IssueAsync(admin, "idle-timeout", CurrentUserTool);

        clock.Advance(TimeSpan.FromMinutes(3));
        var result = await CallAsync(mcp, grant.Token, CurrentUserTool, new { });
        Assert.True(ToolOutput(result).GetProperty("isSuperAdmin").GetBoolean());

        clock.Advance(TimeSpan.FromMinutes(3));
        await AssertMcpUnauthorizedAsync(mcp, grant.Token);
    }

    [Fact]
    public async Task Permission_changes_and_account_disabling_apply_to_existing_credentials()
    {
        using var host = new McpFactory();
        using var admin = await LoginAsync(host, "superAdmin");
        await SeedUserAsync(host.Services, LargeId, "developer");
        await SeedUserAsync(host.Services, LargeId + 1, "outside-scope");
        using var developer = await LoginAsync(host, "developer");

        using (var rejected = await developer.PostJson(PersonalPath, new { clientName = "no-permission", tools = new[] { InspectUserTool } }))
            Assert.NotEqual(0, (await rejected.ReadEnvelope()).GetProperty("code").GetInt32());

        var roleId = await AddInspectorRoleAsync(host.Services, LargeId);
        using var replica = new McpFactory { DbPath = host.DbPath, InitializeDatabase = false };
        using var mcp = replica.NewClient();
        using var replicaScope = replica.Services.CreateScope();
        var cachedPermissions = replicaScope.ServiceProvider.GetRequiredService<IPermissionProvider>();
        const string inspectPermission = "GET:/api/v1/sys/rbac/insight/user/{id}";
        Assert.Contains(inspectPermission, await cachedPermissions.GetPermissionCodesAsync(LargeId));
        var grant = await IssueAsync(developer, "inspection", CurrentUserTool, InspectUserTool);
        Assert.False(grant.SessionBound);
        Assert.Contains(InspectUserTool, await ToolsAsync(mcp, grant.Token));
        var allowed = await CallAsync(mcp, grant.Token, InspectUserTool, new { userId = LargeIdText });
        Assert.Equal(LargeIdText, ToolOutput(allowed).GetProperty("user").GetProperty("id").GetString());

        var outOfScope = await CallAsync(mcp, grant.Token, InspectUserTool, new { userId = (LargeId + 1).ToString(CultureInfo.InvariantCulture) });
        Assert.True(outOfScope.GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Equal((int)ErrorCode.OrgOutOfScope, ToolOutput(outOfScope).GetProperty("code").GetInt32());

        _ = await ReadOkAsync(await admin.PutJson("/api/v1/sys/role/menu",
            new { roleId = roleId.ToString(CultureInfo.InvariantCulture), menuIds = Array.Empty<long>() }));
        // 副本的进程内权限缓存仍有旧值，MCP 鉴权需要按共享数据库的最新提交判断。
        Assert.Contains(inspectPermission, await cachedPermissions.GetPermissionCodesAsync(LargeId));
        Assert.Equal(CurrentUserTool, Assert.Single(await ToolsAsync(mcp, grant.Token)));
        var removed = await CallAsync(mcp, grant.Token, InspectUserTool, new { userId = LargeIdText });
        Assert.Equal(-32602, removed.GetProperty("error").GetProperty("code").GetInt32());

        var dormant = await IssueAsync(developer, "idle-while-disabled", CurrentUserTool);
        var userPath = $"/api/v1/sys/user/{LargeIdText}/enabled";
        _ = await ReadOkAsync(await admin.PutJson(userPath, new { enabled = false }));
        await AssertMcpUnauthorizedAsync(mcp, grant.Token);
        _ = await ReadOkAsync(await admin.PutJson(userPath, new { enabled = true }));
        await AssertMcpUnauthorizedAsync(mcp, grant.Token);
        await AssertMcpUnauthorizedAsync(mcp, dormant.Token);
    }

    private static async Task<HttpClient> LoginAsync(McpFactory host, string account)
    {
        var client = host.NewClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await client.LoginToken(account, TestPassword));
        return client;
    }

    private static async Task SeedUserAsync(IServiceProvider services, long id, string account)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        await sp.GetRequiredService<IRepository<SysUser>>().InsertAsync(new SysUser
        {
            Id = id,
            Account = account,
            Name = account,
            Password = sp.GetRequiredService<IPasswordHasher>().Hash(TestPassword),
            Enabled = true,
        });
    }

    private static async Task<long> AddInspectorRoleAsync(IServiceProvider services, long userId)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        var role = new SysRole { Code = "mcp-http-inspector", Name = "权限诊断" };
        await sp.GetRequiredService<IRepository<SysRole>>().InsertAsync(role);
        var menu = await sp.GetRequiredService<IRepository<SysMenu>>().GetFirstAsync(item =>
            item.Permission == "GET:/api/v1/sys/rbac/insight/user/{id}");
        var rbac = sp.GetRequiredService<IRbacService>();
        await rbac.SetRoleMenusAsync(role.Id, [menu!.Id]);
        await rbac.SetUserRolesAsync(userId, [role.Id]);
        return role.Id;
    }

    private sealed record Issued(string Id, string Token, bool SessionBound);

    private static async Task<Issued> IssueAsync(HttpClient browser, string clientName, params string[] tools)
    {
        var data = await ReadOkAsync(await browser.PostJson(PersonalPath, new { clientName, tools }));
        var grant = data.GetProperty("grant");
        return new Issued(ReadId(grant), data.GetProperty("token").GetString()!, grant.GetProperty("sessionBound").GetBoolean());
    }

    private static string ReadId(JsonElement row)
    {
        var id = row.GetProperty("id");
        return id.ValueKind == JsonValueKind.String ? id.GetString()! : id.GetRawText();
    }

    private static async Task<JsonElement> ReadOkAsync(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.ReadEnvelope();
            Assert.Equal(0, body.GetProperty("code").GetInt32());
            return body.GetProperty("data");
        }
    }

    private static async Task<HttpResponseMessage> SendMcpAsync(HttpClient client, string? token, object body, string? origin = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = JsonContent.Create(body) };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        request.Headers.Add("MCP-Protocol-Version", Protocol);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (origin is not null) request.Headers.Add("Origin", origin);
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> RpcAsync(HttpClient mcp, string token, string method, object parameters)
    {
        using var response = await SendMcpAsync(mcp, token, new { jsonrpc = "2.0", id = 17, method, @params = parameters });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var envelope = await response.ReadEnvelope();
        Assert.Equal(17, envelope.GetProperty("id").GetInt32());
        return envelope;
    }

    private static Task<JsonElement> CallAsync(HttpClient mcp, string token, string name, object arguments) =>
        RpcAsync(mcp, token, "tools/call", new { name, arguments });

    private static async Task<string[]> ToolsAsync(HttpClient mcp, string token) =>
        (await RpcAsync(mcp, token, "tools/list", new { })).GetProperty("result").GetProperty("tools")
            .EnumerateArray().Select(tool => tool.GetProperty("name").GetString()!).ToArray();

    private static JsonElement ToolOutput(JsonElement rpc)
    {
        var text = rpc.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString();
        using var document = JsonDocument.Parse(text!);
        return document.RootElement.Clone();
    }

    private static async Task AssertMcpUnauthorizedAsync(HttpClient client, string? token)
    {
        using var response = await SendMcpAsync(client, token, new { jsonrpc = "2.0", id = 18, method = "tools/list" });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private class McpFactory : WebApplicationFactory<mcphost::McpProgram>
    {
        public string DbPath { get; init; } = Path.Combine(Path.GetTempPath(), $"tenon-mcp-http-{Guid.NewGuid():N}.db");
        public bool InitializeDatabase { get; init; } = true;
        public bool DisableLogs { get; init; }
        public bool RequireSession { get; init; }
        public MutableTime? Clock { get; init; }
        public int IdleMinutes { get; init; }

        public HttpClient NewClient() => CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false,
        });

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("TenonAdmin:Database:DbType", "Sqlite");
            if (DisableLogs) builder.UseSetting("TenonAdmin:Api:DisabledModules:0", "Log");
            if (RequireSession) builder.UseSetting("TenonAdmin:Mcp:RequireSession", "true");
            builder.UseSetting("TenonAdmin:Database:ConnectionString", $"Data Source={DbPath};Pooling=False");
            builder.UseSetting("TenonAdmin:Id:WorkerIdLockDir", AdminAppFactory.WorkerIdLockDirFor(DbPath));
            if (!InitializeDatabase)
            {
                builder.UseSetting("TenonAdmin:Database:EnableCodeFirst", "false");
                builder.UseSetting("TenonAdmin:Database:EnableSeed", "false");
            }
            builder.UseSetting("TenonAdmin:Seed:AdminPassword", TestPassword);
            builder.UseSetting("TenonAdmin:Jwt:SecretKey", "test-tenon-mcp-signing-key-at-least-32-bytes");
            builder.UseSetting("TenonAdmin:Security:DataProtection:Key", Convert.ToBase64String(new byte[32]));
            builder.UseSetting("TenonAdmin:Security:RateLimit:Enabled", "false");
            builder.UseSetting("TenonAdmin:Security:Session:IdleMinutesNormal", IdleMinutes.ToString(CultureInfo.InvariantCulture));
            builder.UseSetting("TenonAdmin:Jobs:SchedulerEnabled", "false");
            if (Clock is not null)
                builder.ConfigureTestServices(services => services.Replace(ServiceDescriptor.Singleton<TimeProvider>(Clock)));
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (!disposing || !InitializeDatabase) return;
            foreach (var file in new[] { DbPath, DbPath + "-wal", DbPath + "-shm" })
                File.Delete(file);
            AdminAppFactory.TryDeleteWorkerIdLockDir(DbPath);
        }
    }
}
