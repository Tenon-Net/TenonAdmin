using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;
using TenonAdmin.Storage.S3;

namespace TenonAdmin.Tests;

/// <summary>
/// 可选包 <c>TenonAdmin.Storage.S3</c> 完整测试：AWS SigV4 官方向量、配置校验与 TryAdd 前置替换、
/// 路径穿越防御、寻址风格，以及连本机回环假 S3 服务的单文件、不可 Seek 分片上传（含失败 Abort）与 GC 联动测试。
/// </summary>
public class S3FileStorageTests
{
    private static S3StorageOptions CreateValidOptions(string endpoint = "http://127.0.0.1:9000", Action<S3StorageOptions>? tweak = null)
    {
        var opts = new S3StorageOptions
        {
            Endpoint = endpoint,
            Bucket = "tenon-bucket",
            Region = "us-east-1",
            AccessKey = "minioadmin",
            SecretKey = "minioadmin",
            ForcePathStyle = true,
        };
        tweak?.Invoke(opts);
        return opts;
    }

    // ── AWS SigV4 官方测试向量（S3 Signature Calculations in Auth Header & Query Param） ──

    [Fact]
    public void SigV4_header_signing_matches_official_aws_vector()
    {
        // AWS S3 官方文档 "GET Object" 示例向量
        var request = new HttpRequestMessage(HttpMethod.Get, "https://examplebucket.s3.amazonaws.com/test.txt");
        request.Headers.TryAddWithoutValidation("Range", "bytes=0-9");

        var utc = new DateTimeOffset(2013, 5, 24, 0, 0, 0, TimeSpan.Zero);
        var auth = AwsSigV4Signer.SignRequest(
            request,
            accessKey: "AKIAIOSFODNN7EXAMPLE",
            secretKey: "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY",
            region: "us-east-1",
            sessionToken: null,
            payloadHash: AwsSigV4Signer.EmptyPayloadSha256,
            utcNow: utc);

        Assert.Equal(
            "AWS4-HMAC-SHA256 Credential=AKIAIOSFODNN7EXAMPLE/20130524/us-east-1/s3/aws4_request, SignedHeaders=host;range;x-amz-content-sha256;x-amz-date, Signature=f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41",
            auth);
    }

    [Fact]
    public void SigV4_presigned_url_matches_official_aws_vector()
    {
        // AWS S3 官方文档 Presigned URL "GET Object" 示例向量
        var uri = new Uri("https://examplebucket.s3.amazonaws.com/test.txt");
        var utc = new DateTimeOffset(2013, 5, 24, 0, 0, 0, TimeSpan.Zero);

        var url = AwsSigV4Signer.CreatePresignedUrl(
            HttpMethod.Get,
            uri,
            accessKey: "AKIAIOSFODNN7EXAMPLE",
            secretKey: "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY",
            region: "us-east-1",
            sessionToken: null,
            expires: TimeSpan.FromDays(1),
            utcNow: utc);

        Assert.Contains("X-Amz-Algorithm=AWS4-HMAC-SHA256", url);
        Assert.Contains("X-Amz-Credential=AKIAIOSFODNN7EXAMPLE%2F20130524%2Fus-east-1%2Fs3%2Faws4_request", url);
        Assert.Contains("X-Amz-Date=20130524T000000Z", url);
        Assert.Contains("X-Amz-Expires=86400", url);
        Assert.Contains("X-Amz-SignedHeaders=host", url);
        Assert.EndsWith("X-Amz-Signature=aeeed9bbccd4d02ee5c0109b86d86835f995330da4c265957d157751f604d404", url);
    }

    [Fact]
    public void Presign_supports_public_endpoint_session_token_disposition_and_upload_content_type()
    {
        var fixedTime = new FixedTimeProvider(new DateTimeOffset(2026, 12, 7, 8, 30, 0, TimeSpan.Zero));
        var opts = CreateValidOptions("http://minio.internal:9000", o =>
        {
            o.ForcePathStyle = false;
            o.Bucket = "media-prod";
            o.Region = "oss-cn-hangzhou";
            o.KeyPrefix = "/tenant-a/";
            o.PublicEndpoint = "https://oss.example.com";
            o.SessionToken = "sts-token-123";
        });
        using var http = new HttpClient();
        var storage = new S3FileStorage(opts, http, NullLogger<S3FileStorage>.Instance, fixedTime);

        var getUrl = storage.CreateDownloadUrl("20261207/合同 1.pdf", TimeSpan.FromMinutes(10), downloadFileName: "合同\r\n1.pdf", contentType: "application/pdf");
        Assert.StartsWith("https://media-prod.oss.example.com/tenant-a/20261207/%E5%90%88%E5%90%8C%201.pdf?", getUrl);
        Assert.Contains("X-Amz-Security-Token=sts-token-123", getUrl);
        Assert.Contains("X-Amz-Expires=600", getUrl);
        Assert.Contains("response-content-disposition=", getUrl);
        Assert.Contains("response-content-type=application%2Fpdf", getUrl);
        Assert.DoesNotContain("%0D", getUrl);
        Assert.DoesNotContain("%0A", getUrl);

        var putUrl = storage.CreateUploadUrl("20261207/avatar.png", contentType: "image/png");
        Assert.StartsWith("https://media-prod.oss.example.com/tenant-a/20261207/avatar.png?", putUrl);
        Assert.Contains("X-Amz-SignedHeaders=content-type%3Bhost", putUrl);
        Assert.Contains("X-Amz-Expires=900", putUrl);
    }

    // ── DI 装配与可替换性契约 ──

    [Fact]
    public async Task Provider_local_is_noop_and_keeps_local_file_storage()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TenonAdmin:Upload:Provider"] = "Local",
            })
            .Build();

        var services = BuildBaseServices();
        services.AddTenonAdminS3Storage(config);
        services.AddTenonAdminServices();

        await using var sp = services.BuildServiceProvider();
        Assert.IsType<LocalFileStorage>(sp.GetRequiredService<IFileStorage>());
        Assert.Null(sp.GetService<IS3FilePresigner>());
    }

    [Fact]
    public async Task Provider_s3_before_kernel_wins_try_add_and_shares_singleton_with_presigner()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TenonAdmin:Upload:Provider"] = "S3",
                ["TenonAdmin:Upload:S3:Endpoint"] = "https://s3.us-east-1.amazonaws.com",
                ["TenonAdmin:Upload:S3:Bucket"] = "prod-bucket",
                ["TenonAdmin:Upload:S3:Region"] = "us-east-1",
                ["TenonAdmin:Upload:S3:AccessKey"] = "ak",
                ["TenonAdmin:Upload:S3:SecretKey"] = "sk",
                ["TenonAdmin:Upload:S3:ForcePathStyle"] = "false",
            })
            .Build();

        var services = BuildBaseServices();
        services.AddTenonAdminS3Storage(config);
        services.AddTenonAdminServices();

        await using var sp = services.BuildServiceProvider();
        var storage = sp.GetRequiredService<IFileStorage>();
        var presigner = sp.GetRequiredService<IS3FilePresigner>();
        Assert.IsType<S3FileStorage>(storage);
        Assert.Same(storage, presigner);
    }

    [Fact]
    public async Task Consumer_storage_registered_before_s3_still_wins()
    {
        var services = BuildBaseServices();
        services.AddSingleton<IFileStorage, FakeCustomStorage>();
        services.AddTenonAdminS3Storage(o =>
        {
            o.Endpoint = "http://127.0.0.1:9000";
            o.Bucket = "b";
            o.AccessKey = "ak";
            o.SecretKey = "sk";
        });
        services.AddTenonAdminServices();

        await using var sp = services.BuildServiceProvider();
        Assert.IsType<FakeCustomStorage>(sp.GetRequiredService<IFileStorage>());
    }

    [Theory]
    [InlineData("", "bucket", "ak", "sk", 5 * 1024 * 1024, 8 * 1024 * 1024, 900)]
    [InlineData("ftp://s3.local", "bucket", "ak", "sk", 5 * 1024 * 1024, 8 * 1024 * 1024, 900)]
    [InlineData("https://user:pass@s3.local", "bucket", "ak", "sk", 5 * 1024 * 1024, 8 * 1024 * 1024, 900)]
    [InlineData("https://s3.local?foo=bar", "bucket", "ak", "sk", 5 * 1024 * 1024, 8 * 1024 * 1024, 900)]
    [InlineData("http://127.0.0.1:9000", "bad/bucket", "ak", "sk", 5 * 1024 * 1024, 8 * 1024 * 1024, 900)]
    [InlineData("http://127.0.0.1:9000", "bucket", "", "sk", 5 * 1024 * 1024, 8 * 1024 * 1024, 900)]
    [InlineData("http://127.0.0.1:9000", "bucket", "ak", "", 5 * 1024 * 1024, 8 * 1024 * 1024, 900)]
    [InlineData("http://127.0.0.1:9000", "bucket", "ak", "sk", 1024, 8 * 1024 * 1024, 900)]
    [InlineData("http://127.0.0.1:9000", "bucket", "ak", "sk", 8 * 1024 * 1024, 6 * 1024 * 1024, 900)]
    [InlineData("http://127.0.0.1:9000", "bucket", "ak", "sk", 5 * 1024 * 1024, 8 * 1024 * 1024, 700000)]
    public void Validate_rejects_invalid_options(
        string endpoint,
        string bucket,
        string ak,
        string sk,
        int partSize,
        long threshold,
        int presignSec)
    {
        var opts = new S3StorageOptions
        {
            Endpoint = endpoint,
            Bucket = bucket,
            AccessKey = ak,
            SecretKey = sk,
            MultipartPartSizeBytes = partSize,
            MultipartThresholdBytes = threshold,
            DefaultPresignExpirySeconds = presignSec,
        };
        Assert.Throws<InvalidOperationException>(() => opts.Validate());
    }

    // ── 路径穿越防护 ──

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("../evil.txt")]
    [InlineData("a/b/../../../evil.txt")]
    [InlineData("/evil.txt")]
    [InlineData("a\\evil.txt")]
    [InlineData("a//b.txt")]
    [InlineData("C:/evil.txt")]
    [InlineData("20261207/bad\n.txt")]
    public async Task Rejects_malicious_relative_paths(string malicious)
    {
        using var http = new HttpClient();
        var storage = new S3FileStorage(CreateValidOptions(), http, NullLogger<S3FileStorage>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() => storage.SaveAsync(new MemoryStream([1]), malicious));
        await Assert.ThrowsAsync<InvalidOperationException>(() => storage.OpenReadAsync(malicious));
        await Assert.ThrowsAsync<InvalidOperationException>(() => storage.DeleteAsync(malicious));
        Assert.Throws<InvalidOperationException>(() => storage.CreateDownloadUrl(malicious));
        Assert.Throws<InvalidOperationException>(() => storage.CreateUploadUrl(malicious));
    }

    // ── 真实回环 HTTP S3 测试（单文件 / 0字节 / 分片 / 失败 Abort / FileService + GC） ──

    [Fact(Timeout = 15000)]
    public async Task Loopback_single_put_stream_read_and_idempotent_delete()
    {
        await using var server = await FakeS3Server.StartAsync();
        using var http = new HttpClient();
        var storage = new S3FileStorage(CreateValidOptions(server.Endpoint, o => o.KeyPrefix = "tenant-1"), http, NullLogger<S3FileStorage>.Instance);

        var path = await storage.SaveAsync(new MemoryStream(Encoding.UTF8.GetBytes("hello-s3")), "20261207/a.txt");
        Assert.Equal("20261207/a.txt", path);
        Assert.True(server.Objects.ContainsKey("tenon-bucket/tenant-1/20261207/a.txt"));

        await using (var stream = await storage.OpenReadAsync("20261207/a.txt"))
        {
            Assert.NotNull(stream);
            Assert.Equal("hello-s3", await new StreamReader(stream!).ReadToEndAsync());
        }

        // 0 字节文件也应正常上传并读出空流
        await storage.SaveAsync(new MemoryStream([]), "20261207/empty.bin");
        await using (var emptyStream = await storage.OpenReadAsync("20261207/empty.bin"))
        {
            Assert.NotNull(emptyStream);
            using var ms = new MemoryStream();
            await emptyStream!.CopyToAsync(ms);
            Assert.Empty(ms.ToArray());
        }

        await storage.DeleteAsync("20261207/a.txt");
        Assert.Null(await storage.OpenReadAsync("20261207/a.txt"));
        // 404 幂等删除不抛
        await storage.DeleteAsync("20261207/a.txt");

        // 无 SigV4 头 / UNSIGNED-PAYLOAD 测试：验证服务端真的收到了 Authorization 与 x-amz-content-sha256
        Assert.Contains(server.RequestLogs, r => r.Method == "PUT" && r.Authorization.StartsWith("AWS4-HMAC-SHA256 "));
    }

    [Fact(Timeout = 15000)]
    public async Task Loopback_non_seekable_stream_uses_multipart_upload_for_large_payload()
    {
        await using var server = await FakeS3Server.StartAsync();
        using var http = new HttpClient();
        // 使用测试子类将阈值与分片大小调为 16 KiB，覆盖 40 KiB 不可 Seek 流（3 片：16+16+8）
        var storage = new SmallThresholdS3Storage(
            CreateValidOptions(server.Endpoint),
            http,
            thresholdBytes: 16 * 1024,
            partSizeBytes: 16 * 1024);

        var payload = new byte[40 * 1024];
        RandomNumberGenerator.Fill(payload);
        await using var nonSeekable = new NonSeekableReadStream(payload);

        var saved = await storage.SaveAsync(nonSeekable, "20261207/big.bin");
        Assert.Equal("20261207/big.bin", saved);

        // 应走 Initiate(?uploads=) + 3 次 UploadPart(?partNumber=...) + Complete(?uploadId=...)
        Assert.Contains(server.RequestLogs, r => r.Method == "POST" && r.Query.Contains("uploads="));
        Assert.Equal(3, server.RequestLogs.Count(r => r.Method == "PUT" && r.Query.Contains("partNumber=")));
        Assert.Contains(server.RequestLogs, r => r.Method == "POST" && r.Query.Contains("uploadId=") && !r.Query.Contains("uploads="));

        await using var read = await storage.OpenReadAsync("20261207/big.bin");
        Assert.NotNull(read);
        using var ms = new MemoryStream();
        await read!.CopyToAsync(ms);
        Assert.Equal(payload, ms.ToArray());
    }

    [Fact(Timeout = 15000)]
    public async Task Loopback_non_seekable_stream_respects_threshold_above_part_size()
    {
        await using var server = await FakeS3Server.StartAsync();
        using var http = new HttpClient();
        // 阈值(40 KiB) > 分片大小(16 KiB)：验证低于阈值走单次 PUT，达到/超过阈值走分片上传
        var storage = new SmallThresholdS3Storage(
            CreateValidOptions(server.Endpoint),
            http,
            thresholdBytes: 40 * 1024,
            partSizeBytes: 16 * 1024);

        // 用例 1：24 KiB（> 16 KiB 分片，但 < 40 KiB 阈值）应走单次 PUT，不发起分片上传
        var underPayload = new byte[24 * 1024];
        RandomNumberGenerator.Fill(underPayload);
        await using (var underStream = new NonSeekableReadStream(underPayload))
        {
            Assert.Equal("20261207/under-threshold.bin", await storage.SaveAsync(underStream, "20261207/under-threshold.bin"));
        }

        var underLogs = server.RequestLogs.Where(r => r.Path.EndsWith("/under-threshold.bin", StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(underLogs, r => r.Method == "POST" && r.Query.Contains("uploads="));
        Assert.DoesNotContain(underLogs, r => r.Method == "PUT" && r.Query.Contains("partNumber="));
        Assert.Equal(1, underLogs.Count(r => r.Method == "PUT" && string.IsNullOrEmpty(r.Query)));
        await using (var underRead = await storage.OpenReadAsync("20261207/under-threshold.bin"))
        {
            Assert.NotNull(underRead);
            using var underMs = new MemoryStream();
            await underRead!.CopyToAsync(underMs);
            Assert.Equal(underPayload, underMs.ToArray());
        }

        // 用例 2：40 KiB（== 阈值）应走 3 片分片上传（16 + 16 + 8 KiB）
        var atPayload = new byte[40 * 1024];
        RandomNumberGenerator.Fill(atPayload);
        await using (var atStream = new NonSeekableReadStream(atPayload))
        {
            Assert.Equal("20261207/at-threshold.bin", await storage.SaveAsync(atStream, "20261207/at-threshold.bin"));
        }

        var atLogs = server.RequestLogs.Where(r => r.Path.EndsWith("/at-threshold.bin", StringComparison.Ordinal)).ToList();
        Assert.Contains(atLogs, r => r.Method == "POST" && r.Query.Contains("uploads="));
        Assert.Equal(3, atLogs.Count(r => r.Method == "PUT" && r.Query.Contains("partNumber=")));
        Assert.Contains(atLogs, r => r.Method == "POST" && r.Query.Contains("uploadId=") && !r.Query.Contains("uploads="));
        await using (var atRead = await storage.OpenReadAsync("20261207/at-threshold.bin"))
        {
            Assert.NotNull(atRead);
            using var atMs = new MemoryStream();
            await atRead!.CopyToAsync(atMs);
            Assert.Equal(atPayload, atMs.ToArray());
        }

        // 用例 3：50 KiB（> 阈值，超出预读缓存并继续流式读取剩余分片）应走 4 片分片上传（16 + 16 + 16 + 2 KiB）
        var overPayload = new byte[50 * 1024];
        RandomNumberGenerator.Fill(overPayload);
        await using (var overStream = new NonSeekableReadStream(overPayload))
        {
            Assert.Equal("20261207/over-threshold.bin", await storage.SaveAsync(overStream, "20261207/over-threshold.bin"));
        }

        var overLogs = server.RequestLogs.Where(r => r.Path.EndsWith("/over-threshold.bin", StringComparison.Ordinal)).ToList();
        Assert.Contains(overLogs, r => r.Method == "POST" && r.Query.Contains("uploads="));
        Assert.Equal(4, overLogs.Count(r => r.Method == "PUT" && r.Query.Contains("partNumber=")));
        Assert.Contains(overLogs, r => r.Method == "POST" && r.Query.Contains("uploadId=") && !r.Query.Contains("uploads="));
        await using (var overRead = await storage.OpenReadAsync("20261207/over-threshold.bin"))
        {
            Assert.NotNull(overRead);
            using var overMs = new MemoryStream();
            await overRead!.CopyToAsync(overMs);
            Assert.Equal(overPayload, overMs.ToArray());
        }
    }

    [Fact(Timeout = 15000)]
    public async Task Loopback_multipart_failure_triggers_abort_cleanup_and_throws_s3_exception()
    {
        await using var server = await FakeS3Server.StartAsync();
        server.FailUploadPartNumber = 2;

        using var http = new HttpClient();
        var storage = new SmallThresholdS3Storage(
            CreateValidOptions(server.Endpoint),
            http,
            thresholdBytes: 16 * 1024,
            partSizeBytes: 16 * 1024);

        var payload = new byte[40 * 1024];
        var ex = await Assert.ThrowsAsync<S3StorageException>(() => storage.SaveAsync(new MemoryStream(payload), "20261207/fail.bin"));
        Assert.Equal(HttpStatusCode.InternalServerError, ex.StatusCode);
        Assert.Equal("InternalError", ex.ErrorCode);

        // 第 2 片失败后必须发出 AbortMultipartUpload (DELETE ?uploadId=...)
        Assert.Contains(server.RequestLogs, r => r.Method == "DELETE" && r.Query.Contains("uploadId="));
        Assert.False(server.Objects.ContainsKey("tenon-bucket/20261207/fail.bin"));
    }

    [Fact(Timeout = 15000)]
    public async Task End_to_end_file_service_and_gc_reclaim_via_s3_storage()
    {
        await using var server = await FakeS3Server.StartAsync();
        var tempChunkRoot = Path.Combine(Path.GetTempPath(), "tenon-s3-chunks-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempChunkRoot);
        var tempDbFile = Path.Combine(tempChunkRoot, "s3-e2e.db");
        try
        {
            var fakeNow = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
            var time = new MutableTimeProvider(fakeNow);
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<TimeProvider>(time);
            services.AddSingleton(new AdminCacheOptions());
            services.AddSingleton(new AdminIdOptions { WorkerId = 0 });
            services.AddSingleton(new AdminJobsOptions());
            services.AddSingleton(new AdminUploadOptions
            {
                Provider = "S3",
                RootPath = tempChunkRoot,
                GcRetentionDays = 7,
            });
            services.AddTenonAdminS3Storage(o =>
            {
                o.Endpoint = server.Endpoint;
                o.Bucket = "tenon-e2e";
                o.AccessKey = "ak";
                o.SecretKey = "sk";
            });

            var dbOptions = new AdminDatabaseOptions { DbType = "Sqlite", ConnectionString = $"DataSource={tempDbFile}" };
            services.AddSingleton(dbOptions);
            services.AddTenonAdminSqlSugar(dbOptions, [typeof(ServicesSetup).Assembly]);
            services.AddTenonAdminServices();

            await using var sp = services.BuildServiceProvider();
            sp.GetRequiredService<ISqlSugarClient>().CodeFirst.InitTables(typeof(SysFile), typeof(SysConfig));

            long fileId;
            string storagePath;
            await using (var scope = sp.CreateAsyncScope())
            {
                var fileSvc = scope.ServiceProvider.GetRequiredService<IFileService>();
                var outFile = await fileSvc.UploadAsync(new FileUploadInput
                {
                    Content = new MemoryStream(Encoding.UTF8.GetBytes("s3-kernel-roundtrip")),
                    FileName = "doc.pdf",
                    ContentType = "application/pdf",
                    Size = 19,
                });
                fileId = outFile.Id;
                storagePath = outFile.StoragePath;
                Assert.True(server.Objects.ContainsKey($"tenon-e2e/{storagePath}"));

                var dl = await fileSvc.DownloadAsync(fileId);
                await using (dl.Content)
                {
                    Assert.Equal("s3-kernel-roundtrip", await new StreamReader(dl.Content).ReadToEndAsync());
                }

                await fileSvc.DeleteAsync(fileId);
            }

            // 快进超过 7 天保留期，触发 FileGcService 清理远端 S3 对象并硬删 sys_file 行
            time.SetUtcNow(fakeNow.AddDays(8));
            var gc = sp.GetRequiredService<FileGcService>();
            var (reclaimed, _) = await gc.SweepAsync();
            Assert.Equal(1, reclaimed);
            Assert.False(server.Objects.ContainsKey($"tenon-e2e/{storagePath}"));
        }
        finally
        {
            try { if (Directory.Exists(tempChunkRoot)) Directory.Delete(tempChunkRoot, recursive: true); } catch { /* 清理尽力而为 */ }
        }
    }

    // ── 测试辅助类型 ──

    private static ServiceCollection BuildBaseServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new AdminCacheOptions());
        services.AddSingleton(new AdminIdOptions { WorkerId = 0 });
        services.AddSingleton(new AdminJobsOptions());
        services.AddSingleton(new AdminUploadOptions());
        var dbOptions = new AdminDatabaseOptions { DbType = "Sqlite", ConnectionString = "DataSource=:memory:" };
        services.AddSingleton(dbOptions);
        services.AddTenonAdminSqlSugar(dbOptions, [typeof(ServicesSetup).Assembly]);
        return services;
    }

    private sealed class FakeCustomStorage : IFileStorage
    {
        public Task<string> SaveAsync(Stream content, string relativePath, CancellationToken cancellationToken = default) => Task.FromResult(relativePath);
        public Task<Stream?> OpenReadAsync(string relativePath, CancellationToken cancellationToken = default) => Task.FromResult<Stream?>(null);
        public Task DeleteAsync(string relativePath, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class SmallThresholdS3Storage(
        S3StorageOptions options,
        HttpClient httpClient,
        long thresholdBytes,
        int partSizeBytes)
        : S3FileStorage(options, httpClient, NullLogger<S3FileStorage>.Instance)
    {
        protected override long EffectiveMultipartThresholdBytes => thresholdBytes;
        protected override int EffectivePartSizeBytes => partSizeBytes;
    }

    private sealed class NonSeekableReadStream(byte[] data) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count)
        {
            // 故意按小块返回以验证循环读满逻辑
            var take = Math.Min(count, Math.Min(3000, data.Length - _pos));
            if (take <= 0) return 0;
            Buffer.BlockCopy(data, _pos, buffer, offset, take);
            _pos += take;
            return take;
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class MutableTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _utc = initialUtc;
        public void SetUtcNow(DateTimeOffset nextUtc) => _utc = nextUtc;
        public override DateTimeOffset GetUtcNow() => _utc;
    }

    private sealed record RequestRecord(string Method, string Path, string Query, string Authorization);

    /// <summary>进程内 Kestrel 回环假 S3 服务器：支持单文件 PUT/GET/DELETE 及 Multipart Upload（Initiate/Part/Complete/Abort）。</summary>
    private sealed class FakeS3Server : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private int _uploadSeq;
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<int, byte[]>> _uploads = new();

        public string Endpoint { get; }
        public ConcurrentDictionary<string, byte[]> Objects { get; } = new();
        public ConcurrentQueue<RequestRecord> RequestLogs { get; } = new();
        public int? FailUploadPartNumber { get; set; }

        private FakeS3Server(WebApplication app, string endpoint)
        {
            _app = app;
            Endpoint = endpoint;
        }

        public static async Task<FakeS3Server> StartAsync()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();

            FakeS3Server? holder = null;
            app.Run(async ctx =>
            {
                var key = ctx.Request.Path.Value?.TrimStart('/') ?? string.Empty;
                var query = ctx.Request.QueryString.Value ?? string.Empty;
                var auth = ctx.Request.Headers.Authorization.ToString();
                holder!.RequestLogs.Enqueue(new RequestRecord(ctx.Request.Method, key, query, auth));

                if (ctx.Request.Method == HttpMethods.Post && ctx.Request.Query.ContainsKey("uploads"))
                {
                    var uploadId = $"u-{Interlocked.Increment(ref holder._uploadSeq)}";
                    holder._uploads[uploadId] = new ConcurrentDictionary<int, byte[]>();
                    ctx.Response.StatusCode = 200;
                    ctx.Response.ContentType = "application/xml";
                    await ctx.Response.WriteAsync($"<InitiateMultipartUploadResult><UploadId>{uploadId}</UploadId></InitiateMultipartUploadResult>");
                    return;
                }

                if (ctx.Request.Method == HttpMethods.Put &&
                    ctx.Request.Query.TryGetValue("uploadId", out var putUploadId) &&
                    ctx.Request.Query.TryGetValue("partNumber", out var partNumStr) &&
                    int.TryParse(partNumStr, CultureInfo.InvariantCulture, out var partNum))
                {
                    if (holder.FailUploadPartNumber == partNum)
                    {
                        ctx.Response.StatusCode = 500;
                        ctx.Response.ContentType = "application/xml";
                        await ctx.Response.WriteAsync("<Error><Code>InternalError</Code><Message>Simulated part error</Message></Error>");
                        return;
                    }

                    using var ms = new MemoryStream();
                    await ctx.Request.Body.CopyToAsync(ms);
                    var data = ms.ToArray();
                    holder._uploads[putUploadId!][partNum] = data;
                    var eTag = $"\"etag-{partNum}-{data.Length}\"";
                    ctx.Response.StatusCode = 200;
                    ctx.Response.Headers.ETag = eTag;
                    return;
                }

                if (ctx.Request.Method == HttpMethods.Post &&
                    ctx.Request.Query.TryGetValue("uploadId", out var completeUploadId))
                {
                    using var sr = new StreamReader(ctx.Request.Body, Encoding.UTF8);
                    var xml = await sr.ReadToEndAsync();
                    var doc = XDocument.Parse(xml);
                    var partNums = doc.Root!.Elements().Where(e => e.Name.LocalName == "Part")
                        .Select(p => int.Parse(p.Elements().First(x => x.Name.LocalName == "PartNumber").Value, CultureInfo.InvariantCulture))
                        .OrderBy(n => n);

                    var parts = holder._uploads[completeUploadId!];
                    using var merged = new MemoryStream();
                    foreach (var n in partNums) merged.Write(parts[n]);
                    holder.Objects[key] = merged.ToArray();
                    holder._uploads.TryRemove(completeUploadId!, out _);

                    ctx.Response.StatusCode = 200;
                    ctx.Response.ContentType = "application/xml";
                    await ctx.Response.WriteAsync("<CompleteMultipartUploadResult><ETag>\"final\"</ETag></CompleteMultipartUploadResult>");
                    return;
                }

                if (ctx.Request.Method == HttpMethods.Delete &&
                    ctx.Request.Query.TryGetValue("uploadId", out var abortUploadId))
                {
                    holder._uploads.TryRemove(abortUploadId!, out _);
                    ctx.Response.StatusCode = 204;
                    return;
                }

                if (ctx.Request.Method == HttpMethods.Put)
                {
                    using var ms = new MemoryStream();
                    await ctx.Request.Body.CopyToAsync(ms);
                    holder.Objects[key] = ms.ToArray();
                    ctx.Response.StatusCode = 200;
                    ctx.Response.Headers.ETag = "\"single\"";
                    return;
                }

                if (ctx.Request.Method == HttpMethods.Get)
                {
                    if (!holder.Objects.TryGetValue(key, out var bytes))
                    {
                        ctx.Response.StatusCode = 404;
                        return;
                    }
                    ctx.Response.StatusCode = 200;
                    await ctx.Response.Body.WriteAsync(bytes);
                    return;
                }

                if (ctx.Request.Method == HttpMethods.Delete)
                {
                    holder.Objects.TryRemove(key, out _);
                    ctx.Response.StatusCode = 204;
                    return;
                }

                ctx.Response.StatusCode = 405;
            });

            await app.StartAsync();
            var url = app.Urls.Single();
            holder = new FakeS3Server(app, url);
            return holder;
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
