using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace TenonAdmin.Storage.S3;

/// <summary>
/// AWS Signature Version 4 纯 BCL 实现（覆盖请求头签名与 Query 预签名 URL）。
/// <para>严格遵循 AWS SigV4 规范：RFC 3986 逐字节编码（大写十六进制）、按编码后键值排序、派生四级 HMAC-SHA256 签名密钥。</para>
/// </summary>
public static class AwsSigV4Signer
{
    /// <summary>未签名流/预签名固定载荷摘要字面量。</summary>
    public const string UnsignedPayload = "UNSIGNED-PAYLOAD";

    /// <summary>空请求体 SHA-256 十六进制摘要（小写）。</summary>
    public static readonly string EmptyPayloadSha256 = Sha256Hex([]);

    /// <summary>计算字节序列的 lowercase hex SHA-256 摘要。</summary>
    public static string Sha256Hex(ReadOnlySpan<byte> data)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(data, hash);
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>
    /// 按 AWS SigV4（RFC 3986 非保留字符集）进行 UTF-8 百分号编码（百分号十六进制一律大写）。
    /// <paramref name="encodeSlash"/> 为 <c>false</c> 时保留路径中的 <c>'/'</c>。
    /// </summary>
    public static string UriEncode(string value, bool encodeSlash = true)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;

        var bytes = Encoding.UTF8.GetBytes(value);
        var sb = new StringBuilder(bytes.Length * 2);
        foreach (var b in bytes)
        {
            if ((b >= 'A' && b <= 'Z') ||
                (b >= 'a' && b <= 'z') ||
                (b >= '0' && b <= '9') ||
                b is (byte)'-' or (byte)'_' or (byte)'.' or (byte)'~')
            {
                sb.Append((char)b);
            }
            else if (b == '/' && !encodeSlash)
            {
                sb.Append('/');
            }
            else
            {
                sb.Append('%');
                sb.Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// 对出站 S3 HTTP 请求注入 <c>x-amz-date</c>、<c>x-amz-content-sha256</c>、可选 <c>x-amz-security-token</c> 与 <c>Authorization</c> 头。
    /// 返回计算得到的 Authorization 值，便于调用与测试校验。
    /// </summary>
    public static string SignRequest(
        HttpRequestMessage request,
        string accessKey,
        string secretKey,
        string region,
        string? sessionToken,
        string payloadHash,
        DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.RequestUri is null)
            throw new ArgumentException("HttpRequestMessage 必须具有绝对 RequestUri。", nameof(request));

        var utc = utcNow.ToUniversalTime();
        var amzDate = utc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var dateStamp = utc.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

        // 先设置参与签名的 x-amz-* 请求头，再统一收集所有标头规范化
        var hostValue = FormatHostHeader(request.RequestUri);
        request.Headers.Host = hostValue;
        request.Headers.Remove("x-amz-date");
        request.Headers.TryAddWithoutValidation("x-amz-date", amzDate);
        request.Headers.Remove("x-amz-content-sha256");
        request.Headers.TryAddWithoutValidation("x-amz-content-sha256", payloadHash);
        request.Headers.Remove("x-amz-security-token");
        if (!string.IsNullOrEmpty(sessionToken))
            request.Headers.TryAddWithoutValidation("x-amz-security-token", sessionToken);
        request.Headers.Remove("Authorization");

        var headerMap = new SortedDictionary<string, string>(StringComparer.Ordinal);
        headerMap["host"] = hostValue;

        foreach (var h in request.Headers)
        {
            var key = h.Key.ToLowerInvariant();
            if (key == "host") continue;
            headerMap[key] = NormalizeHeaderValue(h.Value);
        }

        var canonicalHeaders = new StringBuilder();
        var signedHeaders = new StringBuilder();
        var first = true;
        foreach (var kv in headerMap)
        {
            canonicalHeaders.Append(kv.Key).Append(':').Append(kv.Value).Append('\n');
            if (!first) signedHeaders.Append(';');
            signedHeaders.Append(kv.Key);
            first = false;
        }

        var canonicalUri = BuildCanonicalUri(request.RequestUri);
        var canonicalQuery = BuildCanonicalQueryString(request.RequestUri.Query);
        var signedHeadersStr = signedHeaders.ToString();

        var canonicalRequest = string.Join('\n',
            request.Method.Method.ToUpperInvariant(),
            canonicalUri,
            canonicalQuery,
            canonicalHeaders.ToString(),
            signedHeadersStr,
            payloadHash);

        var credentialScope = $"{dateStamp}/{region}/s3/aws4_request";
        var stringToSign = string.Join('\n',
            "AWS4-HMAC-SHA256",
            amzDate,
            credentialScope,
            Sha256Hex(Encoding.UTF8.GetBytes(canonicalRequest)));

        var signingKey = DeriveSigningKey(secretKey, dateStamp, region, "s3");
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(signingKey, Encoding.UTF8.GetBytes(stringToSign)));
        var authorization = $"AWS4-HMAC-SHA256 Credential={accessKey}/{credentialScope}, SignedHeaders={signedHeadersStr}, Signature={signature}";

        request.Headers.TryAddWithoutValidation("Authorization", authorization);
        return authorization;
    }

    /// <summary>
    /// 为指定 S3 对象 URI 生成 AWS SigV4 查询参数预签名 URL（载荷固定为 <c>UNSIGNED-PAYLOAD</c>）。
    /// </summary>
    public static string CreatePresignedUrl(
        HttpMethod method,
        Uri uri,
        string accessKey,
        string secretKey,
        string region,
        string? sessionToken,
        TimeSpan expires,
        DateTimeOffset utcNow,
        IReadOnlyDictionary<string, string>? extraQueryParams = null,
        IReadOnlyDictionary<string, string>? extraSignedHeaders = null)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(uri);

        var expirySeconds = (long)Math.Floor(expires.TotalSeconds);
        if (expirySeconds < 1 || expirySeconds > S3StorageOptions.MaxPresignExpirySeconds)
        {
            throw new ArgumentOutOfRangeException(
                nameof(expires),
                expires,
                $"预签名有效期必须在 1 秒到 {S3StorageOptions.MaxPresignExpirySeconds} 秒（7 天）之间。");
        }

        var utc = utcNow.ToUniversalTime();
        var amzDate = utc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var dateStamp = utc.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var credentialScope = $"{dateStamp}/{region}/s3/aws4_request";

        var signedHeaderMap = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = FormatHostHeader(uri),
        };
        if (extraSignedHeaders is not null)
        {
            foreach (var kv in extraSignedHeaders)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key))
                    signedHeaderMap[kv.Key.Trim().ToLowerInvariant()] = CollapseWhitespace(kv.Value);
            }
        }

        var canonicalHeaders = new StringBuilder();
        var signedHeaders = new StringBuilder();
        var firstHeader = true;
        foreach (var kv in signedHeaderMap)
        {
            canonicalHeaders.Append(kv.Key).Append(':').Append(kv.Value).Append('\n');
            if (!firstHeader) signedHeaders.Append(';');
            signedHeaders.Append(kv.Key);
            firstHeader = false;
        }
        var signedHeadersStr = signedHeaders.ToString();

        var queryPairs = ParseRawQueryPairs(uri.Query);
        queryPairs.Add(("X-Amz-Algorithm", "AWS4-HMAC-SHA256"));
        queryPairs.Add(("X-Amz-Credential", $"{accessKey}/{credentialScope}"));
        queryPairs.Add(("X-Amz-Date", amzDate));
        queryPairs.Add(("X-Amz-Expires", expirySeconds.ToString(CultureInfo.InvariantCulture)));
        queryPairs.Add(("X-Amz-SignedHeaders", signedHeadersStr));
        if (!string.IsNullOrEmpty(sessionToken))
            queryPairs.Add(("X-Amz-Security-Token", sessionToken));

        if (extraQueryParams is not null)
        {
            foreach (var kv in extraQueryParams)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key))
                    queryPairs.Add((kv.Key, kv.Value));
            }
        }

        var canonicalQuery = FormatSortedQuery(queryPairs);
        var canonicalUri = BuildCanonicalUri(uri);

        var canonicalRequest = string.Join('\n',
            method.Method.ToUpperInvariant(),
            canonicalUri,
            canonicalQuery,
            canonicalHeaders.ToString(),
            signedHeadersStr,
            UnsignedPayload);

        var stringToSign = string.Join('\n',
            "AWS4-HMAC-SHA256",
            amzDate,
            credentialScope,
            Sha256Hex(Encoding.UTF8.GetBytes(canonicalRequest)));

        var signingKey = DeriveSigningKey(secretKey, dateStamp, region, "s3");
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(signingKey, Encoding.UTF8.GetBytes(stringToSign)));

        var builder = new UriBuilder(uri)
        {
            Query = $"{canonicalQuery}&X-Amz-Signature={signature}",
            Fragment = null,
        };
        return builder.Uri.AbsoluteUri;
    }

    private static string BuildCanonicalUri(Uri uri)
    {
        var rawPath = uri.AbsolutePath;
        if (string.IsNullOrEmpty(rawPath) || rawPath == "/") return "/";
        // AbsolutePath 可能已带百分比编码，先解再按 AWS SigV4 逐段编码以统一大小写与特殊字符
        var decoded = Uri.UnescapeDataString(rawPath);
        var encoded = UriEncode(decoded, encodeSlash: false);
        return encoded.StartsWith('/') ? encoded : "/" + encoded;
    }

    private static string BuildCanonicalQueryString(string rawQuery)
    {
        var pairs = ParseRawQueryPairs(rawQuery);
        return pairs.Count == 0 ? string.Empty : FormatSortedQuery(pairs);
    }

    private static List<(string Key, string Value)> ParseRawQueryPairs(string rawQuery)
    {
        var list = new List<(string Key, string Value)>();
        var trimmed = rawQuery.TrimStart('?');
        if (string.IsNullOrEmpty(trimmed)) return list;

        foreach (var part in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            var rawKey = eq >= 0 ? part[..eq] : part;
            var rawVal = eq >= 0 ? part[(eq + 1)..] : string.Empty;
            list.Add((Uri.UnescapeDataString(rawKey), Uri.UnescapeDataString(rawVal)));
        }
        return list;
    }

    private static string FormatSortedQuery(IEnumerable<(string Key, string Value)> pairs)
    {
        return string.Join('&', pairs
            .Select(p => (Key: UriEncode(p.Key, encodeSlash: true), Value: UriEncode(p.Value, encodeSlash: true)))
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .ThenBy(p => p.Value, StringComparer.Ordinal)
            .Select(p => $"{p.Key}={p.Value}"));
    }

    private static string FormatHostHeader(Uri uri) =>
        uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port.ToString(CultureInfo.InvariantCulture)}";

    private static string NormalizeHeaderValue(IEnumerable<string> values) =>
        string.Join(',', values.Select(CollapseWhitespace));

    private static string CollapseWhitespace(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length == 0) return string.Empty;
        var sb = new StringBuilder(trimmed.Length);
        var prevSpace = false;
        foreach (var ch in trimmed)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!prevSpace) sb.Append(' ');
                prevSpace = true;
            }
            else
            {
                sb.Append(ch);
                prevSpace = false;
            }
        }
        return sb.ToString();
    }

    private static byte[] DeriveSigningKey(string secretKey, string dateStamp, string region, string service)
    {
        var kSecret = Encoding.UTF8.GetBytes("AWS4" + secretKey);
        var kDate = HMACSHA256.HashData(kSecret, Encoding.UTF8.GetBytes(dateStamp));
        var kRegion = HMACSHA256.HashData(kDate, Encoding.UTF8.GetBytes(region));
        var kService = HMACSHA256.HashData(kRegion, Encoding.UTF8.GetBytes(service));
        return HMACSHA256.HashData(kService, Encoding.UTF8.GetBytes("aws4_request"));
    }
}
