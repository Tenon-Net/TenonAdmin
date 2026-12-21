using TenonAdmin.Core;

namespace TenonAdmin.Mcp;

/// <summary>宿主显式开启诊断，未配置时只公开消费者注册的工具。</summary>
public sealed class McpOptions
{
    public bool? EnableDiagnostics { get; set; }
    /// <summary>开启后宿主启动时撤销仍在有效期内的独立授权。关闭后须重新批准。</summary>
    public bool RequireSession { get; set; }
    public int TokenHours { get; set; } = 7 * 24;
    public int BoundHours { get; set; } = 8;
    public int RequestsPerMinute { get; set; } = 120;
    public int RequestsPerIpPerMinute { get; set; } = 300;

    /// <summary>对外 MCP 地址，反向代理和 OAuth 部署应显式指定。</summary>
    public string? ResourceUrl { get; set; }

    /// <summary>受信 OAuth 授权服务器的 HTTPS 颁发者地址。留空仅支持个人令牌。</summary>
    public string? Authority { get; set; }
    public int OAuthAccessMinutes { get; set; } = 15;
    public int OAuthGrantHours { get; set; } = 7 * 24;
    public string[] AllowedOrigins { get; set; } = [];

    internal bool OAuthEnabled => !string.IsNullOrEmpty(Authority);
    internal string MetadataPath => "/.well-known/oauth-protected-resource" + new Uri(ResourceUrl!).AbsolutePath;

    internal void Validate()
    {
        if (TokenHours is <= 0 or > 8760 || BoundHours is <= 0 or > 8760
            || OAuthGrantHours is <= 0 or > 8760 || OAuthAccessMinutes is <= 0 or > 1440
            || RequestsPerMinute < 1 || RequestsPerIpPerMinute < 1)
            throw new InvalidOperationException("MCP 令牌期限、会话期限和请求限额必须在有效范围内。");
        if (ResourceUrl is not null && (!ValidUrl(ResourceUrl, out var resource)
            || !resource.AbsolutePath.EndsWith("/mcp", StringComparison.Ordinal)))
            throw new InvalidOperationException("MCP 的 ResourceUrl 必须是以 /mcp 结尾的绝对地址，非回环地址必须使用 HTTPS。");
        if (OAuthEnabled && (!ValidUrl(Authority!, out var issuer) || issuer.Scheme != Uri.UriSchemeHttps
            || ResourceUrl is null))
            throw new InvalidOperationException("OAuth 模式需要 HTTPS Authority 和明确的 ResourceUrl。");
        if (AllowedOrigins.Any(origin => !ValidUrl(origin, out var uri) || uri.GetLeftPart(UriPartial.Authority) != origin))
            throw new InvalidOperationException("MCP AllowedOrigins 必须是明确的来源，不能包含路径或通配符。");
    }

    private static bool ValidUrl(string url, out Uri uri) =>
        Uri.TryCreate(url, UriKind.Absolute, out uri!)
        && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
        && uri.Query == "" && uri.Fragment == "" && uri.UserInfo == "";
}

/// <summary>卫星包错误码，业务文案由前端本地化。</summary>
public static class McpErrors
{
    public const ErrorCode InvalidArguments = (ErrorCode)51001;
}
