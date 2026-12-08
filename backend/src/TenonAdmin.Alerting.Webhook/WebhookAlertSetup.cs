using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using TenonAdmin.Core;

namespace TenonAdmin.Alerting.Webhook;

/// <summary>
/// 群机器人 Webhook 告警装配（可选卫星包入口）。建议在 <c>AddTenonAdmin()</c> <b>之前</b>调用，
/// 将 <see cref="WebhookAlertSink"/> 注入 <see cref="IAlertSink"/> 集合。
/// </summary>
public static class WebhookAlertSetup
{
    /// <summary>
    /// 按配置启用群机器人告警：读取 <c>TenonAdmin:Alerting:Webhook</c> 节；未启用或无有效启用通道时为空操作。
    /// </summary>
    public static IServiceCollection AddTenonAdminWebhookAlerting(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = configuration.GetSection("TenonAdmin:Alerting:Webhook").Get<WebhookAlertOptions>();
        if (options is null) return services;
        return services.AddTenonAdminWebhookAlerting(options);
    }

    /// <summary>以回调方式配置并启用群机器人告警。</summary>
    public static IServiceCollection AddTenonAdminWebhookAlerting(
        this IServiceCollection services,
        Action<WebhookAlertOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new WebhookAlertOptions();
        configure(options);
        return services.AddTenonAdminWebhookAlerting(options);
    }

    /// <summary>显式使用给定配置启用群机器人告警。</summary>
    public static IServiceCollection AddTenonAdminWebhookAlerting(
        this IServiceCollection services,
        WebhookAlertOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);

        if (!options.Enabled || options.Channels.All(c => c is null || !c.Enabled))
            return services;

        options.Validate();

        services.TryAddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpClient(WebhookAlertSink.HttpClientName)
            .ConfigureHttpClient(c => c.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds))
            // 禁止 SocketsHttpHandler 挂载 DiagnosticsHandler（避免 System.Net.Http Activity 把飞书 /hook/<token> 等凭据路径写入 url.full），同时避免外传 traceparent
            .UseSocketsHttpHandler((handler, _) => handler.ActivityHeadersPropagator = null)
            // 禁止 HttpClient 默认请求日志处理器输出 Webhook 路径/查询串中的凭据（如飞书 /hook/<token>、钉钉 access_token、企微 key）
            .RemoveAllLoggers();

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAlertSink, WebhookAlertSink>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            var http = factory.CreateClient(WebhookAlertSink.HttpClientName);
            return new WebhookAlertSink(
                sp.GetRequiredService<WebhookAlertOptions>(),
                http,
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<ILogger<WebhookAlertSink>>());
        }));

        return services;
    }
}
