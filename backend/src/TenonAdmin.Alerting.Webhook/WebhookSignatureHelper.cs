using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace TenonAdmin.Alerting.Webhook;

/// <summary>
/// 群机器人 Webhook 加签纯函数（钉钉与飞书自定义机器人签名算法）。
/// </summary>
public static class WebhookSignatureHelper
{
    /// <summary>
    /// 构造钉钉群机器人加签请求地址：
    /// <c>timestamp</c>（毫秒）+ <c>\n</c> + <c>secret</c>，以 <c>secret</c> 为密钥做 HMAC-SHA256，
    /// Base64 后 URL 编码并拼接到查询参数 <c>timestamp</c> 与 <c>sign</c>。
    /// </summary>
    public static string BuildDingTalkSignedUrl(string webhookUrl, string secret, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(webhookUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);

        var timestamp = now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        var stringToSign = $"{timestamp}\n{secret}";
        var hmac = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secret),
            Encoding.UTF8.GetBytes(stringToSign));
        var sign = Uri.EscapeDataString(Convert.ToBase64String(hmac));
        var separator = webhookUrl.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        return $"{webhookUrl}{separator}timestamp={timestamp}&sign={sign}";
    }

    /// <summary>
    /// 计算飞书群机器人签名：
    /// 取秒级时间戳，拼接 <c>stringToSign = $"{timestamp}\n{secret}"</c>，
    /// 注意飞书规范以 <c>stringToSign</c> 作为 HMAC-SHA256 密钥、对空字节数组计算摘要后 Base64 编码。
    /// </summary>
    public static (string Timestamp, string Sign) ComputeFeishuSignature(string secret, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);

        var timestamp = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var stringToSign = $"{timestamp}\n{secret}";
        var hmac = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(stringToSign),
            ReadOnlySpan<byte>.Empty);
        return (timestamp, Convert.ToBase64String(hmac));
    }
}
