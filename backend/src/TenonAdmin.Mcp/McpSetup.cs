using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using TenonAdmin.AspNetCore;
using TenonAdmin.Core;
using TenonAdmin.Services;

namespace TenonAdmin.Mcp;

/// <summary>注册卫星包服务后，在 AddTenonAdmin 的配置回调中显式调用 UseMcp。</summary>
public static class McpSetup
{
    public static TenonAdminOptions UseMcp(this TenonAdminOptions options)
    {
        var assembly = typeof(McpSetup).Assembly;
        if (!options.ApplicationAssemblies.Contains(assembly)) options.ApplicationAssemblies.Add(assembly);
        return options;
    }

    /// <summary>默认不开启内置诊断。消费方可在此方法之前注册替换服务。</summary>
    public static IServiceCollection AddTenonAdminMcp(this IServiceCollection services,
        IConfiguration? configuration = null, Action<McpOptions>? configure = null)
    {
        if (services.Any(d => d.ServiceType == typeof(McpControllers))) return services;
        var options = new McpOptions();
        configuration?.GetSection("TenonAdmin:Mcp").Bind(options);
        configure?.Invoke(options);
        options.Validate();
        services.AddSingleton(options);
        var controllers = new McpControllers();
        services.AddSingleton(controllers);
        services.AddMvcCore(o =>
        {
            o.Filters.Add(new McpProfileFilter());
            if (options.OAuthEnabled) o.Conventions.Add(new McpMetadataRoute(options));
        })
            .ConfigureApplicationPartManager(m => m.FeatureProviders.Add(controllers));
        services.AddHostedService<McpStartupValidator>();
        services.TryAddScoped<IMcpGrantStore, McpGrantStore>();
        services.TryAddScoped<IMcpAuditWriter, McpAuditWriter>();
        services.TryAddScoped<IMcpGrantService, McpGrantService>();
        services.TryAddScoped<IMcpAuthorization, McpAuthorization>();
        services.TryAddScoped<IMcpCredentials, McpCredentials>();
        services.TryAddScoped<IMcpProtocol, McpProtocol>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IUserAccessRevocationHandler, McpAccountRevocation>());
        if (options.EnableDiagnostics == true) DiagnosticTools.Register(services);

        // 不让网页 JWT 处理器尝试解析 MCP 专用凭据。其它端点保留原事件（包括 SignalR）。
        services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, jwt =>
        {
            var previous = jwt.Events.OnMessageReceived;
            jwt.Events.OnMessageReceived = context =>
            {
                var path = context.Request.Path;
                if (path != "/mcp" && path != "/mcp/") return previous(context);
                context.NoResult();
                return Task.CompletedTask;
            };
        });
        if (options.OAuthEnabled)
        {
            services.AddAuthentication().AddJwtBearer(McpCredentials.Scheme, jwt =>
            {
                jwt.Authority = options.Authority;
                jwt.Audience = options.ResourceUrl;
                jwt.MapInboundClaims = false;
                jwt.SaveToken = false;
                jwt.IncludeErrorDetails = false;
                jwt.TokenValidationParameters.ClockSkew = TimeSpan.Zero;
                jwt.TokenValidationParameters.IgnoreTrailingSlashWhenValidatingAudience = false;
            });
        }
        return services;
    }
}

/// <summary>按 RFC 9728 在站点根下发布带资源路径的元数据，保留其他资源的发现路由。</summary>
internal sealed class McpMetadataRoute(McpOptions options) : IApplicationModelConvention
{
    public void Apply(ApplicationModel application)
    {
        var action = application.Controllers.Single(c => c.ControllerType == typeof(McpController))
            .Actions.Single(a => a.ActionName == nameof(McpController.Metadata));
        action.Selectors.Single().AttributeRouteModel!.Template = options.MetadataPath;
    }
}

/// <summary>仅显式装配时挂回控制器，避免只引用包就自动公开协议端点。</summary>
internal sealed class McpControllers : IApplicationFeatureProvider<ControllerFeature>
{
    public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
    {
        foreach (var type in new[] { typeof(PersonalMcpController), typeof(AdminMcpController), typeof(McpController) })
            if (!feature.Controllers.Contains(type.GetTypeInfo())) feature.Controllers.Add(type.GetTypeInfo());
    }
}

internal sealed class McpStartupValidator(TenonAdminOptions admin, McpOptions options, IServiceScopeFactory scopes)
    : IHostedLifecycleService
{
    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!admin.ApplicationAssemblies.Contains(typeof(McpSetup).Assembly))
            throw new InvalidOperationException("启用 MCP 须在 AddTenonAdmin 配置回调内调用 UseMcp()。");
        using var scope = scopes.CreateScope();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tool in scope.ServiceProvider.GetServices<IMcpTool>())
        {
            var permission = tool.Permission;
            var validPermission = tool is CurrentUserTool || (permission is not null
                && permission.StartsWith("GET:/api/", StringComparison.Ordinal)
                && PermissionCode.Build("GET", permission[4..]) == permission);
            var schema = JsonSerializer.SerializeToElement(tool.InputSchema);
            if (!McpProtocol.IsToolName(tool.Name) || !names.Add(tool.Name) || !validPermission
                || string.IsNullOrWhiteSpace(tool.Description) || schema.ValueKind != JsonValueKind.Object
                || !schema.TryGetProperty("type", out var type) || !type.ValueEquals("object"))
                throw new InvalidOperationException($"MCP 工具 {tool.Name} 重名或缺少有效名称、权限、描述或对象输入定义。");
        }
        return Task.CompletedTask;
    }

    /// <summary>等待数据库初始化完成。强制绑定时也要撤销期间没有发起请求的独立授权，避免策略放宽后恢复。</summary>
    public async Task StartedAsync(CancellationToken cancellationToken)
    {
        if (!options.RequireSession) return;
        await using var scope = scopes.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IMcpGrantStore>();
        var service = scope.ServiceProvider.GetRequiredService<IMcpGrantService>();
        const int batchSize = 100;
        long afterId = 0;
        while (true)
        {
            var batch = await store.ListIndependentAsync(afterId, batchSize, cancellationToken);
            foreach (var grant in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // 复用单份撤销的条件更新和事务审计，多副本同时启动也只记录实际撤销的授权。
                await service.RevokeAsync(grant.UserId, grant.Id);
            }
            if (batch.Count < batchSize) return;
            afterId = batch[^1].Id;
        }
    }

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
