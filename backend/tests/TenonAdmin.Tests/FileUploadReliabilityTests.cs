using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Tests;

/// <summary>
/// 文件上传链路可靠性与契约回归测试：
/// <list type="number">
///   <item>单次上传在落盘时单遍计算 SHA-256 并写入 <see cref="SysFile.Hash"/>，格式与分片完成一致。</item>
///   <item><see cref="SysFile.CorrelationId"/> 原子落库、过滤唯一索引约束、秒传新建独立引用行、守卫可读该字段。</item>
///   <item><c>PersistAsync</c> 落库抛错时尽力补偿删除已落盘物理文件并重抛原异常。</item>
///   <item>孤儿文件宽限期回收与“先过期、后落库”慢上传保护。</item>
/// </list>
/// </summary>
public class FileUploadReliabilityTests : IAsyncLifetime
{
    private readonly string _id = $"filereliability-{Guid.NewGuid():N}";
    private readonly string _dbFile;
    private readonly string _root;
    private readonly FixedTime _clock = new(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly StubCurrentUser _currentUser = new(1001);
    private readonly AdminUploadOptions _options;
    private readonly ServiceProvider _sp;

    public FileUploadReliabilityTests()
    {
        _dbFile = Path.Combine(Path.GetTempPath(), $"tenon-{_id}.db");
        _root = Path.Combine(Path.GetTempPath(), $"tenon-root-{_id}");
        _options = new AdminUploadOptions
        {
            RootPath = _root,
            AllowedExtensions = [".png", ".txt", ".pdf"],
            GcRetentionDays = 7,
            GcChunkTtlHours = 24,
            EnableOrphanGc = true,
            GcOrphanGraceHours = 24,
        };

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new AdminCacheOptions());
        services.AddSingleton(_options);
        services.AddSingleton<TimeProvider>(_clock);
        services.AddSingleton<ICurrentUser>(_currentUser);
        services.AddTenonAdminSqlSugar(
            new AdminDatabaseOptions { DbType = TestDb.DbType, ConnectionString = TestDb.ConnectionString(_id, _dbFile) },
            [typeof(ServicesSetup).Assembly]);
        services.AddTenonAdminServices();
        _sp = services.BuildServiceProvider();
    }

    public async Task InitializeAsync()
    {
        var db = _sp.GetRequiredService<ISqlSugarClient>();
        db.CodeFirst.InitTables(typeof(SysFile), typeof(SysConfig));
        await new SysFileSchemaInitializer().InitializeAsync(db);
    }

    public async Task DisposeAsync()
    {
        await _sp.DisposeAsync();
        TestDb.Cleanup(_id, _dbFile);
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { /* 清理尽力而为 */ }
    }

    private IFileStorage Storage => _sp.GetRequiredService<IFileStorage>();
    private ChunkStorage Chunks => _sp.GetRequiredService<ChunkStorage>();
    private FileGcService Gc => _sp.GetRequiredService<FileGcService>();

    private string FullPath(string storagePath) =>
        Path.Combine(_root, storagePath.Replace('/', Path.DirectorySeparatorChar));

    private static string Sha256Hex(byte[] bytes) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes));

    private async Task<SysFile?> GetFileRowAsync(long id, bool includeDeleted = false)
    {
        await using var scope = _sp.CreateAsyncScope();
        var q = scope.ServiceProvider.GetRequiredService<IRepository<SysFile>>().AsQueryable();
        if (includeDeleted) q = q.ClearFilter<ISoftDelete>();
        return await q.Where(f => f.Id == id).FirstAsync();
    }

    [Fact]
    public async Task UploadAsync_ComputesLowercaseSha256_OnNonSeekableStream_MatchingChunkComplete()
    {
        var singleBytes = "hello tenon single upload sha256"u8.ToArray();
        var expectedSingleHash = Sha256Hex(singleBytes);

        // 1) 单次上传使用不可 Seek 的单向流（模拟 IFormFile.OpenReadStream）
        FileUploadOutput singleOutput;
        await using (var scope = _sp.CreateAsyncScope())
        {
            var svc = scope.ServiceProvider.GetRequiredService<IFileService>();
            await using var nonSeekable = new NonSeekableStream(singleBytes);
            singleOutput = await svc.UploadAsync(new FileUploadInput
            {
                Content = nonSeekable,
                FileName = "report.txt",
                Size = singleBytes.Length,
                ContentType = "text/plain",
            });
        }

        var singleRow = await GetFileRowAsync(singleOutput.Id);
        Assert.NotNull(singleRow);
        Assert.Equal(expectedSingleHash, singleRow!.Hash);
        Assert.True(File.Exists(FullPath(singleRow.StoragePath)));
        Assert.Equal(singleBytes, await File.ReadAllBytesAsync(FullPath(singleRow.StoragePath)));

        // 1.5) 可回退流在传入 IFileStorage.SaveAsync 时应保留 CanSeek=true，同时正确写入 SHA-256
        var seekableBytes = "seekable-upload-bytes"u8.ToArray();
        var sawSeekable = false;
        var probeStorage = new TrackingFileStorage(Storage, _ => { }, _ => { }, onStreamSeen: s => sawSeekable = s.CanSeek);
        await using (var scope = _sp.CreateAsyncScope())
        {
            var svc = new FileService(
                scope.ServiceProvider.GetRequiredService<IRepository<SysFile>>(),
                probeStorage,
                Chunks,
                _options,
                scope.ServiceProvider.GetRequiredService<IConfigService>(),
                _clock,
                _currentUser);
            var seekableOutput = await svc.UploadAsync(new FileUploadInput
            {
                Content = new MemoryStream(seekableBytes),
                FileName = "seekable.txt",
                Size = seekableBytes.Length,
            });
            Assert.True(sawSeekable);
            Assert.Equal(Sha256Hex(seekableBytes), (await GetFileRowAsync(seekableOutput.Id))!.Hash);
        }

        // 2) 分片上传同样格式的小写 hex SHA-256，与单次上传完全一致
        var chunkBytes = "hello tenon chunk upload sha256"u8.ToArray();
        var expectedChunkHash = Sha256Hex(chunkBytes);
        FileUploadOutput chunkOutput;
        await using (var scope = _sp.CreateAsyncScope())
        {
            var svc = scope.ServiceProvider.GetRequiredService<IFileService>();
            await svc.SaveChunkAsync(new ChunkSaveInput
            {
                UploadId = expectedChunkHash,
                Index = 0,
                Content = new MemoryStream(chunkBytes),
            });
            chunkOutput = await svc.ChunkCompleteAsync(new ChunkCompleteInput
            {
                UploadId = expectedChunkHash,
                FileHash = expectedChunkHash,
                FileName = "chunked.txt",
                ChunkCount = 1,
                ContentType = "text/plain",
            });
        }

        var chunkRow = await GetFileRowAsync(chunkOutput.Id);
        Assert.NotNull(chunkRow);
        Assert.Equal(expectedChunkHash, chunkRow!.Hash);
        Assert.Equal(singleRow.Hash!.Length, chunkRow.Hash!.Length);
        Assert.Equal(singleRow.Hash, singleRow.Hash.ToLowerInvariant());
    }

    [Fact]
    public async Task CorrelationId_AtomicInsert_EnforcesFilteredUniqueness_AndAllowsReuseAfterSoftDelete()
    {
        var payload = "correlation-atomic-payload"u8.ToArray();
        var insertedRows = new List<SysFile>();

        await using (var scope = _sp.CreateAsyncScope())
        {
            var innerRepo = scope.ServiceProvider.GetRequiredService<IRepository<SysFile>>();
            var spyRepo = new RecordingSysFileRepository(innerRepo, onBeforeInsert: entity => insertedRows.Add(entity));
            var svc = new FileService(
                spyRepo,
                Storage,
                Chunks,
                _options,
                scope.ServiceProvider.GetRequiredService<IConfigService>(),
                _clock,
                _currentUser);

            // 1) 超长或空白 CorrelationId（> 64 或非空空白）在落盘前即被拒绝
            var invalidEx = await Assert.ThrowsAsync<AdminException>(() => svc.UploadAsync(new FileUploadInput
            {
                Content = new MemoryStream(payload),
                FileName = "too-long.txt",
                Size = payload.Length,
                CorrelationId = new string('x', 65),
            }));
            Assert.Equal(ErrorCode.FileCorrelationIdInvalid, invalidEx.Code);

            var blankEx = await Assert.ThrowsAsync<AdminException>(() => svc.UploadAsync(new FileUploadInput
            {
                Content = new MemoryStream(payload),
                FileName = "blank.txt",
                Size = payload.Length,
                CorrelationId = "   ",
            }));
            Assert.Equal(ErrorCode.FileCorrelationIdInvalid, blankEx.Code);

            // 2) 非空 CorrelationId 随 InsertAsync 同一语句原子落库（插入时字段已赋值，且不走二次 Update）
            var first = await svc.UploadAsync(new FileUploadInput
            {
                Content = new MemoryStream(payload),
                FileName = "a.txt",
                Size = payload.Length,
                CorrelationId = "  biz:order:100  ",
            });
            Assert.Single(insertedRows);
            Assert.Equal("biz:order:100", insertedRows[0].CorrelationId);
            Assert.Equal(0, spyRepo.UpdateCalls);

            var firstRow = await GetFileRowAsync(first.Id);
            Assert.NotNull(firstRow);
            Assert.Equal("biz:order:100", firstRow!.CorrelationId);

            // 3) 有效记录存在同 CorrelationId 时，过滤唯一索引拒绝重复插入并清理本次落盘文件
            var filesBeforeDup = Directory.Exists(_root)
                ? Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Length
                : 0;
            var dupEx = await Assert.ThrowsAsync<AdminException>(() => svc.UploadAsync(new FileUploadInput
            {
                Content = new MemoryStream("other-bytes"u8.ToArray()),
                FileName = "dup.txt",
                Size = 11,
                CorrelationId = "biz:order:100",
            }));
            Assert.Equal(ErrorCode.FileCorrelationIdDuplicate, dupEx.Code);
            var filesAfterDup = Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Length;
            Assert.Equal(filesBeforeDup, filesAfterDup);   // 重复冲突已补偿删除刚落盘的文件

            // 4) 多个 null CorrelationId 可以共存（过滤唯一索引仅约束非空有效行）
            var null1 = await svc.UploadAsync(new FileUploadInput
            {
                Content = new MemoryStream("null-1"u8.ToArray()),
                FileName = "n1.txt",
                Size = 6,
                CorrelationId = null,
            });
            var null2 = await svc.UploadAsync(new FileUploadInput
            {
                Content = new MemoryStream("null-2"u8.ToArray()),
                FileName = "n2.txt",
                Size = 6,
                CorrelationId = null,
            });
            Assert.Null((await GetFileRowAsync(null1.Id))!.CorrelationId);
            Assert.Null((await GetFileRowAsync(null2.Id))!.CorrelationId);

            // 5) 软删旧记录后，过滤索引（WHERE CorrelationId IS NOT NULL AND IsDelete = 0）放行同一 CorrelationId 复用
            await svc.DeleteAsync(first.Id);
            var reused = await svc.UploadAsync(new FileUploadInput
            {
                Content = new MemoryStream("reused-bytes"u8.ToArray()),
                FileName = "reused.txt",
                Size = 12,
                CorrelationId = "biz:order:100",
            });
            Assert.NotEqual(first.Id, reused.Id);
            Assert.Equal("biz:order:100", (await GetFileRowAsync(reused.Id))!.CorrelationId);
        }
    }

    [Fact]
    public async Task InstantUpload_WithNewCorrelationId_AlwaysCreatesIndependentReferenceRow_AndGuardReadsCorrelationId()
    {
        var payload = "shared-instant-upload-content"u8.ToArray();
        var hash = Sha256Hex(payload);
        var observedByGuard = new ConcurrentQueue<string?>();
        var guard = new CorrelationInspectingGuard(observedByGuard, protectedCorrelationId: "biz:ref:2");

        await using var scope = _sp.CreateAsyncScope();
        var svc = new FileService(
            scope.ServiceProvider.GetRequiredService<IRepository<SysFile>>(),
            Storage,
            Chunks,
            _options,
            scope.ServiceProvider.GetRequiredService<IConfigService>(),
            _clock,
            _currentUser,
            [guard]);

        // 1) 先通过单次上传落盘，写入 Hash（无 CorrelationId）
        var original = await svc.UploadAsync(new FileUploadInput
        {
            Content = new MemoryStream(payload),
            FileName = "origin.txt",
            Size = payload.Length,
            ContentType = "text/plain",
        });

        // 2) 同一用户携新 CorrelationId 走 ChunkInit 秒传：绝不返回旧行，必须新建独立引用行并原子落库
        var init1 = await svc.ChunkInitAsync(new ChunkInitInput
        {
            FileHash = hash,
            FileName = "ref-1.txt",
            TotalSize = payload.Length,
            ChunkCount = 1,
            ContentType = "text/plain",
            CorrelationId = "biz:ref:1",
        });
        Assert.True(init1.Uploaded);
        Assert.NotNull(init1.File);
        Assert.NotEqual(original.Id, init1.File!.Id);
        Assert.Equal(original.StoragePath, init1.File.StoragePath);

        var refRow1 = await GetFileRowAsync(init1.File.Id);
        Assert.NotNull(refRow1);
        Assert.Equal("biz:ref:1", refRow1!.CorrelationId);
        Assert.Equal(hash, refRow1.Hash);

        // 3) 再次携另一个新 CorrelationId 走 ChunkComplete 秒传兜底：同样生成独立引用行
        await svc.SaveChunkAsync(new ChunkSaveInput { UploadId = hash, Index = 0, Content = new MemoryStream(payload) });
        var ref2 = await svc.ChunkCompleteAsync(new ChunkCompleteInput
        {
            UploadId = hash,
            FileHash = hash,
            FileName = "ref-2.txt",
            ChunkCount = 1,
            ContentType = "text/plain",
            CorrelationId = "biz:ref:2",
        });
        Assert.NotEqual(original.Id, ref2.Id);
        Assert.NotEqual(init1.File.Id, ref2.Id);
        Assert.Equal(original.StoragePath, ref2.StoragePath);
        Assert.Equal("biz:ref:2", (await GetFileRowAsync(ref2.Id))!.CorrelationId);

        // 4) 重复传入已占用的 CorrelationId 走秒传时，必须报冲突而非返回旧行
        var dupEx = await Assert.ThrowsAsync<AdminException>(() => svc.ChunkInitAsync(new ChunkInitInput
        {
            FileHash = hash,
            FileName = "dup-ref.txt",
            TotalSize = payload.Length,
            ChunkCount = 1,
            CorrelationId = "biz:ref:1",
        }));
        Assert.Equal(ErrorCode.FileCorrelationIdDuplicate, dupEx.Code);

        // 5) IFileAccessGuard 可直接读取 SysFile.CorrelationId 并据其做删除保护
        var protectedEx = await Assert.ThrowsAsync<AdminException>(() => svc.DeleteAsync(ref2.Id));
        Assert.Equal(ErrorCode.FileProtectedFromDelete, protectedEx.Code);
        Assert.Contains("biz:ref:2", observedByGuard);
    }

    [Fact]
    public async Task PersistAsync_WhenInsertThrows_CompensatesByDeletingStoredFile_AndRethrowsOriginalException()
    {
        var payload = "db-failure-compensation"u8.ToArray();
        var savedPaths = new List<string>();
        var deletedPaths = new List<string>();

        var trackingStorage = new TrackingFileStorage(Storage, savedPaths.Add, deletedPaths.Add);

        await using (var scope = _sp.CreateAsyncScope())
        {
            var innerRepo = scope.ServiceProvider.GetRequiredService<IRepository<SysFile>>();
            var failingRepo = new RecordingSysFileRepository(
                innerRepo,
                onBeforeInsert: _ => throw new InvalidOperationException("simulated db insert failure"));

            var svc = new FileService(
                failingRepo,
                trackingStorage,
                Chunks,
                _options,
                scope.ServiceProvider.GetRequiredService<IConfigService>(),
                _clock,
                new StubCurrentUser(3001),
                [],
                NullLogger<FileService>.Instance);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => svc.UploadAsync(new FileUploadInput
            {
                Content = new MemoryStream(payload),
                FileName = "fail.txt",
                Size = payload.Length,
            }));
            Assert.Equal("simulated db insert failure", ex.Message);
        }

        var savedPath = Assert.Single(savedPaths);
        Assert.Equal([savedPath], deletedPaths);
        Assert.False(File.Exists(FullPath(savedPath)));   // 物理文件已被补偿删除

        // 补偿删除同样必须删除 SaveAsync 返回的最终路径（支持替换存储重写路径）
        var rewrittenDeletes = new List<string>();
        var rewritingStorage = new TrackingFileStorage(
            Storage,
            _ => { },
            rewrittenDeletes.Add,
            pathRewriter: p => $"20260601/rewritten-{Path.GetFileName(p)}");

        await using (var scope = _sp.CreateAsyncScope())
        {
            var innerRepo = scope.ServiceProvider.GetRequiredService<IRepository<SysFile>>();
            var failingRepo = new RecordingSysFileRepository(
                innerRepo,
                onBeforeInsert: _ => throw new InvalidOperationException("rewritten insert boom"));

            var svc = new FileService(
                failingRepo,
                rewritingStorage,
                Chunks,
                _options,
                scope.ServiceProvider.GetRequiredService<IConfigService>(),
                _clock,
                _currentUser,
                [],
                NullLogger<FileService>.Instance);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => svc.UploadAsync(new FileUploadInput
            {
                Content = new MemoryStream(payload),
                FileName = "rewritten.txt",
                Size = payload.Length,
            }));
            Assert.Equal("rewritten insert boom", ex.Message);
        }

        var deletedRewritten = Assert.Single(rewrittenDeletes);
        Assert.StartsWith("20260601/rewritten-", deletedRewritten, StringComparison.Ordinal);
        Assert.False(File.Exists(FullPath(deletedRewritten)));

        // 即使补偿删除也抛错，也不能掩盖原始 InsertAsync 异常
        var throwingDeleteStorage = new TrackingFileStorage(
            Storage,
            _ => { },
            _ => throw new IOException("simulated storage delete failure"));

        await using (var scope = _sp.CreateAsyncScope())
        {
            var innerRepo = scope.ServiceProvider.GetRequiredService<IRepository<SysFile>>();
            var failingRepo = new RecordingSysFileRepository(
                innerRepo,
                onBeforeInsert: _ => throw new InvalidOperationException("original insert boom"));

            var svc = new FileService(
                failingRepo,
                throwingDeleteStorage,
                Chunks,
                _options,
                scope.ServiceProvider.GetRequiredService<IConfigService>(),
                _clock,
                new StubCurrentUser(3001),
                [],
                NullLogger<FileService>.Instance);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => svc.UploadAsync(new FileUploadInput
            {
                Content = new MemoryStream(payload),
                FileName = "fail2.txt",
                Size = payload.Length,
            }));
            Assert.Equal("original insert boom", ex.Message);
        }
    }

    [Fact]
    public async Task FileGc_SweepsExpiredOrphans_AndProtectsSlowUploadThatExpiresBeforeInsert()
    {
        // 1) 造一个已超宽限期的孤儿文件、一个宽限期内的孤儿文件，以及一个非上传日期分桶目录下的外部文件
        const string oldOrphan = "20260601/old-orphan.txt";
        const string freshOrphan = "20260601/fresh-orphan.txt";
        const string unmanagedFile = "custom/keep-me.txt";
        await Storage.SaveAsync(new MemoryStream("old"u8.ToArray()), oldOrphan);
        await Storage.SaveAsync(new MemoryStream("fresh"u8.ToArray()), freshOrphan);
        await Storage.SaveAsync(new MemoryStream("keep"u8.ToArray()), unmanagedFile);
        File.SetLastWriteTimeUtc(FullPath(oldOrphan), _clock.Now.AddHours(-30).UtcDateTime);
        File.SetLastWriteTimeUtc(FullPath(freshOrphan), _clock.Now.AddHours(-2).UtcDateTime);
        File.SetLastWriteTimeUtc(FullPath(unmanagedFile), _clock.Now.AddHours(-30).UtcDateTime);

        // EnableOrphanGc 关闭时（默认 opt-in），孤儿扫描不触碰任何物理文件
        _options.EnableOrphanGc = false;
        Assert.Equal(0, await Gc.SweepOrphanFilesAsync());
        Assert.True(File.Exists(FullPath(oldOrphan)));
        _options.EnableOrphanGc = true;

        // 同时放一个分片文件，确认孤儿扫描不触碰 .chunks
        await Chunks.SaveChunkAsync("inflightchunk", 0, new MemoryStream("part"u8.ToArray()));
        var chunkPartFile = Path.Combine(_root, ".chunks", "inflightchunk", "0.part");
        File.SetLastWriteTimeUtc(chunkPartFile, _clock.Now.AddHours(-30).UtcDateTime);

        // 2) 慢上传场景（先过期、后落库）：
        //    SaveAsync 完成后暂停在 InsertAsync 之前，模拟时钟/文件 mtime 已越过 GcOrphanGraceHours，
        //    期间 FileGcService.SweepAsync 执行，随后 InsertAsync 才恢复落库。
        var slowPayload = "slow-upload-survives-orphan-gc"u8.ToArray();
        var insertReached = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowInsert = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var uploadScope = _sp.CreateAsyncScope();
        var innerRepo = uploadScope.ServiceProvider.GetRequiredService<IRepository<SysFile>>();
        var pausingRepo = new RecordingSysFileRepository(
            innerRepo,
            onBeforeInsertAsync: async entity =>
            {
                insertReached.TrySetResult(entity.StoragePath);
                await allowInsert.Task;
            });

        var uploadService = new FileService(
            pausingRepo,
            Storage,
            Chunks,
            _options,
            uploadScope.ServiceProvider.GetRequiredService<IConfigService>(),
            _clock,
            _currentUser);

        var uploadTask = uploadService.UploadAsync(new FileUploadInput
        {
            Content = new MemoryStream(slowPayload),
            FileName = "slow.txt",
            Size = slowPayload.Length,
            ContentType = "text/plain",
            CorrelationId = "biz:slow:1",
        });

        // 等 SaveAsync 落盘完毕且停在 InsertAsync 之前
        var slowStoragePath = await insertReached.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(File.Exists(FullPath(slowStoragePath)));

        // 将该在途物理文件的 mtime 调至 30 小时前（越过 24 小时宽限期，即“先过期”）
        File.SetLastWriteTimeUtc(FullPath(slowStoragePath), _clock.Now.AddHours(-30).UtcDateTime);

        // 在落库之前触发孤儿清扫：
        // - oldOrphan 应被删掉
        // - freshOrphan 在宽限期内保留
        // - slowStoragePath 虽已过期且库里尚无行，但仍在途，绝不能被误删
        var sweptOrphans = await Gc.SweepOrphanFilesAsync();
        Assert.Equal(1, sweptOrphans);
        Assert.False(File.Exists(FullPath(oldOrphan)));
        Assert.True(File.Exists(FullPath(freshOrphan)));
        Assert.True(File.Exists(FullPath(unmanagedFile)));
        Assert.True(File.Exists(chunkPartFile));
        Assert.True(File.Exists(FullPath(slowStoragePath)));

        // 放行 InsertAsync（“后落库”）
        allowInsert.TrySetResult();
        var slowOutput = await uploadTask.WaitAsync(TimeSpan.FromSeconds(5));

        // 落库后再次跑完整 SweepAsync：库中已有 sys_file 引用，依然不会被误删，且文件可读
        var (filesAfterCommit, _) = await Gc.SweepAsync();
        Assert.Equal(0, filesAfterCommit);
        Assert.True(File.Exists(FullPath(slowStoragePath)));

        var download = await uploadService.DownloadAsync(slowOutput.Id);
        await using (download.Content)
        {
            using var ms = new MemoryStream();
            await download.Content.CopyToAsync(ms);
            Assert.Equal(slowPayload, ms.ToArray());
        }
    }

    [Fact]
    public async Task SchemaInitializer_IsIdempotent_AndValidateDetectsMissingIndex()
    {
        var db = _sp.GetRequiredService<ISqlSugarClient>();
        var initializer = new SysFileSchemaInitializer();

        // 重复初始化幂等
        await initializer.InitializeAsync(db);
        await initializer.ValidateAsync(db);

        // 仅在 SQLite 上验证缺失索引时的可行动校验（四方言 DDL 结构同源）
        if (db.CurrentConnectionConfig.DbType == DbType.Sqlite)
        {
            await db.Ado.ExecuteCommandAsync($"DROP INDEX IF EXISTS \"{SysFileSchemaInitializer.CorrelationIdIndexName}\";");
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => initializer.ValidateAsync(db));
            Assert.Contains(SysFileSchemaInitializer.CorrelationIdIndexName, ex.Message);

            // 恢复索引供清理
            await initializer.InitializeAsync(db);
            await initializer.ValidateAsync(db);
        }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class StubCurrentUser(long userId) : ICurrentUser
    {
        public bool IsAuthenticated => true;
        public long? UserId => userId;
        public string? SessionId => $"sid-{userId}";
        public bool IsSuperAdmin => false;
        public long? OrgId => null;
        public string? IpAddress => null;
        public string? UserAgent => null;
    }

    private sealed class NonSeekableStream(byte[] data) : Stream
    {
        private readonly MemoryStream _inner = new(data, writable: false);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            _inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class CorrelationInspectingGuard(
        ConcurrentQueue<string?> observed,
        string protectedCorrelationId) : IFileAccessGuard
    {
        public Task<FileAccessDecision> EvaluateReadAsync(SysFile file, long? currentUserId, CancellationToken cancellationToken = default)
        {
            observed.Enqueue(file.CorrelationId);
            return Task.FromResult(FileAccessDecision.Abstain);
        }

        public Task<bool> IsProtectedFromDeleteAsync(SysFile file, long? actorUserId, CancellationToken cancellationToken = default)
        {
            observed.Enqueue(file.CorrelationId);
            return Task.FromResult(string.Equals(file.CorrelationId, protectedCorrelationId, StringComparison.Ordinal));
        }
    }

    private sealed class TrackingFileStorage(
        IFileStorage inner,
        Action<string> onSaved,
        Action<string> onDelete,
        Action<Stream>? onStreamSeen = null,
        Func<string, string>? pathRewriter = null) : IFileStorage
    {
        public async Task<string> SaveAsync(Stream content, string relativePath, CancellationToken cancellationToken = default)
        {
            onStreamSeen?.Invoke(content);
            var targetPath = pathRewriter is null ? relativePath : pathRewriter(relativePath);
            var saved = await inner.SaveAsync(content, targetPath, cancellationToken);
            onSaved(saved);
            return saved;
        }

        public Task<Stream?> OpenReadAsync(string relativePath, CancellationToken cancellationToken = default) =>
            inner.OpenReadAsync(relativePath, cancellationToken);

        public Task DeleteAsync(string relativePath, CancellationToken cancellationToken = default)
        {
            onDelete(relativePath);
            return inner.DeleteAsync(relativePath, cancellationToken);
        }
    }

    private sealed class RecordingSysFileRepository(
        IRepository<SysFile> inner,
        Action<SysFile>? onBeforeInsert = null,
        Func<SysFile, Task>? onBeforeInsertAsync = null) : IRepository<SysFile>
    {
        public int UpdateCalls { get; private set; }
        public ISqlSugarClient Db => inner.Db;
        public ISugarQueryable<SysFile> AsQueryable() => inner.AsQueryable();
        public Task<SysFile?> GetByIdAsync(long id) => inner.GetByIdAsync(id);
        public Task<SysFile?> GetFirstAsync(Expression<Func<SysFile, bool>> predicate) => inner.GetFirstAsync(predicate);
        public Task<bool> AnyAsync(Expression<Func<SysFile, bool>> predicate) => inner.AnyAsync(predicate);

        public async Task<int> InsertAsync(SysFile entity)
        {
            onBeforeInsert?.Invoke(entity);
            if (onBeforeInsertAsync is not null)
                await onBeforeInsertAsync(entity);
            return await inner.InsertAsync(entity);
        }

        public Task<int> InsertRangeAsync(List<SysFile> entities) => inner.InsertRangeAsync(entities);

        public Task<int> UpdateAsync(SysFile entity)
        {
            UpdateCalls++;
            return inner.UpdateAsync(entity);
        }

        public Task<int> DeleteAsync(long id) => inner.DeleteAsync(id);
        public Task<int> HardDeleteAsync(long id) => inner.HardDeleteAsync(id);
        public Task<int> RestoreAsync(long id) => inner.RestoreAsync(id);
    }
}
