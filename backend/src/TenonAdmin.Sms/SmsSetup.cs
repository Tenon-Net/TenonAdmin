using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using TenonAdmin.Core;

namespace TenonAdmin.Sms;

/// <summary>
/// 真实短信通道装配（可选卫星包入口）。必须在 <c>AddTenonAdmin()</c> <b>之前</b>调用以赢取
/// <c>TryAdd</c> 语义（压过内核默认 <c>LoggingSmsSender</c>；消费方前置注册的自定义 <see cref="ISmsSender"/> 仍优先）。
/// </summary>
public static class SmsSetup
{
    public const string HttpClientName = "TenonAdmin.Sms";

    /// <summary>
    /// 按配置启用真实短信通道：读取 <c>TenonAdmin:Sms</c> 节；未配置或 <c>Provider=None</c> 时为空操作（回退内核日志通道）。
    /// </summary>
    public static IServiceCollection AddTenonAdminSms(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = configuration.GetSection("TenonAdmin:Sms").Get<SmsOptions>();
        if (options is null || options.Provider == SmsProvider.None)
            return services;

        return services.AddTenonAdminSms(options);
    }

    /// <summary>通过回调配置并启用短信通道。</summary>
    public static IServiceCollection AddTenonAdminSms(this IServiceCollection services, Action<SmsOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new SmsOptions();
        configure(options);
        return services.AddTenonAdminSms(options);
    }

    /// <summary>显式使用给定 <see cref="SmsOptions"/> 启用短信通道；<see cref="SmsProvider.None"/> 时为空操作。</summary>
    public static IServiceCollection AddTenonAdminSms(this IServiceCollection services, SmsOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);

        if (options.Provider == SmsProvider.None)
            return services;

        options.Validate();

        return options.Provider switch
        {
            SmsProvider.Aliyun => services.AddTenonAdminAliyunSms(options.Aliyun, options.TimeoutSeconds),
            SmsProvider.Tencent => services.AddTenonAdminTencentSms(options.Tencent, options.TimeoutSeconds),
            _ => throw new InvalidOperationException($"不支持的短信服务商：{options.Provider}"),
        };
    }

    /// <summary>显式注册阿里云短信发送器（<see cref="ISmsSender"/>）。</summary>
    public static IServiceCollection AddTenonAdminAliyunSms(
        this IServiceCollection services,
        AliyunSmsOptions options,
        int timeoutSeconds = 10)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        ValidateTimeout(timeoutSeconds);
        options.Validate();

        services.TryAddSingleton(options);
        ConfigureSmsHttpClient(services, timeoutSeconds);

        services.TryAddSingleton<ISmsSender>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            var http = factory.CreateClient(HttpClientName);
            return new AliyunSmsSender(
                sp.GetRequiredService<AliyunSmsOptions>(),
                http,
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<ILogger<AliyunSmsSender>>());
        });

        return services;
    }

    /// <summary>显式注册腾讯云短信发送器（<see cref="ISmsSender"/>）。</summary>
    public static IServiceCollection AddTenonAdminTencentSms(
        this IServiceCollection services,
        TencentSmsOptions options,
        int timeoutSeconds = 10)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        ValidateTimeout(timeoutSeconds);
        options.Validate();

        services.TryAddSingleton(options);
        ConfigureSmsHttpClient(services, timeoutSeconds);

        services.TryAddSingleton<ISmsSender>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            var http = factory.CreateClient(HttpClientName);
            return new TencentSmsSender(
                sp.GetRequiredService<TencentSmsOptions>(),
                http,
                sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<ILogger<TencentSmsSender>>());
        });

        return services;
    }

    private static void ConfigureSmsHttpClient(IServiceCollection services, int timeoutSeconds)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpClient(HttpClientName)
            .ConfigureHttpClient(c => c.Timeout = TimeSpan.FromSeconds(timeoutSeconds))
            // 禁止 SocketsHttpHandler 发射带端点细节的 Activity 并关闭默认 HTTP 日志，避免手机号/凭据/模板参数误入日志或追踪
            .UseSocketsHttpHandler((handler, _) => handler.ActivityHeadersPropagator = null)
            .RemoveAllLoggers();
    }

    private static void ValidateTimeout(int timeoutSeconds)
    {
        if (timeoutSeconds is < 1 or > 60)
            throw new InvalidOperationException("TenonAdmin:Sms:TimeoutSeconds 必须在 1 到 60 之间。");
    }
}
