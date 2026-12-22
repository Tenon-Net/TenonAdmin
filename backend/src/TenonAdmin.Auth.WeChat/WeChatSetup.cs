using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using TenonAdmin.Core;

namespace TenonAdmin.Auth.WeChat;

/// <summary>
/// 微信开放平台登录装配（可选卫星包入口）。在 <c>AddTenonAdmin()</c> 之前调用，将微信外部登录 provider
/// 并入 <see cref="IExternalAuthProvider"/> 集合。
/// </summary>
public static class WeChatSetup
{
    /// <summary>按配置启用微信登录：读取 <c>TenonAdmin:ExternalAuth:WeChat</c> 节；未配 AppId 时空操作。</summary>
    public static IServiceCollection AddTenonAdminWeChatAuth(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection("TenonAdmin:ExternalAuth:WeChat").Get<WeChatAuthOptions>();
        if (options is null || string.IsNullOrWhiteSpace(options.AppId))
            return services;
        return services.AddTenonAdminWeChatAuth(options);
    }

    /// <summary>使用显式配置启用微信登录。</summary>
    public static IServiceCollection AddTenonAdminWeChatAuth(this IServiceCollection services, WeChatAuthOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.AppId) || string.IsNullOrWhiteSpace(options.AppSecret))
            throw new InvalidOperationException("启用微信登录需配置 AppId + AppSecret(TenonAdmin:ExternalAuth:WeChat)。");

        services.AddSingleton(options);
        services.AddHttpClient(WeChatExternalAuthProvider.HttpClientName)
            .ConfigureHttpClient(c => c.Timeout = TimeSpan.FromSeconds(15));

        // 必须带 TImplementation=WeChatExternalAuthProvider(同 WeCom TryAddEnumerable 成法);
        // 仅 Singleton<IExternalAuthProvider>(factory) → ArgumentException,装包后 0 个 provider。
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IExternalAuthProvider, WeChatExternalAuthProvider>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            var http = factory.CreateClient(WeChatExternalAuthProvider.HttpClientName);
            return new WeChatExternalAuthProvider(
                sp.GetRequiredService<WeChatAuthOptions>(),
                http,
                sp.GetRequiredService<ILogger<WeChatExternalAuthProvider>>());
        }));
        return services;
    }
}
