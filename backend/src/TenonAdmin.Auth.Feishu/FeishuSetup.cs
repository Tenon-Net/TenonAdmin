using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using TenonAdmin.Core;

namespace TenonAdmin.Auth.Feishu;

/// <summary>
/// 飞书登录装配（可选卫星包入口）。在 <c>AddTenonAdmin()</c> <b>之前</b>调用即把飞书 provider
/// 并入 <see cref="IExternalAuthProvider"/> 集合。
/// </summary>
public static class FeishuSetup
{
    /// <summary>
    /// 按配置启用飞书登录：读取 <c>TenonAdmin:ExternalAuth:Feishu</c> 节；未配置 AppId 则为空操作（不点亮入口）。
    /// </summary>
    public static IServiceCollection AddTenonAdminFeishuAuth(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = configuration.GetSection("TenonAdmin:ExternalAuth:Feishu").Get<FeishuAuthOptions>();
        if (options is null || string.IsNullOrWhiteSpace(options.AppId))
            return services;
        return services.AddTenonAdminFeishuAuth(options);
    }

    /// <summary>显式使用给定配置启用飞书登录。</summary>
    public static IServiceCollection AddTenonAdminFeishuAuth(this IServiceCollection services, FeishuAuthOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        services.AddSingleton(options);
        services.AddHttpClient(FeishuExternalAuthProvider.HttpClientName)
            .ConfigureHttpClient(c => c.Timeout = TimeSpan.FromSeconds(15));

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IExternalAuthProvider, FeishuExternalAuthProvider>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            var http = factory.CreateClient(FeishuExternalAuthProvider.HttpClientName);
            return new FeishuExternalAuthProvider(
                sp.GetRequiredService<FeishuAuthOptions>(),
                http,
                sp.GetRequiredService<ILogger<FeishuExternalAuthProvider>>());
        }));
        return services;
    }
}
