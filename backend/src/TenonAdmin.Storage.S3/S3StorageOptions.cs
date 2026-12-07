namespace TenonAdmin.Storage.S3;

/// <summary>
/// S3 兼容对象存储配置（对应 <c>TenonAdmin:Upload:S3</c> 节），兼容 AWS S3、阿里云 OSS、腾讯云 COS、
/// 华为云 OBS、Cloudflare R2 与私有化 MinIO。
/// </summary>
public class S3StorageOptions
{
    /// <summary>单分片最小允许字节数（S3 协议下除最后一片外每片至少 5 MiB）。</summary>
    public const int MinMultipartPartSizeBytes = 5 * 1024 * 1024;

    /// <summary>预签名 URL 最长有效秒数（SigV4 规范上限 7 天）。</summary>
    public const int MaxPresignExpirySeconds = 7 * 24 * 60 * 60;

    /// <summary>服务端点 URL（必须为 http:// 或 https://，如 https://oss-cn-hangzhou.aliyuncs.com 或 http://127.0.0.1:9000）。</summary>
    public string Endpoint { get; set; } = string.Empty;

    /// <summary>存储桶名称（禁止空白、路径分隔符与越界段）。</summary>
    public string Bucket { get; set; } = string.Empty;

    /// <summary>签名区域（默认 us-east-1；国内云按控制台桶地域填写，如 oss-cn-hangzhou、ap-shanghai）。</summary>
    public string Region { get; set; } = "us-east-1";

    /// <summary>访问密钥 ID（AccessKeyId / SecretId）。</summary>
    public string AccessKey { get; set; } = string.Empty;

    /// <summary>访问密钥 Secret（AccessKeySecret / SecretKey）。</summary>
    public string SecretKey { get; set; } = string.Empty;

    /// <summary>可选 STS 临时安全令牌（启用临时凭证时写入 x-amz-security-token）。</summary>
    public string? SessionToken { get; set; }

    /// <summary>可选对象键前缀（如 "tenon-prod/files"），拼接在所有对象相对路径之前。</summary>
    public string KeyPrefix { get; set; } = string.Empty;

    /// <summary>
    /// 是否使用 Path-Style 寻址：<c>true</c> 为 <c>endpoint/bucket/key</c>（MinIO / 私有化部署常用）；
    /// <c>false</c> 为 Virtual-Hosted-Style <c>bucket.endpoint/key</c>（阿里云 OSS / 腾讯云 COS / 华为云 OBS 等公有云要求）。
    /// </summary>
    public bool ForcePathStyle { get; set; } = true;

    /// <summary>
    /// 可选公网 / CDN 签名端点。配置后内部上传/下载仍走内网 <see cref="Endpoint"/>，
    /// 仅 <see cref="IS3FilePresigner"/> 签发预签名直链时使用本端点（避免把内网地址暴露给浏览器）。
    /// </summary>
    public string? PublicEndpoint { get; set; }

    /// <summary>自动切换 S3 分片上传的文件大小阈值（字节，默认 8 MiB，不得小于 <see cref="MultipartPartSizeBytes"/>）。</summary>
    public long MultipartThresholdBytes { get; set; } = 8 * 1024 * 1024;

    /// <summary>分片上传每片大小（字节，默认 8 MiB，按 S3 规范须大于等于 5 MiB）。</summary>
    public int MultipartPartSizeBytes { get; set; } = 8 * 1024 * 1024;

    /// <summary>
    /// 上传请求是否计算完整载荷 SHA-256（<c>true</c> 精确签名；<c>false</c> 发送 <c>UNSIGNED-PAYLOAD</c>，部分内网网关可省一次哈希计算）。
    /// </summary>
    public bool SignPayloadSha256 { get; set; } = true;

    /// <summary>单次 S3 HTTP 请求超时时间（秒，默认 120）。</summary>
    public int RequestTimeoutSeconds { get; set; } = 120;

    /// <summary>预签名 URL 未传有效期时的默认过期秒数（默认 900 秒 / 15 分钟，范围 1..604800）。</summary>
    public int DefaultPresignExpirySeconds { get; set; } = 900;

    /// <summary>校验配置完整性；缺失或越界时在启动装配阶段 fail-fast 抛出 <see cref="InvalidOperationException"/>。</summary>
    public void Validate()
    {
        ValidateEndpoint(Endpoint, "Endpoint", required: true);
        if (!string.IsNullOrWhiteSpace(PublicEndpoint))
            ValidateEndpoint(PublicEndpoint!, "PublicEndpoint", required: false);

        if (string.IsNullOrWhiteSpace(Bucket) || Bucket.Trim() != Bucket ||
            Bucket is "." or ".." || Bucket.Contains("..") ||
            Bucket.IndexOfAny(['/', '\\', ':', ' ', '\t']) >= 0 ||
            Bucket.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
        {
            throw new InvalidOperationException("启用 S3 存储需提供合法的 Bucket 名称（不能含空白、分隔符或控制字符）。");
        }

        if (string.IsNullOrWhiteSpace(Region))
            throw new InvalidOperationException("启用 S3 存储需配置 Region（例如 us-east-1 或 oss-cn-hangzhou）。");

        if (string.IsNullOrWhiteSpace(AccessKey))
            throw new InvalidOperationException("启用 S3 存储需配置 AccessKey。");

        if (string.IsNullOrWhiteSpace(SecretKey))
            throw new InvalidOperationException("启用 S3 存储需配置 SecretKey。");

        if (!string.IsNullOrEmpty(KeyPrefix))
            S3ObjectKey.NormalizePrefix(KeyPrefix);

        if (MultipartPartSizeBytes < MinMultipartPartSizeBytes)
            throw new InvalidOperationException($"MultipartPartSizeBytes 至少须为 {MinMultipartPartSizeBytes} 字节（5 MiB）。");

        if (MultipartThresholdBytes < MultipartPartSizeBytes)
            throw new InvalidOperationException("MultipartThresholdBytes 不能小于 MultipartPartSizeBytes。");

        if (RequestTimeoutSeconds <= 0)
            throw new InvalidOperationException("RequestTimeoutSeconds 必须大于 0。");

        if (DefaultPresignExpirySeconds < 1 || DefaultPresignExpirySeconds > MaxPresignExpirySeconds)
            throw new InvalidOperationException($"DefaultPresignExpirySeconds 必须在 1 到 {MaxPresignExpirySeconds} 秒之间。");
    }

    private static void ValidateEndpoint(string endpoint, string fieldName, bool required)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            if (required) throw new InvalidOperationException("启用 S3 存储需配置有效的 Endpoint URL。");
            return;
        }

        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrEmpty(uri.Host) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new InvalidOperationException($"{fieldName} 必须是合法的 http/https 绝对 URL，且不能包含凭据、查询参数或片段：{endpoint}");
        }
    }
}
