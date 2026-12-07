# Object Storage (S3 / OSS / MinIO)

The default `LocalFileStorage` writes uploaded files to local disk, which works well on a single instance. When you scale out across replicas or want cloud object storage, installing `TenonAdmin.Storage.S3` moves uploads, streaming reads, and retention cleanup to any S3-compatible bucket without changing your controllers or database schema. The package is built purely on BCL `HttpClient` and AWS Signature V4 with zero third-party cloud SDK dependencies.

## Installation & Setup

Install the NuGet package:

```bash
dotnet add package TenonAdmin.Storage.S3
```

Register `AddTenonAdminS3Storage()` in `Program.cs` **before** calling `AddTenonAdmin()`:

```csharp
builder.Services.AddTenonAdminS3Storage(builder.Configuration); // must come before AddTenonAdmin()
builder.Services.AddTenonAdmin(builder.Configuration);
```

`AddTenonAdminS3Storage(IConfiguration)` inspects `TenonAdmin:Upload:Provider`:

- When set to `S3` (case-insensitive), it binds `TenonAdmin:Upload:S3` and registers `S3FileStorage` as both `IFileStorage` and `IS3FilePresigner`.
- For any other value or when omitted, it is a no-op and keeps the built-in `LocalFileStorage`.

If you configure storage in code without relying on the `Provider` switch, use the delegate or options-instance overloads—both enable S3 storage unconditionally:

```csharp
builder.Services.AddTenonAdminS3Storage(options =>
{
    options.Endpoint = "http://127.0.0.1:9000";
    options.Bucket = "tenon-files";
    options.AccessKey = "minioadmin";
    options.SecretKey = "minioadmin";
});
```

Services are registered with `TryAddSingleton`. If you register your own `IFileStorage` implementation before `AddTenonAdminS3Storage()`, the container keeps yours.

## Configuration Reference

Enable S3 storage and provide the endpoint and bucket settings in `appsettings.json`:

```json
{
  "TenonAdmin": {
    "Upload": {
      "Provider": "S3",
      "S3": {
        "Endpoint": "https://oss-cn-hangzhou.aliyuncs.com",
        "Bucket": "my-tenon-bucket",
        "Region": "oss-cn-hangzhou",
        "ForcePathStyle": false,
        "KeyPrefix": "prod/files",
        "PublicEndpoint": "https://cdn.example.com"
      }
    }
  }
}
```

Inject credentials via environment variables rather than committing them. `Validate()` runs fail-fast at startup and throws `InvalidOperationException` if `Endpoint`, `Bucket`, `Region`, `AccessKey`, or `SecretKey` is missing or malformed:

```bash
TenonAdmin__Upload__S3__AccessKey='your-access-key'
TenonAdmin__Upload__S3__SecretKey='your-secret-key'
```

All available options under `TenonAdmin:Upload:S3`:

| Key (`TenonAdmin:Upload:S3:`) | Default | Description |
| --- | --- | --- |
| `Endpoint` | Empty (required) | S3 service endpoint URL (`http://` or `https://`, without credentials, query strings, or fragments) |
| `Bucket` | Empty (required) | Target bucket name; whitespace, path separators, and control characters are rejected |
| `Region` | `us-east-1` | Signing region; set this to your bucket region on public clouds (for example `oss-cn-hangzhou` or `ap-shanghai`) |
| `AccessKey` | Empty (required) | Access key ID (`AccessKeyId` / `SecretId`) |
| `SecretKey` | Empty (required) | Secret access key (`AccessKeySecret` / `SecretKey`) |
| `SessionToken` | `null` | Optional STS temporary security token written as `x-amz-security-token` |
| `KeyPrefix` | Empty | Optional object key prefix (for example `tenant-a/files`), normalized and prepended to all relative paths |
| `ForcePathStyle` | `true` | `true` uses `endpoint/bucket/key` path addressing; `false` uses `bucket.endpoint/key` virtual-hosted addressing |
| `PublicEndpoint` | `null` | Optional public or CDN endpoint; internal reads/writes still use `Endpoint` while presigned URLs sign against this URL |
| `MultipartThresholdBytes` | `8388608` (8 MiB) | Byte threshold to switch from single-part PUT to multipart upload; cannot be less than `MultipartPartSizeBytes` |
| `MultipartPartSizeBytes` | `8388608` (8 MiB) | Size per multipart upload chunk in bytes; S3 requires at least 5 MiB (`5242880` bytes) |
| `SignPayloadSha256` | `true` | Whether to hash the payload with SHA-256; `false` sends `UNSIGNED-PAYLOAD` to skip double hashing on trusted gateways |
| `RequestTimeoutSeconds` | `120` | HTTP timeout per S3 request in seconds; must be greater than `0` |
| `DefaultPresignExpirySeconds` | `900` (15 minutes) | Default TTL for presigned URLs when no `expires` duration is passed, in the range `1..604800` (up to 7 days) |

### Provider-Specific Settings

Addressing styles and region identifiers vary across cloud vendors and self-hosted gateways:

| Provider | `ForcePathStyle` | Sample `Region` | Sample `Endpoint` |
| --- | --- | --- | --- |
| MinIO (self-hosted) | `true` | `us-east-1` | `http://minio:9000` |
| AWS S3 | `false` or `true` | `ap-southeast-1` | `https://s3.ap-southeast-1.amazonaws.com` |
| Alibaba Cloud OSS (S3 API) | `false` | `oss-cn-hangzhou` | `https://oss-cn-hangzhou.aliyuncs.com` |
| Tencent Cloud COS (S3 API) | `false` | `ap-guangzhou` | `https://cos.ap-guangzhou.myqcloud.com` |
| Huawei Cloud OBS (S3 API) | `false` | `cn-north-4` | `https://obs.cn-north-4.myhuaweicloud.com` |
| Cloudflare R2 | `true` | `auto` | `https://<accountid>.r2.cloudflarestorage.com` |

## Presigned URLs & Extension Points

The kernel `IFileStorage` interface stays completely vendor-neutral and does not expose presigning methods. Business endpoints that need direct browser uploads or temporary download links can inject `IS3FilePresigner`, implemented by `S3FileStorage`.

### Generating Presigned URLs with IS3FilePresigner

```csharp
public class AttachmentController(IS3FilePresigner presigner) : ControllerBase
{
    public IActionResult GetDownloadLink(string storagePath, string fileName)
    {
        var url = presigner.CreateDownloadUrl(
            storagePath,
            expires: TimeSpan.FromMinutes(10),
            downloadFileName: fileName,
            contentType: "application/pdf");
        return Ok(new { url });
    }

    public IActionResult GetUploadLink(string relativePath)
    {
        var uploadUrl = presigner.CreateUploadUrl(
            relativePath,
            expires: TimeSpan.FromMinutes(5),
            contentType: "image/png");
        return Ok(new { uploadUrl });
    }
}
```

Keep two details in mind when issuing presigned links:

- When `PublicEndpoint` is configured, both `CreateDownloadUrl` and `CreateUploadUrl` sign against `PublicEndpoint` so internal endpoints stay hidden from browsers.
- If you pass `contentType` to `CreateUploadUrl`, the client's `PUT` request must send the exact same `Content-Type` header or the S3 endpoint will reject the signature.

### Overriding Behavior & Customizing HttpClient

`S3FileStorage` marks `SaveAsync`, `OpenReadAsync`, `DeleteAsync`, `CreateDownloadUrl`, `CreateUploadUrl`, `BuildObjectUri`, `InferContentType`, and `SendSignedAsync` as `virtual`. To add telemetry, extra headers, or custom MIME mappings, subclass `S3FileStorage` and register your subclass before `AddTenonAdmin()`.

Outbound S3 requests go through a named client identified by `S3StorageSetup.HttpClientName` (`"TenonAdmin.Storage.S3"`), so you can attach proxies, custom certificates, or resilience handlers directly:

```csharp
builder.Services.AddTenonAdminS3Storage(builder.Configuration);
builder.Services.AddHttpClient(S3StorageSetup.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        // For example, trust an internal MinIO self-signed certificate in development
    });
builder.Services.AddTenonAdmin(builder.Configuration);
```

## Upload Behavior & Production Notes

`S3FileStorage.SaveAsync` validates relative paths against traversal and illegal characters first, then picks the upload path based on stream capabilities and payload size:

- **Automatic multipart upload and abort cleanup**: small payloads use a single `PUT`; payloads at or above `MultipartThresholdBytes` automatically run a three-step S3 Multipart Upload. For non-seekable streams (such as HTTP request streams), it buffers `MultipartPartSizeBytes` chunks up to `MultipartThresholdBytes`, falling back to a single `PUT` if EOF arrives below the threshold. If any part upload fails, it sends `AbortMultipartUpload` to clean up remote parts and also parses HTTP `200` `<Error>` XML bodies into `S3StorageException`.
- **Streaming reads and GC cleanup**: `OpenReadAsync` uses `ResponseHeadersRead` and ties the lifetime of the underlying `HttpResponseMessage` to the returned stream, returning `null` on `404`. `DeleteAsync` treats `404` as success so the kernel `FileGcService` can purge expired soft-deleted files from S3 automatically.

::: warning Shared ChunkStorage Is Still Required for Chunked Uploads Across Replicas
`S3FileStorage` stores finalized objects in S3, but the kernel's `chunked` upload controller stages incoming chunks in `ChunkStorage` before merging them. When running multiple replicas with chunked uploads enabled, either mount shared writable storage for `ChunkStorage` or enable sticky sessions for upload routes; see [Docker & Multi-Replica Scaling](/guide/deployment/docker).
:::
