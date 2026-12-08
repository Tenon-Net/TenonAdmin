using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TenonAdmin.Core;

namespace TenonAdmin.Sms;

/// <summary>
/// 腾讯云短信（SMS <c>SendSms</c>）实现，使用 <c>TC3-HMAC-SHA256</c> 纯 BCL 调用。
/// <para>方法声明为 <c>virtual</c>，便于消费方按用途自定义模板或扩展参数列表。</para>
/// </summary>
public class TencentSmsSender : ISmsSender
{
    private const string Service = "sms";
    private const string Action = "SendSms";
    private const string Version = "2021-01-11";
    private const string ContentType = "application/json; charset=utf-8";

    private readonly TencentSmsOptions _options;
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly ILogger<TencentSmsSender> _logger;
    private readonly Uri _endpoint;
    private readonly string _canonicalUri;

    public TencentSmsSender(
        TencentSmsOptions options,
        HttpClient http,
        TimeProvider time,
        ILogger<TencentSmsSender> logger)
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

        var normalizedPhone = NormalizePhone(phone);
        var templateId = ResolveTemplateId(purpose);
        var templateParams = BuildTemplateParams(code, purpose);

        var json = JsonSerializer.Serialize(new
        {
            PhoneNumberSet = new[] { normalizedPhone },
            SmsSdkAppId = _options.SmsSdkAppId.Trim(),
            SignName = _options.SignName.Trim(),
            TemplateId = templateId,
            TemplateParamSet = templateParams,
        });
        var bodyBytes = Encoding.UTF8.GetBytes(json);

        var sig = SmsSigner.SignTencentTc3(
            _options.SecretId.Trim(),
            _options.SecretKey,
            _endpoint.Authority,
            _canonicalUri,
            ContentType,
            bodyBytes,
            _time.GetUtcNow(),
            Service,
            Action);

        using var req = new HttpRequestMessage(HttpMethod.Post, _endpoint);
        req.Headers.Host = _endpoint.Authority;
        req.Headers.TryAddWithoutValidation("X-TC-Action", Action);
        req.Headers.TryAddWithoutValidation("X-TC-Version", Version);
        req.Headers.TryAddWithoutValidation("X-TC-Region", _options.Region.Trim());
        req.Headers.TryAddWithoutValidation("X-TC-Timestamp", sig.Timestamp);
        req.Headers.TryAddWithoutValidation("Authorization", sig.Authorization);
        req.Options.Set(TenonDiagnostics.SuppressHttpClientTelemetryOptionKey, true);

        var content = new ByteArrayContent(bodyBytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(ContentType);
        req.Content = content;

        try
        {
            using var resp = await _http.SendAsync(req, cancellationToken);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken);
            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("腾讯云短信请求失败：Purpose={Purpose} Status={StatusCode}", purpose, (int)resp.StatusCode);
                throw new InvalidOperationException($"腾讯云短信发送失败（HTTP {(int)resp.StatusCode}）。");
            }

            ValidateResponse(body, purpose);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _logger.LogWarning("腾讯云短信发送异常：Purpose={Purpose} ExceptionType={ExceptionType}", purpose, ex.GetType().Name);
            throw new InvalidOperationException($"腾讯云短信发送异常（{ex.GetType().Name}）。", ex);
        }
    }

    /// <summary>将本地手机号规范化为 E.164（已有 <c>+</c> 前缀则原样保留，否则补齐 <see cref="TencentSmsOptions.DefaultCountryCode"/>）。</summary>
    protected virtual string NormalizePhone(string phone)
    {
        var trimmed = phone.Trim();
        return trimmed.StartsWith('+') ? trimmed : _options.DefaultCountryCode.Trim() + trimmed;
    }

    /// <summary>按用途解析腾讯云模板 ID；未命中时回退 <see cref="TencentSmsOptions.DefaultTemplateId"/>。</summary>
    protected virtual string ResolveTemplateId(string purpose)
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

        if (!string.IsNullOrWhiteSpace(_options.DefaultTemplateId))
            return _options.DefaultTemplateId.Trim();

        throw new InvalidOperationException($"腾讯云短信未配置用途 \"{purpose}\" 对应的模板 ID 或 DefaultTemplateId。");
    }

    /// <summary>构造腾讯云模板参数数组（默认仅传入验证码）。</summary>
    protected virtual string[] BuildTemplateParams(string code, string purpose) => [code];

    private void ValidateResponse(string responseBody, string purpose)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
            throw new InvalidOperationException("腾讯云短信响应为空。");

        using var doc = JsonDocument.Parse(responseBody);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("Response", out var respEl)
            || respEl.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("腾讯云短信响应格式无效。");
        }

        if (respEl.TryGetProperty("Error", out var errEl) && errEl.ValueKind == JsonValueKind.Object)
        {
            var errCode = errEl.TryGetProperty("Code", out var ec) && ec.ValueKind == JsonValueKind.String
                ? ec.GetString()
                : "unknown";
            _logger.LogWarning("腾讯云短信网关返回错误：Purpose={Purpose} VendorCode={VendorCode}", purpose, errCode);
            throw new InvalidOperationException($"腾讯云短信请求失败（Code={errCode}）。");
        }

        if (!respEl.TryGetProperty("SendStatusSet", out var statusSet)
            || statusSet.ValueKind != JsonValueKind.Array
            || statusSet.GetArrayLength() == 0)
        {
            throw new InvalidOperationException("腾讯云短信响应缺少 SendStatusSet。");
        }

        var first = statusSet[0];
        var itemCode = first.ValueKind == JsonValueKind.Object
                       && first.TryGetProperty("Code", out var ic)
                       && ic.ValueKind == JsonValueKind.String
            ? ic.GetString()
            : null;
        if (!string.Equals(itemCode, "Ok", StringComparison.Ordinal))
        {
            _logger.LogWarning("腾讯云短信下发失败：Purpose={Purpose} VendorCode={VendorCode}", purpose, itemCode ?? "unknown");
            throw new InvalidOperationException($"腾讯云短信下发失败（Code={itemCode ?? "unknown"}）。");
        }
    }
}
