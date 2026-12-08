using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TenonAdmin.Core;

namespace TenonAdmin.Sms;

/// <summary>
/// 阿里云短信（Dysmsapi <c>SendSms</c>）实现，使用 <c>ACS3-HMAC-SHA256</c> 纯 BCL 调用。
/// <para>方法声明为 <c>virtual</c>，便于消费方按用途自定义模板或扩展参数映射。</para>
/// </summary>
public class AliyunSmsSender : ISmsSender
{
    private const string Action = "SendSms";
    private const string Version = "2017-05-25";
    private const string ContentType = "application/x-www-form-urlencoded";

    private readonly AliyunSmsOptions _options;
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly ILogger<AliyunSmsSender> _logger;
    private readonly Uri _endpoint;
    private readonly string _canonicalUri;

    public AliyunSmsSender(
        AliyunSmsOptions options,
        HttpClient http,
        TimeProvider time,
        ILogger<AliyunSmsSender> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);

        options.Validate();
        _options = options;
        _http = http;
        _time = time;
        _logger = logger;
        _endpoint = options.ResolveEndpoint();
        _canonicalUri = string.IsNullOrEmpty(_endpoint.AbsolutePath) ? "/" : _endpoint.AbsolutePath;
    }

    /// <inheritdoc />
    public virtual async Task SendCodeAsync(string phone, string code, string purpose, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(phone);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);

        var templateCode = ResolveTemplateCode(purpose);
        var templateParam = BuildTemplateParamJson(code, purpose);
        var formBody = BuildFormBody(phone.Trim(), _options.SignName.Trim(), templateCode, templateParam);
        var bodyBytes = Encoding.UTF8.GetBytes(formBody);

        var sig = SmsSigner.SignAliyunV3(
            _options.AccessKeyId.Trim(),
            _options.AccessKeySecret,
            _endpoint.Authority,
            _canonicalUri,
            ContentType,
            bodyBytes,
            _time.GetUtcNow(),
            Guid.NewGuid().ToString("N"),
            Action,
            Version);

        using var req = new HttpRequestMessage(HttpMethod.Post, _endpoint);
        req.Headers.Host = _endpoint.Authority;
        req.Headers.TryAddWithoutValidation("x-acs-action", Action);
        req.Headers.TryAddWithoutValidation("x-acs-version", Version);
        req.Headers.TryAddWithoutValidation("x-acs-date", sig.Date);
        req.Headers.TryAddWithoutValidation("x-acs-signature-nonce", sig.Nonce);
        req.Headers.TryAddWithoutValidation("x-acs-content-sha256", sig.ContentSha256);
        req.Headers.TryAddWithoutValidation("Authorization", sig.Authorization);
        req.Options.Set(TenonDiagnostics.SuppressHttpClientTelemetryOptionKey, true);

        var content = new ByteArrayContent(bodyBytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(ContentType);
        req.Content = content;

        try
        {
            using var resp = await _http.SendAsync(req, cancellationToken);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken);
            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("阿里云短信请求失败：Purpose={Purpose} Status={StatusCode}", purpose, (int)resp.StatusCode);
                throw new InvalidOperationException($"阿里云短信发送失败（HTTP {(int)resp.StatusCode}）。");
            }

            ValidateResponse(body, purpose);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _logger.LogWarning("阿里云短信发送异常：Purpose={Purpose} ExceptionType={ExceptionType}", purpose, ex.GetType().Name);
            throw new InvalidOperationException($"阿里云短信发送异常（{ex.GetType().Name}）。", ex);
        }
    }

    /// <summary>按用途解析短信模板编码；未命中 <see cref="AliyunSmsOptions.Templates"/> 时回退 <see cref="AliyunSmsOptions.DefaultTemplateCode"/>。</summary>
    protected virtual string ResolveTemplateCode(string purpose)
    {
        if (!string.IsNullOrWhiteSpace(purpose))
        {
            var normalizedPurpose = purpose.Trim();
            foreach (var kvp in _options.Templates)
            {
                if (string.Equals(kvp.Key?.Trim(), normalizedPurpose, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(kvp.Value))
                {
                    return kvp.Value.Trim();
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(_options.DefaultTemplateCode))
            return _options.DefaultTemplateCode.Trim();

        throw new InvalidOperationException($"阿里云短信未配置用途 \"{purpose}\" 对应的模板编码或 DefaultTemplateCode。");
    }

    /// <summary>构造阿里云模板参数 JSON（默认仅包含验证码字段）。</summary>
    protected virtual string BuildTemplateParamJson(string code, string purpose) =>
        JsonSerializer.Serialize(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [_options.CodeParamName.Trim()] = code,
        });

    private static string BuildFormBody(string phone, string signName, string templateCode, string templateParam) =>
        $"PhoneNumbers={Uri.EscapeDataString(phone)}" +
        $"&SignName={Uri.EscapeDataString(signName)}" +
        $"&TemplateCode={Uri.EscapeDataString(templateCode)}" +
        $"&TemplateParam={Uri.EscapeDataString(templateParam)}";

    private void ValidateResponse(string responseBody, string purpose)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
            throw new InvalidOperationException("阿里云短信响应为空。");

        using var doc = JsonDocument.Parse(responseBody);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("阿里云短信响应不是 JSON 对象。");

        var code = root.TryGetProperty("Code", out var codeEl) && codeEl.ValueKind == JsonValueKind.String
            ? codeEl.GetString()
            : null;
        if (!string.Equals(code, "OK", StringComparison.Ordinal))
        {
            // 仅记录业务错误码（禁止记录手机号、验证码或敏感原始响应）
            _logger.LogWarning("阿里云短信返回业务失败：Purpose={Purpose} VendorCode={VendorCode}", purpose, code ?? "unknown");
            throw new InvalidOperationException($"阿里云短信发送被拒绝（Code={code ?? "unknown"}）。");
        }
    }
}
