using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using TenonAdmin.Core;

namespace TenonAdmin.Storage.S3;

/// <summary>
/// S3 兼容对象存储装配（可选卫星包入口）。在 <c>AddTenonAdmin()</c> <b>之前</b>调用即前置注册
/// <see cref="IFileStorage"/>（以及 <see cref="IS3FilePresigner"/>）的 S3 实现，压过内核默认的本地磁盘实现
/// <c>LocalFileStorage</c>（内核用 <c>TryAdd</c> 注册，先到者胜，设计 §5.2）。
/// </summary>
public static class S3StorageSetup
{
    /// <summary>S3 客户端使用的命名 <see cref="HttpClient"/> 名称，便于消费方继续挂接 <c>ConfigureHttpClient</c> 或 <c>AddHttpMessageHandler</c>。</summary>
    public const string HttpClientName = "TenonAdmin.Storage.S3";

    /// <summary>
    /// 按配置启用 S3 对象存储：读取 <c>TenonAdmin:Upload:Provider</c>，仅当为 <c>S3</c>（大小写不敏感）时
    /// 绑定 <c>TenonAdmin:Upload:S3</c> 并注册 <see cref="S3FileStorage"/>；否则空操作（保留内核 <c>LocalFileStorage</c> 默认）。
    /// </summary>
    /// <example>
    /// <code>
    /// builder.Services.AddTenonAdminS3Storage(builder.Configuration); // 须在 AddTenonAdmin 之前调用
    /// builder.Services.AddTenonAdmin(builder.Configuration);
    /// </code>
    /// </example>
    public static IServiceCollection AddTenonAdminS3Storage(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var provider = configuration["TenonAdmin:Upload:Provider"];
        if (!string.Equals(provider, "S3", StringComparison.OrdinalIgnoreCase))
            return services;

        var options = configuration.GetSection("TenonAdmin:Upload:S3").Get<S3StorageOptions>() ?? new S3StorageOptions();
        return Register(services, options);
    }

    /// <summary>显式使用配置委托启用 S3 对象存储（调用即启用，不看配置中的 <c>Provider</c> 开关）。</summary>
    public static IServiceCollection AddTenonAdminS3Storage(this IServiceCollection services, Action<S3StorageOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new S3StorageOptions();
        configure(options);
        return Register(services, options);
    }

    /// <summary>显式传入 <see cref="S3StorageOptions"/> 启用 S3 对象存储。</summary>
    public static IServiceCollection AddTenonAdminS3Storage(this IServiceCollection services, S3StorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        return Register(services, options);
    }

    private static IServiceCollection Register(IServiceCollection services, S3StorageOptions options)
    {
        options.Validate();

        services.AddHttpClient(HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds);
        });

        services.TryAddSingleton(options);
        services.TryAddSingleton<S3FileStorage>(sp => new S3FileStorage(
            sp.GetRequiredService<S3StorageOptions>(),
            sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<ILogger<S3FileStorage>>(),
            sp.GetService<TimeProvider>()));
        services.TryAddSingleton<IFileStorage>(sp => sp.GetRequiredService<S3FileStorage>());
        services.TryAddSingleton<IS3FilePresigner>(sp => sp.GetRequiredService<S3FileStorage>());
        return services;
    }
}
