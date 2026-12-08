namespace TenonAdmin.Auth.Feishu;

/// <summary>
/// 飞书外部登录配置(对应 <c>TenonAdmin:ExternalAuth:Feishu</c>)。
/// Code 固定为 <c>feishu</c>;密钥随部署配置,不进库。支持通过 <see cref="AuthorizeEndpoint"/> 与
/// <see cref="ApiBaseUrl"/> 切换飞书国际版（Lark）端点。
/// </summary>
public class FeishuAuthOptions
{
    /// <summary>应用 App ID（例如 <c>cli_xxx</c>）。</summary>
    public string AppId { get; set; } = "";

    /// <summary>应用 App Secret（仅服务端保存,不进 providers 响应）。</summary>
    public string AppSecret { get; set; } = "";

    /// <summary>登录页与绑定列表显示名;空或空白回退 <c>飞书</c>。</summary>
    public string DisplayName { get; set; } = "飞书";

    /// <summary>可选 Iconify 图标名(前端 brand map 优先匹配 code=feishu)。</summary>
    public string? Icon { get; set; }

    /// <summary>可选 OAuth 权限范围（如 <c>contact:user.base:readonly</c>）;留空则不附带 <c>scope</c> 参数。</summary>
    public string? Scope { get; set; }

    /// <summary>授权页地址;默认飞书开放平台授权地址,国际版可改为 Lark 地址。</summary>
    public string AuthorizeEndpoint { get; set; } = FeishuExternalAuthProvider.DefaultAuthorizeEndpoint;

    /// <summary>开放平台 API 根地址;默认 <c>https://open.feishu.cn</c>,国际版可改为 <c>https://open.larksuite.com</c>。</summary>
    public string ApiBaseUrl { get; set; } = FeishuExternalAuthProvider.DefaultApiBaseUrl;

    /// <summary>校验配置并解析规范化后的授权地址。</summary>
    public Uri ResolveAuthorizeEndpoint() =>
        ValidateEndpointUri(
            string.IsNullOrWhiteSpace(AuthorizeEndpoint)
                ? FeishuExternalAuthProvider.DefaultAuthorizeEndpoint
                : AuthorizeEndpoint.Trim(),
            nameof(AuthorizeEndpoint),
            trimTrailingSlash: false);

    /// <summary>校验配置并解析规范化后的开放平台 API 根地址（移除末尾斜杠）。</summary>
    public string ResolveApiBaseUrl()
    {
        var raw = string.IsNullOrWhiteSpace(ApiBaseUrl)
            ? FeishuExternalAuthProvider.DefaultApiBaseUrl
            : ApiBaseUrl.Trim().TrimEnd('/');
        var uri = ValidateEndpointUri(raw, nameof(ApiBaseUrl), trimTrailingSlash: true);
        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    /// <summary>校验飞书外部登录配置必填项与端点合法性。</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(AppId) || string.IsNullOrWhiteSpace(AppSecret))
            throw new InvalidOperationException("启用飞书登录需配置 AppId + AppSecret(TenonAdmin:ExternalAuth:Feishu)。");

        _ = ResolveAuthorizeEndpoint();
        _ = ResolveApiBaseUrl();
    }

    private static Uri ValidateEndpointUri(string value, string propertyName, bool trimTrailingSlash)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new InvalidOperationException(
                $"TenonAdmin:ExternalAuth:Feishu:{propertyName} 必须是合法的 http/https 绝对地址,且不能包含查询字符串或片段。");
        }

        if (trimTrailingSlash && value.Length == 0)
            throw new InvalidOperationException($"TenonAdmin:ExternalAuth:Feishu:{propertyName} 不能为空。");

        return uri;
    }
}
