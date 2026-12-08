using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace TenonAdmin.Sms;

/// <summary>阿里云 V3（<c>ACS3-HMAC-SHA256</c>）签名输出。</summary>
public sealed record AliyunV3Signature(
    string Authorization,
    string Date,
    string Nonce,
    string ContentSha256);

/// <summary>腾讯云 V3（<c>TC3-HMAC-SHA256</c>）签名输出。</summary>
public sealed record TencentTc3Signature(
    string Authorization,
    string Timestamp);

/// <summary>
/// 纯 BCL 短信厂商 V3 HTTP 请求签名算法实现（零第三方 SDK）。
/// </summary>
public static class SmsSigner
{
    /// <summary>
    /// 计算阿里云 OpenAPI V3 签名（<c>ACS3-HMAC-SHA256</c>）。
    /// </summary>
    public static AliyunV3Signature SignAliyunV3(
        string accessKeyId,
        string accessKeySecret,
        string host,
        string canonicalUri,
        string contentType,
        ReadOnlySpan<byte> bodyBytes,
        DateTimeOffset utcNow,
        string nonce,
        string action = "SendSms",
        string version = "2017-05-25")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accessKeyId);
        ArgumentException.ThrowIfNullOrWhiteSpace(accessKeySecret);
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(canonicalUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        ArgumentException.ThrowIfNullOrWhiteSpace(nonce);

        var contentSha256 = Sha256HexLower(bodyBytes);
        var date = utcNow.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var normalizedHost = host.Trim().ToLowerInvariant();
        var normalizedContentType = contentType.Trim().ToLowerInvariant();

        const string signedHeaders = "content-type;host;x-acs-action;x-acs-content-sha256;x-acs-date;x-acs-signature-nonce;x-acs-version";
        var canonicalHeaders =
            $"content-type:{normalizedContentType}\n" +
            $"host:{normalizedHost}\n" +
            $"x-acs-action:{action.Trim()}\n" +
            $"x-acs-content-sha256:{contentSha256}\n" +
            $"x-acs-date:{date}\n" +
            $"x-acs-signature-nonce:{nonce.Trim()}\n" +
            $"x-acs-version:{version.Trim()}\n";

        var canonicalRequest =
            $"POST\n{canonicalUri}\n\n{canonicalHeaders}\n{signedHeaders}\n{contentSha256}";

        var stringToSign = $"ACS3-HMAC-SHA256\n{Sha256HexLower(Encoding.UTF8.GetBytes(canonicalRequest))}";
        var signature = HmacSha256HexLower(Encoding.UTF8.GetBytes(accessKeySecret), Encoding.UTF8.GetBytes(stringToSign));
        var authorization = $"ACS3-HMAC-SHA256 Credential={accessKeyId},SignedHeaders={signedHeaders},Signature={signature}";

        return new AliyunV3Signature(authorization, date, nonce.Trim(), contentSha256);
    }

    /// <summary>
    /// 计算腾讯云 API 3.0 V3 签名（<c>TC3-HMAC-SHA256</c>）。
    /// </summary>
    public static TencentTc3Signature SignTencentTc3(
        string secretId,
        string secretKey,
        string host,
        string canonicalUri,
        string contentType,
        ReadOnlySpan<byte> bodyBytes,
        DateTimeOffset utcNow,
        string service = "sms",
        string action = "SendSms")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secretId);
        ArgumentException.ThrowIfNullOrWhiteSpace(secretKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(canonicalUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);

        var timestamp = utcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var utcDate = utcNow.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var hashedPayload = Sha256HexLower(bodyBytes);

        const string signedHeaders = "content-type;host;x-tc-action";
        var canonicalHeaders =
            $"content-type:{contentType.Trim().ToLowerInvariant()}\n" +
            $"host:{host.Trim().ToLowerInvariant()}\n" +
            $"x-tc-action:{action.Trim().ToLowerInvariant()}\n";

        var canonicalRequest =
            $"POST\n{canonicalUri}\n\n{canonicalHeaders}\n{signedHeaders}\n{hashedPayload}";

        var credentialScope = $"{utcDate}/{service}/tc3_request";
        var stringToSign =
            $"TC3-HMAC-SHA256\n{timestamp}\n{credentialScope}\n{Sha256HexLower(Encoding.UTF8.GetBytes(canonicalRequest))}";

        var secretDate = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes("TC3" + secretKey),
            Encoding.UTF8.GetBytes(utcDate));
        var secretService = HMACSHA256.HashData(
            secretDate,
            Encoding.UTF8.GetBytes(service));
        var secretSigning = HMACSHA256.HashData(
            secretService,
            Encoding.UTF8.GetBytes("tc3_request"));
        var signature = HmacSha256HexLower(secretSigning, Encoding.UTF8.GetBytes(stringToSign));

        var authorization =
            $"TC3-HMAC-SHA256 Credential={secretId}/{credentialScope}, SignedHeaders={signedHeaders}, Signature={signature}";

        return new TencentTc3Signature(authorization, timestamp);
    }

    private static string Sha256HexLower(ReadOnlySpan<byte> data) =>
        Convert.ToHexStringLower(SHA256.HashData(data));

    private static string HmacSha256HexLower(ReadOnlySpan<byte> key, ReadOnlySpan<byte> data) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(key, data));
}
