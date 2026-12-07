# 对象存储（S3 / OSS / MinIO）

默认实现 `LocalFileStorage` 把上传文件写到宿主本地磁盘，适合单机部署。一旦应用转向多副本扩容，或者需要接入云端对象存储，只需安装可选扩展包 `TenonAdmin.Storage.S3`，底层读写与垃圾回收就会无缝切到远端桶，业务控制器和数据库表结构无需修改。整个包基于标准库 `HttpClient` 与 AWS Signature V4 实现，不引入任何第三方云厂商 SDK。

## 安装与启用

通过 NuGet 安装扩展包：

```bash
dotnet add package TenonAdmin.Storage.S3
```

在 `Program.cs` 中调用 `AddTenonAdminS3Storage()`，顺序必须排在 `AddTenonAdmin()` **之前**：

```csharp
builder.Services.AddTenonAdminS3Storage(builder.Configuration); // 必须在 AddTenonAdmin() 之前
builder.Services.AddTenonAdmin(builder.Configuration);
```

`AddTenonAdminS3Storage(IConfiguration)` 会读取配置键 `TenonAdmin:Upload:Provider`：

- 当值为 `S3`（忽略大小写）时，绑定 `TenonAdmin:Upload:S3` 节并注册 `S3FileStorage` 作为 `IFileStorage` 与 `IS3FilePresigner` 的实现。
- 其他值或未配置时直接空操作，保留内核默认的 `LocalFileStorage`。

如果项目通过代码组装配置、不需要看 `Provider` 开关，可以改用委托或实例重载，调用即启用 S3 存储：

```csharp
builder.Services.AddTenonAdminS3Storage(options =>
{
    options.Endpoint = "http://127.0.0.1:9000";
    options.Bucket = "tenon-files";
    options.AccessKey = "minioadmin";
    options.SecretKey = "minioadmin";
});
```

包内部统一使用 `TryAddSingleton` 注册服务。如果你已经在它之前注册了自定义的 `IFileStorage` 实现，容器仍会优先保留消费方自己的实现。

## 配置参考

在 `appsettings.json` 中启用 S3 存储并填写服务端点与凭据：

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

敏感凭据建议通过环境变量注入，启动阶段会执行 `Validate()` 校验。`Endpoint`、`Bucket`、`Region`、`AccessKey` 或 `SecretKey` 缺失或格式非法时，应用会在启动时立即抛出 `InvalidOperationException` 并阻止启动：

```bash
TenonAdmin__Upload__S3__AccessKey='your-access-key'
TenonAdmin__Upload__S3__SecretKey='your-secret-key'
```

全部配置项说明如下：

| 配置键（`TenonAdmin:Upload:S3:`） | 默认值 | 说明 |
| --- | --- | --- |
| `Endpoint` | 空（必填） | 对象存储端点 URL，必须为 `http://` 或 `https://`，不能带凭据、查询参数或片段 |
| `Bucket` | 空（必填） | 目标存储桶名称，禁止包含空白、分隔符或控制字符 |
| `Region` | `us-east-1` | 签名区域。公有云请按存储桶所在地域填写（如 `oss-cn-hangzhou`、`ap-shanghai`） |
| `AccessKey` | 空（必填） | 访问密钥 ID（AccessKeyId / SecretId） |
| `SecretKey` | 空（必填） | 访问密钥 Secret（AccessKeySecret / SecretKey） |
| `SessionToken` | `null` | 可选 STS 临时安全令牌，启用时写入 `x-amz-security-token` 请求头 |
| `KeyPrefix` | 空 | 可选对象键前缀（如 `tenant-a/files`），自动规范化并拼在所有相对路径之前 |
| `ForcePathStyle` | `true` | 为 `true` 时使用 `endpoint/bucket/key` 寻址；为 `false` 时使用 `bucket.endpoint/key` 虚拟托管寻址 |
| `PublicEndpoint` | `null` | 可选公网或 CDN 端点。设置后内部上传与下载仍走内网 `Endpoint`，仅预签名直链改用该域名 |
| `MultipartThresholdBytes` | `8388608`（8 MiB） | 自动切换 S3 分片上传的大小阈值（字节），不得小于 `MultipartPartSizeBytes` |
| `MultipartPartSizeBytes` | `8388608`（8 MiB） | 分片上传单片大小（字节），按 S3 协议至少为 5 MiB（`5242880` 字节） |
| `SignPayloadSha256` | `true` | 是否计算请求体 SHA-256。设为 `false` 会改为发送 `UNSIGNED-PAYLOAD`，部分内网网关可省一次哈希计算 |
| `RequestTimeoutSeconds` | `120` | 单次 S3 HTTP 请求超时时间（秒），必须大于 `0` |
| `DefaultPresignExpirySeconds` | `900`（15 分钟） | 调用预签名方法未传过期时间时的默认有效期，范围 `1..604800`（最长 7 天） |

### 常见对象存储配置差异

不同云厂商或自建网关对寻址方式和区域标识要求不同，上线前核对下表即可：

| 存储服务 | `ForcePathStyle` | `Region` 示例 | `Endpoint` 示例 |
| --- | --- | --- | --- |
| MinIO（自建） | `true` | `us-east-1` | `http://minio:9000` |
| AWS S3 | `false` 或 `true` | `ap-southeast-1` | `https://s3.ap-southeast-1.amazonaws.com` |
| 阿里云 OSS（S3 兼容） | `false` | `oss-cn-hangzhou` | `https://oss-cn-hangzhou.aliyuncs.com` |
| 腾讯云 COS（S3 兼容） | `false` | `ap-guangzhou` | `https://cos.ap-guangzhou.myqcloud.com` |
| 华为云 OBS（S3 兼容） | `false` | `cn-north-4` | `https://obs.cn-north-4.myhuaweicloud.com` |
| Cloudflare R2 | `true` | `auto` | `https://<accountid>.r2.cloudflarestorage.com` |

## 预签名直链与扩展点

内核 `IFileStorage` 刻意保持零云厂商概念，不直接暴露预签名方法。需要使用前端直传或浏览器临时下载链接的业务，可以在控制器或服务中注入 `IS3FilePresigner`（由 `S3FileStorage` 默认实现）。

### 使用 IS3FilePresigner 签发预签名 URL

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

需要注意两点行为约束：

- 若配置了 `PublicEndpoint`，`CreateDownloadUrl` 与 `CreateUploadUrl` 会自动使用 `PublicEndpoint` 的协议、域名和前缀路径参与 SigV4 签名，避免把内网地址暴露给浏览器。
- 调用 `CreateUploadUrl` 时如果传入了 `contentType`，客户端使用该链接发 `PUT` 请求时必须携带完全一致的 `Content-Type` 请求头，否则对象存储会拒绝签名。

### 覆写行为与自定义 HttpClient

`S3FileStorage` 将 `SaveAsync`、`OpenReadAsync`、`DeleteAsync`、`CreateDownloadUrl`、`CreateUploadUrl`、`BuildObjectUri`、`InferContentType` 和 `SendSignedAsync` 均设为 `virtual`。需要增加链路埋点、自定义请求头或按业务映射 MIME 类型时，继承 `S3FileStorage` 并前置注册即可。

底层 HTTP 请求使用命名客户端 `S3StorageSetup.HttpClientName`（值为 `"TenonAdmin.Storage.S3"`）。你可以在宿主中继续为它配置代理、自签证书或重试处理器：

```csharp
builder.Services.AddTenonAdminS3Storage(builder.Configuration);
builder.Services.AddHttpClient(S3StorageSetup.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        // 例如开发环境信任私有 MinIO 自签证书
    });
builder.Services.AddTenonAdmin(builder.Configuration);
```

## 上传行为与生产注意事项

`S3FileStorage.SaveAsync` 会先对相对路径执行越界与非法字符校验，再按流是否支持定位及大小决定上传策略：

- **自动分片与失败回滚**：小文件走单次 `PUT`；达到或超过 `MultipartThresholdBytes` 时自动走三段式 S3 Multipart Upload。对于不可定位的流（如 HTTP 请求流），会按 `MultipartPartSizeBytes` 持续预读直到遇到流末尾或达到阈值，未达阈值仍走单次 `PUT`。任一分片失败都会自动触发 `AbortMultipartUpload` 清理远端碎片，同时识别部分网关在 HTTP 200 下返回 `<Error>` XML 的异常响应并抛出 `S3StorageException`。
- **流式读取与垃圾回收**：`OpenReadAsync` 使用 `ResponseHeadersRead` 流式返回对象，并在调用方释放返回流时一并释放底层 `HttpResponseMessage`；对象不存在（404）返回 `null`。`DeleteAsync` 对 404 视为成功，配合内核 `FileGcService` 定时任务即可在保留期届满后自动清理远端过期对象。

::: warning 多副本启用前端分片上传时仍需共享 ChunkStorage
`S3FileStorage` 负责的是最终文件对象存储。内核处理前端 `chunked` 分片上传时，分片在合并前仍会暂存于 `ChunkStorage` 目录。多副本环境下若开启了前端分片上传，仍需为分片暂存目录挂载共享存储或配置负载均衡黏性路由，详见[Docker 部署与多副本扩容](/zh/guide/deployment/docker)。
:::
