using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TenonAdmin.Core;

namespace TenonAdmin.Alerting.Webhook;

/// <summary>
/// 群机器人 Webhook 告警出口（企业微信 / 钉钉 / 飞书），实现 <see cref="IAlertSink"/>。
/// <para>所有关键步骤均声明为 <c>virtual</c>，便于消费方按渠道过滤或消息排版二次定制。</para>
/// </summary>
public class WebhookAlertSink : IAlertSink
{
    public const string HttpClientName = "TenonAdmin.Alerting.Webhook";
    private const int WeComMaxUtf8Bytes = 2048;

    private readonly WebhookAlertOptions _options;
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly ILogger<WebhookAlertSink> _logger;

    public WebhookAlertSink(
        WebhookAlertOptions options,
        HttpClient http,
        TimeProvider time,
        ILogger<WebhookAlertSink> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);

        _options = options;
        _http = http;
        _time = time;
        _logger = logger;
    }

    /// <inheritdoc />
    public virtual async Task SendAsync(AlertMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!_options.Enabled) return;

        for (var i = 0; i < _options.Channels.Count; i++)
        {
            var channel = _options.Channels[i];
            if (channel is null || !ShouldSend(channel, message)) continue;

            try
            {
                await SendToChannelAsync(channel, message, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 仅记录安全通道名称、分类与异常类型，禁止输出 WebhookUrl、Secret 或原始响应体
                var label = ResolveChannelLabel(channel, i);
                _logger.LogWarning("群机器人告警发送失败：Channel={Channel} Provider={Provider} Category={Category} ExceptionType={ExceptionType}",
                    label, channel.Provider, message.Category, ex.GetType().Name);
            }
        }
    }

    /// <summary>判断某条告警是否命中当前通道的启用态、级别与分类过滤规则。</summary>
    protected virtual bool ShouldSend(WebhookChannelOptions channel, AlertMessage message)
    {
        if (!channel.Enabled) return false;
        if (message.Severity < channel.MinSeverity) return false;
        if (channel.Categories.Count == 0) return true;

        var category = message.Category ?? "";
        foreach (var rawPattern in channel.Categories)
        {
            if (string.IsNullOrWhiteSpace(rawPattern)) continue;
            var pattern = rawPattern.Trim();
            if (pattern.EndsWith(".*", StringComparison.Ordinal))
            {
                var prefix = pattern[..^1]; // 保留末尾点号，如 "job."
                if (category.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            else if (string.Equals(category, pattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>将告警消息格式化为纯文本，并按配置上限及平台字节限制安全截断。</summary>
    protected virtual string FormatContent(WebhookChannelOptions channel, AlertMessage message)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(channel.KeywordPrefix))
            sb.Append(channel.KeywordPrefix.Trim()).Append(' ');

        sb.Append('[').Append(message.Severity).Append("] ").Append(message.Title.Trim());

        if (!string.IsNullOrWhiteSpace(message.Category) || !string.IsNullOrWhiteSpace(message.SourceKey))
        {
            sb.Append('\n');
            if (!string.IsNullOrWhiteSpace(message.Category))
                sb.Append("分类: ").Append(message.Category.Trim());
            if (!string.IsNullOrWhiteSpace(message.SourceKey))
            {
                if (!string.IsNullOrWhiteSpace(message.Category))
                    sb.Append(" | ");
                sb.Append("来源: ").Append(message.SourceKey.Trim());
            }
        }

        if (!string.IsNullOrWhiteSpace(message.Body))
            sb.Append('\n').Append(message.Body.Trim());

        var maxUtf8Bytes = channel.Provider == WebhookProvider.WeCom ? WeComMaxUtf8Bytes : (int?)null;
        return TruncateSafely(sb.ToString(), _options.MaxContentLength, maxUtf8Bytes);
    }

    /// <summary>向单个群机器人通道推送消息并校验响应状态码。</summary>
    protected virtual async Task SendToChannelAsync(
        WebhookChannelOptions channel,
        AlertMessage message,
        CancellationToken cancellationToken)
    {
        var content = FormatContent(channel, message);
        var url = channel.WebhookUrl.Trim();
        var mobiles = channel.MentionedMobiles
            .Where(m => !string.IsNullOrWhiteSpace(m))
            .Select(m => m.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        string payload;
        switch (channel.Provider)
        {
            case WebhookProvider.WeCom:
                payload = BuildWeComPayload(content, channel.AtAll, mobiles);
                break;

            case WebhookProvider.DingTalk:
                if (!string.IsNullOrWhiteSpace(channel.Secret))
                    url = WebhookSignatureHelper.BuildDingTalkSignedUrl(url, channel.Secret.Trim(), _time.GetUtcNow());
                payload = BuildDingTalkPayload(content, channel.AtAll, mobiles);
                break;

            case WebhookProvider.Feishu:
                payload = BuildFeishuPayload(content, channel.Secret, _time.GetUtcNow());
                break;

            default:
                throw new InvalidOperationException($"不支持的群机器人平台：{channel.Provider}");
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        req.Options.Set(TenonDiagnostics.SuppressHttpClientTelemetryOptionKey, true);
        using var resp = await _http.SendAsync(req, cancellationToken);
        var body = await resp.Content.ReadAsStringAsync(cancellationToken);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Webhook HTTP {(int)resp.StatusCode}");

        ValidateVendorResponse(channel.Provider, body);
    }

    private static string BuildWeComPayload(string content, bool atAll, string[] mobiles)
    {
        var textObj = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["content"] = content,
        };
        if (atAll)
            textObj["mentioned_list"] = new[] { "@all" };
        if (mobiles.Length > 0)
            textObj["mentioned_mobile_list"] = mobiles;

        return JsonSerializer.Serialize(new
        {
            msgtype = "text",
            text = textObj,
        });
    }

    private static string BuildDingTalkPayload(string content, bool atAll, string[] mobiles)
    {
        var payload = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["msgtype"] = "text",
            ["text"] = new { content },
        };

        if (atAll || mobiles.Length > 0)
        {
            var at = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["isAtAll"] = atAll,
            };
            if (mobiles.Length > 0)
                at["atMobiles"] = mobiles;
            payload["at"] = at;
        }

        return JsonSerializer.Serialize(payload);
    }

    private static string BuildFeishuPayload(string content, string? secret, DateTimeOffset now)
    {
        var payload = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["msg_type"] = "text",
            ["content"] = new { text = content },
        };

        if (!string.IsNullOrWhiteSpace(secret))
        {
            var (timestamp, sign) = WebhookSignatureHelper.ComputeFeishuSignature(secret.Trim(), now);
            payload["timestamp"] = timestamp;
            payload["sign"] = sign;
        }

        return JsonSerializer.Serialize(payload);
    }

    private static void ValidateVendorResponse(WebhookProvider provider, string responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
            throw new InvalidOperationException("Webhook 响应为空。");

        using var doc = JsonDocument.Parse(responseBody);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Webhook 响应不是 JSON 对象。");

        switch (provider)
        {
            case WebhookProvider.WeCom:
            case WebhookProvider.DingTalk:
                if (!TryReadZeroInt(root, "errcode"))
                    throw new InvalidOperationException($"{provider} Webhook 返回非零 errcode。");
                break;

            case WebhookProvider.Feishu:
                if (!TryReadZeroInt(root, "code") && !TryReadZeroInt(root, "StatusCode"))
                    throw new InvalidOperationException("Feishu Webhook 返回非零 code/StatusCode。");
                break;
        }
    }

    private static bool TryReadZeroInt(JsonElement root, string propertyName) =>
        root.TryGetProperty(propertyName, out var el)
        && el.ValueKind == JsonValueKind.Number
        && el.TryGetInt32(out var code)
        && code == 0;

    private static string ResolveChannelLabel(WebhookChannelOptions channel, int index) =>
        string.IsNullOrWhiteSpace(channel.Name) ? $"channel-{index}" : channel.Name.Trim();

    private static string TruncateSafely(string text, int maxChars, int? maxUtf8Bytes)
    {
        const string ellipsis = "...";
        var utf8 = Encoding.UTF8;
        var needsTruncate = text.Length > maxChars
                            || (maxUtf8Bytes.HasValue && utf8.GetByteCount(text) > maxUtf8Bytes.Value);
        if (!needsTruncate) return text;

        var charBudget = Math.Max(0, maxChars - ellipsis.Length);
        var byteBudget = maxUtf8Bytes.HasValue
            ? Math.Max(0, maxUtf8Bytes.Value - utf8.GetByteCount(ellipsis))
            : int.MaxValue;

        var sb = new StringBuilder(Math.Min(text.Length, maxChars));
        var byteCount = 0;

        foreach (var rune in text.EnumerateRunes())
        {
            var runeChars = rune.Utf16SequenceLength;
            var runeBytes = rune.Utf8SequenceLength;
            if (sb.Length + runeChars > charBudget || byteCount + runeBytes > byteBudget)
                break;

            sb.Append(rune.ToString());
            byteCount += runeBytes;
        }

        if (sb.Length + ellipsis.Length <= maxChars && (!maxUtf8Bytes.HasValue || byteCount + utf8.GetByteCount(ellipsis) <= maxUtf8Bytes.Value))
            sb.Append(ellipsis);

        return sb.ToString();
    }
}
