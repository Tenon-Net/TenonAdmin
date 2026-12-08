namespace TenonAdmin.Sms;

/// <summary>短信服务商枚举。</summary>
public enum SmsProvider
{
    /// <summary>未启用外部短信通道（沿用内核日志通道）。</summary>
    None = 0,

    /// <summary>阿里云短信服务（Dysmsapi <c>SendSms</c>，<c>ACS3-HMAC-SHA256</c>）。</summary>
    Aliyun = 1,

    /// <summary>腾讯云短信服务（<c>sms.tencentcloudapi.com</c> <c>SendSms</c>，<c>TC3-HMAC-SHA256</c>）。</summary>
    Tencent = 2,
}

/// <summary>
/// 真实短信卫星包总配置（对应 <c>TenonAdmin:Sms</c> 节）。
/// 默认 <see cref="Provider"/> = <see cref="SmsProvider.None"/>（保持空操作，沿用内核开发期日志通道）。
/// </summary>
public class SmsOptions
{
    /// <summary>选用的短信服务商。</summary>
    public SmsProvider Provider { get; set; } = SmsProvider.None;

    /// <summary>单次 HTTP 调用超时秒数（范围 <c>[1, 60]</c>，默认 10）。</summary>
    public int TimeoutSeconds { get; set; } = 10;

    /// <summary>阿里云短信配置。</summary>
    public AliyunSmsOptions Aliyun { get; set; } = new();

    /// <summary>腾讯云短信配置。</summary>
    public TencentSmsOptions Tencent { get; set; } = new();

    /// <summary>校验超时范围与所选服务商的必填项。</summary>
    public void Validate()
    {
        if (!Enum.IsDefined(Provider))
            throw new InvalidOperationException("TenonAdmin:Sms:Provider 无效。");

        if (TimeoutSeconds is < 1 or > 60)
            throw new InvalidOperationException("TenonAdmin:Sms:TimeoutSeconds 必须在 1 到 60 之间。");

        switch (Provider)
        {
            case SmsProvider.Aliyun:
                if (Aliyun is null)
                    throw new InvalidOperationException("TenonAdmin:Sms:Aliyun 不能为空。");
                Aliyun.Validate();
                break;

            case SmsProvider.Tencent:
                if (Tencent is null)
                    throw new InvalidOperationException("TenonAdmin:Sms:Tencent 不能为空。");
                Tencent.Validate();
                break;
        }
    }
}

/// <summary>阿里云短信（Dysmsapi）配置。</summary>
public class AliyunSmsOptions
{
    /// <summary>RAM AccessKey ID。</summary>
    public string AccessKeyId { get; set; } = "";

    /// <summary>RAM AccessKey Secret（仅服务端保存）。</summary>
    public string AccessKeySecret { get; set; } = "";

    /// <summary>已审核通过的短信签名名称。</summary>
    public string SignName { get; set; } = "";

    /// <summary>兜底模板编码（当按 <c>purpose</c> 未命中 <see cref="Templates"/> 时使用）。</summary>
    public string DefaultTemplateCode { get; set; } = "";

    /// <summary>按业务用途（如 <c>login</c>、<c>mfa</c>）映射模板编码，键大小写不敏感。</summary>
    public Dictionary<string, string> Templates { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>模板中验证码变量名（默认 <c>code</c>）。</summary>
    public string CodeParamName { get; set; } = "code";

    /// <summary>接入端点（默认 <c>https://dysmsapi.aliyuncs.com</c>）。</summary>
    public string Endpoint { get; set; } = "https://dysmsapi.aliyuncs.com";

    /// <summary>解析规范化端点 URI。</summary>
    public Uri ResolveEndpoint() => SmsEndpointValidator.Validate(Endpoint, "TenonAdmin:Sms:Aliyun:Endpoint");

    /// <summary>校验阿里云短信必填凭据、签名、模板与端点。</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(AccessKeyId) || string.IsNullOrWhiteSpace(AccessKeySecret))
            throw new InvalidOperationException("启用阿里云短信需配置 AccessKeyId + AccessKeySecret(TenonAdmin:Sms:Aliyun)。");

        if (string.IsNullOrWhiteSpace(SignName))
            throw new InvalidOperationException("启用阿里云短信需配置 SignName(TenonAdmin:Sms:Aliyun)。");

        if (string.IsNullOrWhiteSpace(CodeParamName))
            throw new InvalidOperationException("TenonAdmin:Sms:Aliyun:CodeParamName 不能为空。");

        var hasTemplate = !string.IsNullOrWhiteSpace(DefaultTemplateCode)
                          || Templates.Values.Any(v => !string.IsNullOrWhiteSpace(v));
        if (!hasTemplate)
            throw new InvalidOperationException("启用阿里云短信需至少配置 DefaultTemplateCode 或 Templates 中的模板编码。");

        _ = ResolveEndpoint();
    }
}

/// <summary>腾讯云短信（SMS）配置。</summary>
public class TencentSmsOptions
{
    /// <summary>腾讯云 SecretId。</summary>
    public string SecretId { get; set; } = "";

    /// <summary>腾讯云 SecretKey（仅服务端保存）。</summary>
    public string SecretKey { get; set; } = "";

    /// <summary>短信应用 <c>SmsSdkAppId</c>。</summary>
    public string SmsSdkAppId { get; set; } = "";

    /// <summary>已审核通过的短信签名内容。</summary>
    public string SignName { get; set; } = "";

    /// <summary>兜底模板 ID。</summary>
    public string DefaultTemplateId { get; set; } = "";

    /// <summary>按业务用途（如 <c>login</c>、<c>mfa</c>）映射模板 ID，键大小写不敏感。</summary>
    public Dictionary<string, string> Templates { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>地域参数（默认 <c>ap-guangzhou</c>）。</summary>
    public string Region { get; set; } = "ap-guangzhou";

    /// <summary>本地手机号无国际区号前缀时自动补齐的默认区号（默认 <c>+86</c>）。</summary>
    public string DefaultCountryCode { get; set; } = "+86";

    /// <summary>接入端点（默认 <c>https://sms.tencentcloudapi.com</c>）。</summary>
    public string Endpoint { get; set; } = "https://sms.tencentcloudapi.com";

    /// <summary>解析规范化端点 URI。</summary>
    public Uri ResolveEndpoint() => SmsEndpointValidator.Validate(Endpoint, "TenonAdmin:Sms:Tencent:Endpoint");

    /// <summary>校验腾讯云短信必填凭据、应用 ID、区号、模板与端点。</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(SecretId) || string.IsNullOrWhiteSpace(SecretKey))
            throw new InvalidOperationException("启用腾讯云短信需配置 SecretId + SecretKey(TenonAdmin:Sms:Tencent)。");

        if (string.IsNullOrWhiteSpace(SmsSdkAppId))
            throw new InvalidOperationException("启用腾讯云短信需配置 SmsSdkAppId(TenonAdmin:Sms:Tencent)。");

        if (string.IsNullOrWhiteSpace(SignName))
            throw new InvalidOperationException("启用腾讯云短信需配置 SignName(TenonAdmin:Sms:Tencent)。");

        if (string.IsNullOrWhiteSpace(Region))
            throw new InvalidOperationException("启用腾讯云短信需配置 Region(TenonAdmin:Sms:Tencent)。");

        var cc = DefaultCountryCode?.Trim() ?? "";
        if (cc.Length < 2 || cc[0] != '+' || !cc[1..].All(char.IsAsciiDigit))
            throw new InvalidOperationException("TenonAdmin:Sms:Tencent:DefaultCountryCode 必须为 +数字 形式（例如 +86）。");

        var hasTemplate = !string.IsNullOrWhiteSpace(DefaultTemplateId)
                          || Templates.Values.Any(v => !string.IsNullOrWhiteSpace(v));
        if (!hasTemplate)
            throw new InvalidOperationException("启用腾讯云短信需至少配置 DefaultTemplateId 或 Templates 中的模板 ID。");

        _ = ResolveEndpoint();
    }
}

internal static class SmsEndpointValidator
{
    internal static Uri Validate(string rawEndpoint, string configPath)
    {
        if (string.IsNullOrWhiteSpace(rawEndpoint)
            || !Uri.TryCreate(rawEndpoint.Trim(), UriKind.Absolute, out var uri)
            || (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new InvalidOperationException($"{configPath} 必须是合法的 http/https 绝对地址，且不能包含查询字符串或片段。");
        }

        return uri;
    }
}
