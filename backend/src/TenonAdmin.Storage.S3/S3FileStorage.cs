using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using TenonAdmin.Core;

namespace TenonAdmin.Storage.S3;

/// <summary>
/// <see cref="IFileStorage"/> 与 <see cref="IS3FilePresigner"/> 的 S3 兼容协议实现（纯 BCL <see cref="HttpClient"/> + AWS SigV4）。
/// <para>支持单文件 PUT 与大文件自动切换 Multipart Upload（含失败 Abort 清理），下载保持流式读取不把大对象整块读进内存；
/// 关键步骤均为 <c>virtual</c>，消费方可通过前置注册或子类覆写定制寻址、内容类型推断或请求管线。</para>
/// </summary>
public class S3FileStorage : IFileStorage, IS3FilePresigner
{
    private readonly S3StorageOptions _options;
    private readonly HttpClient _httpClient;
    private readonly ILogger<S3FileStorage> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly Uri _endpointUri;
    private readonly Uri _publicEndpointUri;
    private readonly string _normalizedPrefix;

    /// <summary>DI 主构造函数：经命名 <see cref="IHttpClientFactory"/> 取客户端。</summary>
    public S3FileStorage(
        S3StorageOptions options,
        IHttpClientFactory httpClientFactory,
        ILogger<S3FileStorage> logger,
        TimeProvider? timeProvider = null)
        : this(
            options,
            (httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory))).CreateClient(S3StorageSetup.HttpClientName),
            logger,
            timeProvider)
    {
    }

    /// <summary>可测试构造函数：允许测试直接传入配置好的 <see cref="HttpClient"/>。</summary>
    public S3FileStorage(
        S3StorageOptions options,
        HttpClient httpClient,
        ILogger<S3FileStorage> logger,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        _options = options;
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _endpointUri = new Uri(options.Endpoint, UriKind.Absolute);
        _publicEndpointUri = string.IsNullOrWhiteSpace(options.PublicEndpoint)
            ? _endpointUri
            : new Uri(options.PublicEndpoint, UriKind.Absolute);
        _normalizedPrefix = S3ObjectKey.NormalizePrefix(options.KeyPrefix);
    }

    /// <summary>当前生效的配置实例（供子类访问）。</summary>
    protected S3StorageOptions Options => _options;

    /// <summary>单次直传与分片上传切换阈值（字节），子类或测试可覆写。</summary>
    protected virtual long EffectiveMultipartThresholdBytes => _options.MultipartThresholdBytes;

    /// <summary>分片上传单片大小（字节），子类或测试可覆写。</summary>
    protected virtual int EffectivePartSizeBytes => _options.MultipartPartSizeBytes;

    /// <inheritdoc />
    public virtual async Task<string> SaveAsync(Stream content, string relativePath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var normalized = S3ObjectKey.NormalizeRelativePath(relativePath);
        var objectKey = S3ObjectKey.Combine(_normalizedPrefix, normalized);
        var threshold = EffectiveMultipartThresholdBytes;
        var partSize = EffectivePartSizeBytes;
        var contentType = InferContentType(normalized);

        if (content.CanSeek)
        {
            var remaining = content.Length - content.Position;
            if (remaining < threshold)
            {
                var bytes = remaining <= 0 ? [] : new byte[(int)remaining];
                if (bytes.Length > 0)
                {
                    var read = await ReadAtMostAsync(content, bytes, cancellationToken);
                    if (read < bytes.Length) bytes = bytes[..read];
                }
                await PutSingleObjectAsync(objectKey, bytes, contentType, cancellationToken);
                return normalized;
            }

            await UploadMultipartAsync(objectKey, content, partSize, contentType, initialParts: null, cancellationToken);
            return normalized;
        }

        // 不可 Seek 流（如 HTTP 请求流或管道）：按分片大小预读直至 EOF 或达到阈值，未达阈值走单次 PUT，达到阈值转分片上传
        var initialParts = new List<ReadOnlyMemory<byte>>();
        long totalRead = 0;
        while (totalRead < threshold)
        {
            var buffer = new byte[partSize];
            var read = await ReadAtMostAsync(content, buffer, cancellationToken);
            if (read == 0) break;

            initialParts.Add(buffer.AsMemory(0, read));
            totalRead += read;
            if (read < partSize) break;
        }

        if (totalRead < threshold)
        {
            var singlePayload = CombineInitialParts(initialParts, (int)totalRead);
            await PutSingleObjectAsync(objectKey, singlePayload, contentType, cancellationToken);
            return normalized;
        }

        await UploadMultipartAsync(objectKey, content, partSize, contentType, initialParts, cancellationToken);
        return normalized;
    }

    /// <inheritdoc />
    public virtual async Task<Stream?> OpenReadAsync(string relativePath, CancellationToken cancellationToken = default)
    {
        var normalized = S3ObjectKey.NormalizeRelativePath(relativePath);
        var objectKey = S3ObjectKey.Combine(_normalizedPrefix, normalized);

        var response = await SendSignedAsync(
            HttpMethod.Get,
            objectKey,
            query: null,
            content: null,
            payloadHash: AwsSigV4Signer.EmptyPayloadSha256,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            response.Dispose();
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            using (response)
            {
                throw await CreateExceptionAsync(response, $"读取 S3 对象失败：{normalized}", cancellationToken);
            }
        }

        try
        {
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return new ResponseOwnedStream(stream, response);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public virtual async Task DeleteAsync(string relativePath, CancellationToken cancellationToken = default)
    {
        var normalized = S3ObjectKey.NormalizeRelativePath(relativePath);
        var objectKey = S3ObjectKey.Combine(_normalizedPrefix, normalized);

        using var response = await SendSignedAsync(
            HttpMethod.Delete,
            objectKey,
            query: null,
            content: null,
            payloadHash: AwsSigV4Signer.EmptyPayloadSha256,
            HttpCompletionOption.ResponseContentRead,
            cancellationToken);

        if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotFound)
            return;

        throw await CreateExceptionAsync(response, $"删除 S3 对象失败：{normalized}", cancellationToken);
    }

    /// <inheritdoc />
    public virtual string CreateDownloadUrl(string relativePath, TimeSpan? expires = null, string? downloadFileName = null, string? contentType = null)
    {
        var normalized = S3ObjectKey.NormalizeRelativePath(relativePath);
        var objectKey = S3ObjectKey.Combine(_normalizedPrefix, normalized);
        var ttl = expires ?? TimeSpan.FromSeconds(_options.DefaultPresignExpirySeconds);

        Dictionary<string, string>? queryParams = null;
        if (!string.IsNullOrWhiteSpace(downloadFileName) || !string.IsNullOrWhiteSpace(contentType))
        {
            queryParams = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!string.IsNullOrWhiteSpace(downloadFileName))
                queryParams["response-content-disposition"] = BuildContentDisposition(downloadFileName!);
            if (!string.IsNullOrWhiteSpace(contentType))
                queryParams["response-content-type"] = SanitizeHeaderToken(contentType!);
        }

        var uri = BuildObjectUri(objectKey, query: null, usePublicEndpoint: true);
        return AwsSigV4Signer.CreatePresignedUrl(
            HttpMethod.Get,
            uri,
            _options.AccessKey,
            _options.SecretKey,
            _options.Region,
            _options.SessionToken,
            ttl,
            _timeProvider.GetUtcNow(),
            queryParams);
    }

    /// <inheritdoc />
    public virtual string CreateUploadUrl(string relativePath, TimeSpan? expires = null, string? contentType = null)
    {
        var normalized = S3ObjectKey.NormalizeRelativePath(relativePath);
        var objectKey = S3ObjectKey.Combine(_normalizedPrefix, normalized);
        var ttl = expires ?? TimeSpan.FromSeconds(_options.DefaultPresignExpirySeconds);

        IReadOnlyDictionary<string, string>? signedHeaders = null;
        if (!string.IsNullOrWhiteSpace(contentType))
        {
            signedHeaders = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["content-type"] = SanitizeHeaderToken(contentType!),
            };
        }

        var uri = BuildObjectUri(objectKey, query: null, usePublicEndpoint: true);
        return AwsSigV4Signer.CreatePresignedUrl(
            HttpMethod.Put,
            uri,
            _options.AccessKey,
            _options.SecretKey,
            _options.Region,
            _options.SessionToken,
            ttl,
            _timeProvider.GetUtcNow(),
            extraSignedHeaders: signedHeaders);
    }

    /// <summary>
    /// 按 <see cref="S3StorageOptions.ForcePathStyle"/> 与可选 <paramref name="usePublicEndpoint"/> 构造目标对象 URI。
    /// </summary>
    protected virtual Uri BuildObjectUri(string objectKey, string? query = null, bool usePublicEndpoint = false)
    {
        var baseUri = usePublicEndpoint ? _publicEndpointUri : _endpointUri;
        var basePath = baseUri.AbsolutePath.Trim('/');
        var encodedBucket = AwsSigV4Signer.UriEncode(_options.Bucket, encodeSlash: true);
        var encodedKey = AwsSigV4Signer.UriEncode(objectKey, encodeSlash: false);

        var pathParts = new List<string>(3);
        if (!string.IsNullOrEmpty(basePath)) pathParts.Add(basePath);
        if (_options.ForcePathStyle) pathParts.Add(encodedBucket);
        pathParts.Add(encodedKey);

        var host = _options.ForcePathStyle ? baseUri.Host : $"{_options.Bucket}.{baseUri.Host}";
        var builder = new UriBuilder(baseUri.Scheme, host, baseUri.IsDefaultPort ? -1 : baseUri.Port)
        {
            Path = "/" + string.Join('/', pathParts),
            Query = query?.TrimStart('?') ?? string.Empty,
        };
        return builder.Uri;
    }

    /// <summary>按扩展名推断上传对象的内容类型，不在已知表中一律返回 <c>application/octet-stream</c>。</summary>
    protected virtual string InferContentType(string relativePath)
    {
        var ext = Path.GetExtension(relativePath).ToLowerInvariant();
        return KnownMimeTypes.TryGetValue(ext, out var mime) ? mime : "application/octet-stream";
    }

    /// <summary>签名并发送一次 S3 HTTP 请求；子类可覆写注入监控埋点、重试或自定义头。</summary>
    protected virtual Task<HttpResponseMessage> SendSignedAsync(
        HttpMethod method,
        string objectKey,
        string? query,
        HttpContent? content,
        string payloadHash,
        HttpCompletionOption completionOption,
        CancellationToken cancellationToken)
    {
        var uri = BuildObjectUri(objectKey, query, usePublicEndpoint: false);
        var request = new HttpRequestMessage(method, uri) { Content = content };
        AwsSigV4Signer.SignRequest(
            request,
            _options.AccessKey,
            _options.SecretKey,
            _options.Region,
            _options.SessionToken,
            payloadHash,
            _timeProvider.GetUtcNow());

        return SendRequestCoreAsync(request, completionOption, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendRequestCoreAsync(
        HttpRequestMessage request,
        HttpCompletionOption completionOption,
        CancellationToken cancellationToken)
    {
        using (request)
        {
            return await _httpClient.SendAsync(request, completionOption, cancellationToken);
        }
    }

    private async Task PutSingleObjectAsync(string objectKey, byte[] data, string contentType, CancellationToken cancellationToken)
    {
        var payloadHash = _options.SignPayloadSha256
            ? AwsSigV4Signer.Sha256Hex(data)
            : AwsSigV4Signer.UnsignedPayload;

        using var content = new ByteArrayContent(data);
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);

        using var response = await SendSignedAsync(
            HttpMethod.Put,
            objectKey,
            query: null,
            content,
            payloadHash,
            HttpCompletionOption.ResponseContentRead,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
            throw await CreateExceptionAsync(response, $"单文件上传 S3 对象失败：{objectKey}", cancellationToken);
    }

    private async Task UploadMultipartAsync(
        string objectKey,
        Stream remainingStream,
        int partSize,
        string contentType,
        IReadOnlyList<ReadOnlyMemory<byte>>? initialParts,
        CancellationToken cancellationToken)
    {
        var uploadId = await InitiateMultipartAsync(objectKey, contentType, cancellationToken);
        var encodedUploadId = AwsSigV4Signer.UriEncode(uploadId, encodeSlash: true);
        var completedParts = new List<(int PartNumber, string ETag)>();

        try
        {
            var partNumber = 1;
            if (initialParts is not null)
            {
                foreach (var slice in initialParts)
                {
                    if (slice.Length == 0) continue;
                    var eTag = await UploadPartAsync(objectKey, encodedUploadId, partNumber, slice.ToArray(), cancellationToken);
                    completedParts.Add((partNumber++, eTag));
                }
            }

            var buffer = new byte[partSize];
            while (true)
            {
                var read = await ReadAtMostAsync(remainingStream, buffer, cancellationToken);
                if (read == 0) break;

                var chunk = read == buffer.Length ? (byte[])buffer.Clone() : buffer[..read];
                var eTag = await UploadPartAsync(objectKey, encodedUploadId, partNumber, chunk, cancellationToken);
                completedParts.Add((partNumber++, eTag));
            }

            if (completedParts.Count == 0)
            {
                // 防御空流走入分片路径（例如底层 stream.Length 虚报）
                await AbortMultipartQuietlyAsync(objectKey, encodedUploadId);
                await PutSingleObjectAsync(objectKey, [], contentType, cancellationToken);
                return;
            }

            await CompleteMultipartAsync(objectKey, encodedUploadId, completedParts, cancellationToken);
        }
        catch
        {
            await AbortMultipartQuietlyAsync(objectKey, encodedUploadId);
            throw;
        }
    }

    private async Task<string> InitiateMultipartAsync(string objectKey, string contentType, CancellationToken cancellationToken)
    {
        using var emptyContent = new ByteArrayContent([]);
        emptyContent.Headers.ContentType = new MediaTypeHeaderValue(contentType);

        using var response = await SendSignedAsync(
            HttpMethod.Post,
            objectKey,
            query: "uploads=",
            emptyContent,
            AwsSigV4Signer.EmptyPayloadSha256,
            HttpCompletionOption.ResponseContentRead,
            cancellationToken);

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw CreateException(response, body, $"初始化 S3 分片上传失败：{objectKey}");

        var doc = XDocument.Parse(body);
        var uploadId = doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "UploadId")?.Value;
        if (string.IsNullOrWhiteSpace(uploadId))
            throw new S3StorageException($"S3 初始化分片上传响应缺少 UploadId：{objectKey}", response.StatusCode);

        return uploadId.Trim();
    }

    private async Task<string> UploadPartAsync(
        string objectKey,
        string encodedUploadId,
        int partNumber,
        byte[] chunk,
        CancellationToken cancellationToken)
    {
        var payloadHash = _options.SignPayloadSha256
            ? AwsSigV4Signer.Sha256Hex(chunk)
            : AwsSigV4Signer.UnsignedPayload;

        using var content = new ByteArrayContent(chunk);
        var query = $"partNumber={partNumber.ToString(CultureInfo.InvariantCulture)}&uploadId={encodedUploadId}";

        using var response = await SendSignedAsync(
            HttpMethod.Put,
            objectKey,
            query,
            content,
            payloadHash,
            HttpCompletionOption.ResponseContentRead,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
            throw await CreateExceptionAsync(response, $"上传 S3 分片 #{partNumber} 失败：{objectKey}", cancellationToken);

        var eTag = response.Headers.ETag?.Tag;
        if (string.IsNullOrWhiteSpace(eTag) && response.Headers.TryGetValues("ETag", out var values))
            eTag = values.FirstOrDefault();

        if (string.IsNullOrWhiteSpace(eTag))
            throw new S3StorageException($"上传 S3 分片 #{partNumber} 响应缺少 ETag：{objectKey}", response.StatusCode);

        return eTag.Trim();
    }

    private async Task CompleteMultipartAsync(
        string objectKey,
        string encodedUploadId,
        IReadOnlyList<(int PartNumber, string ETag)> parts,
        CancellationToken cancellationToken)
    {
        var ns = XNamespace.Get("http://s3.amazonaws.com/doc/2006-03-01/");
        var root = new XElement(ns + "CompleteMultipartUpload",
            parts.Select(p => new XElement(ns + "Part",
                new XElement(ns + "PartNumber", p.PartNumber),
                new XElement(ns + "ETag", p.ETag))));
        var xml = new XDocument(root).ToString(SaveOptions.DisableFormatting);
        var bytes = Encoding.UTF8.GetBytes(xml);

        var payloadHash = _options.SignPayloadSha256
            ? AwsSigV4Signer.Sha256Hex(bytes)
            : AwsSigV4Signer.UnsignedPayload;

        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };

        using var response = await SendSignedAsync(
            HttpMethod.Post,
            objectKey,
            query: $"uploadId={encodedUploadId}",
            content,
            payloadHash,
            HttpCompletionOption.ResponseContentRead,
            cancellationToken);

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw CreateException(response, body, $"合并 S3 分片失败：{objectKey}");

        // S3 协议特性：CompleteMultipartUpload 即使返回 HTTP 200，仍可能在 XML 响应体里返回 <Error>
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                var doc = XDocument.Parse(body);
                if (doc.Root?.Name.LocalName == "Error")
                    throw CreateException(response, body, $"合并 S3 分片返回错误体：{objectKey}");
            }
            catch (S3StorageException)
            {
                throw;
            }
            catch
            {
                // 某些轻量兼容实现返回空体或非 XML 成功体，已过 HTTP 2xx 校验直接放行
            }
        }
    }

    private async Task AbortMultipartQuietlyAsync(string objectKey, string encodedUploadId)
    {
        try
        {
            using var response = await SendSignedAsync(
                HttpMethod.Delete,
                objectKey,
                query: $"uploadId={encodedUploadId}",
                content: null,
                payloadHash: AwsSigV4Signer.EmptyPayloadSha256,
                HttpCompletionOption.ResponseContentRead,
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "TenonAdmin S3: 取消失败的分片上传时出错，ObjectKey={ObjectKey}", objectKey);
        }
    }

    private static byte[] CombineInitialParts(List<ReadOnlyMemory<byte>> parts, int totalLength)
    {
        if (totalLength == 0 || parts.Count == 0) return [];
        if (parts.Count == 1) return parts[0].ToArray();

        var combined = new byte[totalLength];
        var offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(combined.AsMemory(offset));
            offset += part.Length;
        }
        return combined;
    }

    private static async Task<int> ReadAtMostAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken);
            if (read == 0) break;
            total += read;
        }
        return total;
    }

    private static async Task<S3StorageException> CreateExceptionAsync(HttpResponseMessage response, string prefix, CancellationToken cancellationToken)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        return CreateException(response, body, prefix);
    }

    private static S3StorageException CreateException(HttpResponseMessage response, string body, string prefix)
    {
        string? code = null;
        string? msg = null;
        string? requestId = response.Headers.TryGetValues("x-amz-request-id", out var reqIds) ? reqIds.FirstOrDefault() : null;

        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                var doc = XDocument.Parse(body);
                code = doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Code")?.Value;
                msg = doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Message")?.Value;
                requestId ??= doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "RequestId")?.Value;
            }
            catch
            {
                // 非 XML 错误体（如反代 502 HTML）忽略解析错误，保留状态码提示
            }
        }

        var detail = $"{prefix}（HTTP {(int)response.StatusCode}" +
                     (string.IsNullOrWhiteSpace(code) ? "" : $", Code={code}") +
                     (string.IsNullOrWhiteSpace(msg) ? "" : $", Message={msg}") + "）";
        return new S3StorageException(detail, response.StatusCode, code, requestId);
    }

    private static string BuildContentDisposition(string fileName)
    {
        var clean = SanitizeHeaderToken(fileName);
        if (string.IsNullOrEmpty(clean)) clean = "download";
        var asciiFallback = new string(clean.Select(c => c is >= ' ' and <= '~' and not '"' and not '\\' ? c : '_').ToArray());
        var encoded = Uri.EscapeDataString(clean);
        return $"attachment; filename=\"{asciiFallback}\"; filename*=UTF-8''{encoded}";
    }

    private static string SanitizeHeaderToken(string value) =>
        value.Replace("\r", string.Empty, StringComparison.Ordinal)
             .Replace("\n", string.Empty, StringComparison.Ordinal)
             .Trim();

    private static readonly Dictionary<string, string> KnownMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".bmp"] = "image/bmp",
        [".ico"] = "image/x-icon",
        [".pdf"] = "application/pdf",
        [".txt"] = "text/plain",
        [".json"] = "application/json",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".zip"] = "application/zip",
    };

    /// <summary>托管底层 HTTP 响应生命周期的流包装器：调用方 Dispose 读取流时一并释放 <see cref="HttpResponseMessage"/>。</summary>
    private sealed class ResponseOwnedStream(Stream inner, HttpResponseMessage response) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                response.Dispose();
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync();
            response.Dispose();
            await base.DisposeAsync();
        }
    }
}
