using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.Mcp;
using TenonAdmin.Services;

namespace TenonAdmin.Tests;

public class McpReplaceabilityTests
{
    [Fact]
    public void Pre_registered_services_are_kept_and_default_registration_is_idempotent()
    {
        IServiceCollection services = new ServiceCollection();
        var audit = new AuditReplacement();
        services.AddSingleton<IMcpAuditWriter>(audit);
        Type[] replaceable =
        [
            typeof(IMcpGrantStore), typeof(IMcpGrantService), typeof(IMcpAuthorization),
            typeof(IMcpCredentials), typeof(IMcpProtocol),
        ];
        var supplied = replaceable.Select(type => ServiceDescriptor.Scoped(type, _ =>
            throw new InvalidOperationException("本用例仅验证前置服务的注册描述。"))).ToArray();
        foreach (var descriptor in supplied) services.Add(descriptor);

        services.AddTenonAdminMcp();
        services.AddTenonAdminMcp();

        foreach (var descriptor in supplied)
            Assert.Same(descriptor, Assert.Single(services, item => item.ServiceType == descriptor.ServiceType));
        Assert.Single(services, item => item.ServiceType == typeof(IMcpAuditWriter));
        Assert.Single(services, item => item.ServiceType == typeof(IUserAccessRevocationHandler));
        Assert.DoesNotContain(services, item => item.ServiceType == typeof(IMcpTool));

        using var provider = services.BuildServiceProvider();
        Assert.Same(audit, provider.GetRequiredService<IMcpAuditWriter>());
        Assert.Single(new TenonAdminOptions().UseMcp().UseMcp().ApplicationAssemblies,
            assembly => assembly == typeof(McpSetup).Assembly);
    }

    [Fact]
    public async Task Host_refuses_to_start_when_add_is_not_paired_with_use()
    {
        var builder = TestHostBuilder();
        builder.Services.AddSingleton(new TenonAdminOptions());
        builder.Services.AddTenonAdminMcp();
        using var host = builder.Build();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());
        Assert.Contains("UseMcp", ex.Message);
    }

    [Fact]
    public async Task Referenced_satellite_does_not_expose_routes_fields_or_tables_until_enabled()
    {
        // 模拟 Web SDK 将已引用程序集加入 MVC 部件，但宿主尚未启用卫星包。
        using var host = new AdminAppFactory
        {
            Overrides = services => services.AddControllers().AddApplicationPart(typeof(McpSetup).Assembly),
        };
        using var browser = await AuthProbe.SuperAdmin(host);
        using var profile = await browser.GetAsync("/api/v1/personal/profile");
        using var personal = await browser.GetAsync("/api/v1/personal/mcp");
        using var admin = await browser.GetAsync("/api/v1/sys/mcp/1");
        using var protocol = await browser.PostJson("/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/list" });

        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        var currentProfile = (await profile.ReadEnvelope()).GetProperty("data");
        Assert.Equal("superAdmin", currentProfile.GetProperty("account").GetString());
        Assert.False(currentProfile.TryGetProperty("mcpEnabled", out _));
        Assert.Equal(HttpStatusCode.NotFound, personal.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, admin.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, protocol.StatusCode);

        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        Assert.False(db.DbMaintenance.IsAnyTable("mcp_grant", false));
        Assert.False(db.DbMaintenance.IsAnyTable("mcp_audit", false));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("GET:/API/v1/sample/read", false)]
    [InlineData("DELETE:/api/v1/sample/{id}", false)]
    [InlineData("POST:/api/v1/sample", false)]
    [InlineData("GET:/api/v1/sample/read", true)]
    public async Task Host_rejects_tools_with_missing_or_noncanonical_permission_or_a_duplicate_name(string? permission, bool duplicate)
    {
        var builder = TestHostBuilder();
        builder.Services.AddSingleton(new TenonAdminOptions().UseMcp());
        builder.Services.AddScoped<IMcpTool>(_ => new ToolDeclaration(permission));
        if (duplicate) builder.Services.AddScoped<IMcpTool>(_ => new ToolDeclaration(permission));
        builder.Services.AddTenonAdminMcp();
        using var host = builder.Build();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());
        Assert.Contains(ToolDeclaration.RegisteredName, ex.Message);
    }

    private static HostApplicationBuilder TestHostBuilder() => new(new HostApplicationBuilderSettings
    {
        EnvironmentName = Environments.Production,
    });

    private sealed class AuditReplacement : IMcpAuditWriter
    {
        public Task WriteAsync(string action, long? userId, long? grantId, string? tool, ErrorCode code, long elapsedMs) =>
            Task.CompletedTask;
    }

    private sealed class ToolDeclaration(string? permission) : IMcpTool
    {
        public const string RegisteredName = "registered_query";
        public string Name => RegisteredName;
        public string Description => "查询业务摘要";
        public string? Permission => permission;
        public bool RequiresSession => false;
        public bool RequiresUnrestrictedScope => false;
        public object InputSchema => new { type = "object" };

        public Task<object> ExecuteAsync(JsonElement arguments, McpToolContext context, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("启动校验不应执行工具。");
    }
}

public partial class McpHttpTests
{
    [Fact]
    public async Task Custom_tool_can_be_approved_discovered_and_called_with_the_current_permission_and_scope()
    {
        const long userId = 1701;
        const string account = "mcp-consumer";
        using var host = new CustomToolFactory();
        using var mcp = host.NewClient();
        await SeedUserAsync(host.Services, userId, account);
        using var browser = await LoginAsync(host, account);
        var before = await ReadOkAsync(await browser.GetAsync(PersonalPath));
        Assert.DoesNotContain(before.GetProperty("tools").EnumerateArray(),
            tool => tool.GetProperty("name").GetString() == ConsumerTool.ToolName);
        using (var response = await browser.PostJson(PersonalPath,
            new { clientName = "业务工具", tools = new[] { ConsumerTool.ToolName } }))
        {
            var body = await response.ReadEnvelope();
            Assert.Equal((int)ErrorCode.NoPermission, body.GetProperty("code").GetInt32());
        }

        await AddInspectorRoleAsync(host.Services, userId);
        var available = await ReadOkAsync(await browser.GetAsync(PersonalPath));
        Assert.Contains(available.GetProperty("tools").EnumerateArray(),
            tool => tool.GetProperty("name").GetString() == ConsumerTool.ToolName);
        var grant = await IssueAsync(browser, "业务工具", ConsumerTool.ToolName);
        Assert.False(grant.SessionBound);
        Assert.Equal(ConsumerTool.ToolName, Assert.Single(await ToolsAsync(mcp, grant.Token)));

        var output = ToolOutput(await CallAsync(mcp, grant.Token, ConsumerTool.ToolName, new { resource = "inventory" }));
        Assert.Equal(userId, output.GetProperty("userId").GetInt64());
        Assert.Equal(userId, output.GetProperty("scopeUserId").GetInt64());
        Assert.Equal("inventory", output.GetProperty("resource").GetString());
        Assert.Equal(ConsumerTool.PermissionCode, Assert.Single(output.GetProperty("permissions").EnumerateArray()).GetString());
    }

    private sealed class CustomToolFactory : McpFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddScoped<IMcpTool, ConsumerTool>());
        }
    }

    private sealed class ConsumerTool(ICurrentUser currentUser, IDataScopeContext scope) : IMcpTool
    {
        public const string ToolName = "inventory_summary";
        public const string PermissionCode = "GET:/api/v1/sys/rbac/insight/user/{id}";
        public string Name => ToolName;
        public string Description => "查询可见的库存摘要";
        public string Permission => PermissionCode;
        public bool RequiresSession => false;
        public bool RequiresUnrestrictedScope => false;
        public object InputSchema => new
        {
            type = "object",
            properties = new { resource = new { type = "string" } },
            required = new[] { "resource" },
        };

        public Task<object> ExecuteAsync(JsonElement arguments, McpToolContext context, CancellationToken cancellationToken) =>
            Task.FromResult<object>(new
            {
                userId = currentUser.UserId,
                scopeUserId = scope.Current.UserId,
                resource = arguments.GetProperty("resource").GetString(),
                permissions = context.Permissions,
            });
    }
}
