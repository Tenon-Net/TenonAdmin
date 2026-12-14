using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Tests;

/// <summary>
/// QA15: file management is owner-only for non-superadmin.
/// Non-superadmin can only see/download/delete their own files; superadmin manages all.
/// Assertions go through the HTTP API; the non-superadmin fixtures are built at the
/// service layer (same pattern as <see cref="UserDataScopeTests"/>).
/// </summary>
public class FileOwnerTests
{
    /// <summary>文件模块的种子按钮:31 上传 / 32 分页 / 79 下载 / 80 删除 / 86 批量删除。</summary>
    private static readonly long[] FILE_MENU_IDS = [31, 32, 79, 80, 86];

    private static async Task<HttpClient> SuperAdmin(AdminAppFactory f)
    {
        var c = f.CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await c.LoginToken("superAdmin", "Test@123456"));
        return c;
    }

    /// <summary>
    /// 建一个只挂文件按钮的角色 + 属于它的非超管用户,返回已登录的客户端。
    /// 账号用 v4 GUID:<c>CreateVersion7</c> 前 8 位是毫秒时间戳高位,同一测试里连建两个必然撞 42006。
    /// </summary>
    private static async Task<(HttpClient Client, string Account)> CreateUser(AdminAppFactory f, string suffix)
    {
        var account = "fuser-" + Guid.NewGuid().ToString("N")[..8];

        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var role = new SysRole
            {
                Name = "file-role-" + suffix,
                Code = "file-" + Guid.NewGuid().ToString("N")[..8],
                Enabled = true,
            };
            await sp.GetRequiredService<IRepository<SysRole>>().InsertAsync(role);
            await sp.GetRequiredService<IRbacService>().SetRoleMenusAsync(role.Id, FILE_MENU_IDS);

            await sp.GetRequiredService<IUserService>().AddAsync(new AddUserInput
            {
                Account = account,
                Password = "File@123456",
                Name = "FileUser" + suffix,
                Enabled = true,
                OrgId = 3,   // 技术部(种子机构)
                RoleIds = [role.Id],
            });
        }

        var c = f.CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await c.LoginToken(account, "File@123456"));
        return (c, account);
    }

    private static async Task<long> UploadFile(HttpClient c, string name = "test.png")
    {
        var content = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent("fake-png-bytes"u8.ToArray());
        fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        content.Add(fileContent, "file", name);
        var env = await (await c.PostAsync("/api/v1/sys/file/upload", content)).ReadEnvelope();
        Assert.Equal(0, env.GetProperty("code").GetInt32());
        return env.GetProperty("data").GetProperty("id").GetInt64();
    }

    [Fact]
    public async Task Non_superadmin_cannot_download_another_users_file()
    {
        using var f = new AdminAppFactory();
        var (clientA, _) = await CreateUser(f, "a");
        var (clientB, _) = await CreateUser(f, "b");

        var fileByA = await UploadFile(clientA, "a-file.png");

        var dl = await clientB.GetAsync($"/api/v1/sys/file/{fileByA}/download");
        var env = await dl.ReadEnvelope();
        Assert.Equal((int)ErrorCode.FileNotFound, env.GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Non_superadmin_cannot_delete_another_users_file()
    {
        using var f = new AdminAppFactory();
        var (clientA, _) = await CreateUser(f, "c");
        var (clientB, _) = await CreateUser(f, "d");

        var fileByA = await UploadFile(clientA, "del-file.png");

        var del = await (await clientB.DeleteAsync($"/api/v1/sys/file/{fileByA}")).ReadEnvelope();
        Assert.Equal((int)ErrorCode.FileNotFound, del.GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Non_superadmin_can_manage_own_files()
    {
        using var f = new AdminAppFactory();
        var (client, _) = await CreateUser(f, "own");

        var fileId = await UploadFile(client, "my-file.png");

        var page = await (await client.GetAsync("/api/v1/sys/file/page?Current=1&Size=100")).ReadEnvelope();
        Assert.Equal(0, page.GetProperty("code").GetInt32());
        var items = page.GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(items, i => i.GetProperty("id").GetInt64() == fileId);

        var dl = await client.GetAsync($"/api/v1/sys/file/{fileId}/download");
        Assert.True(dl.IsSuccessStatusCode);

        var del = await (await client.DeleteAsync($"/api/v1/sys/file/{fileId}")).ReadEnvelope();
        Assert.Equal(0, del.GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Superadmin_can_manage_all_files()
    {
        using var f = new AdminAppFactory();
        var admin = await SuperAdmin(f);
        var (userClient, _) = await CreateUser(f, "e");

        var fileByUser = await UploadFile(userClient, "user-file.png");

        var page = await (await admin.GetAsync("/api/v1/sys/file/page?Current=1&Size=100")).ReadEnvelope();
        Assert.Equal(0, page.GetProperty("code").GetInt32());
        var items = page.GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(items, i => i.GetProperty("id").GetInt64() == fileByUser);

        var dl = await admin.GetAsync($"/api/v1/sys/file/{fileByUser}/download");
        Assert.True(dl.IsSuccessStatusCode);

        var del = await (await admin.DeleteAsync($"/api/v1/sys/file/{fileByUser}")).ReadEnvelope();
        Assert.Equal(0, del.GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task File_read_guards_preserve_active_session_and_rbac_fallback_and_deny_overrides_allow()
    {
        using var f = new AdminAppFactory
        {
            Overrides = services =>
            {
                services.AddScoped<IFileAccessGuard, ReadAllowGuard>();
                services.AddScoped<IFileAccessGuard, ReadDenyGuard>();
            },
        };
        using var admin = await SuperAdmin(f);
        using var limited = await AuthProbe.PingOnly(f);
        using var anon = f.CreateClient();
        var (ownerClient, _) = await CreateUser(f, "guard");
        using var owner = ownerClient;
        var allowed = await UploadFile(owner, "guard-allow.png");
        var denied = await UploadFile(owner, "guard-deny.png");
        var unmanaged = await UploadFile(owner, "unmanaged.png");
        var allowedDownload = $"/api/v1/sys/file/{allowed}/download";
        var deniedDownload = $"/api/v1/sys/file/{denied}/download";
        var unmanagedDownload = $"/api/v1/sys/file/{unmanaged}/download";

        await AuthProbe.AssertUnauthorized(await anon.GetAsync(allowedDownload));
        Assert.Equal("fake-png-bytes", await limited.GetStringAsync(allowedDownload));
        await AuthProbe.AssertForbidden(await admin.GetAsync(deniedDownload));
        await AuthProbe.AssertForbidden(await owner.GetAsync(deniedDownload));
        await AuthProbe.AssertForbidden(await limited.GetAsync(unmanagedDownload));
        await AuthProbe.AssertForbidden(await limited.GetAsync("/api/v1/sys/file/999/download"));
        Assert.Equal("fake-png-bytes", await owner.GetStringAsync(unmanagedDownload));
        Assert.Equal("fake-png-bytes", await admin.GetStringAsync(unmanagedDownload));

        var signer = f.Services.GetRequiredService<IFileUrlSigner>();
        await AuthProbe.AssertForbidden(await anon.GetAsync(signer.BuildUrl(allowed)));
        Assert.Equal("fake-png-bytes", await anon.GetStringAsync(signer.BuildUrl(unmanaged)));

        var routes = await (await admin.GetAsync("/api/v1/sys/menu/routes")).ReadEnvelope();
        Assert.Contains(routes.GetProperty("data").EnumerateArray(),
            r => r.GetProperty("code").GetString() == "GET:/api/v1/sys/file/{id}/download");

        var limitedToken = new JsonWebToken(limited.DefaultRequestHeaders.Authorization!.Parameter!);
        await using var scope = f.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ISessionService>()
            .RevokeAsync(limitedToken.GetClaim(TokenClaimNames.SESSION_ID).Value);
        await AuthProbe.AssertUnauthorized(await limited.GetAsync(allowedDownload));
    }

    [Fact]
    public async Task Protected_file_blocks_owner_and_superadmin_soft_delete_and_preserves_batch()
    {
        using var f = new AdminAppFactory { Overrides = services => services.AddScoped<IFileAccessGuard, DeleteGuard>() };
        using var admin = await SuperAdmin(f);
        var (ownerClient, _) = await CreateUser(f, "protected");
        using var owner = ownerClient;
        var protectedId = await UploadFile(owner, "protected.png");
        var ordinary = await UploadFile(owner, "ordinary.png");

        var single = await (await owner.DeleteAsync($"/api/v1/sys/file/{protectedId}")).ReadEnvelope();
        Assert.Equal((int)ErrorCode.FileProtectedFromDelete, single.GetProperty("code").GetInt32());
        var adminDelete = await (await admin.DeleteAsync($"/api/v1/sys/file/{protectedId}")).ReadEnvelope();
        Assert.Equal((int)ErrorCode.FileProtectedFromDelete, adminDelete.GetProperty("code").GetInt32());

        var batch = await (await owner.PostJson("/api/v1/sys/file/batch-delete", new { ids = new[] { ordinary, protectedId } }))
            .ReadEnvelope();
        Assert.Equal((int)ErrorCode.FileProtectedFromDelete, batch.GetProperty("code").GetInt32());
        await using var scope = f.Services.CreateAsyncScope();
        var rows = scope.ServiceProvider.GetRequiredService<IRepository<SysFile>>();
        Assert.NotNull(await rows.GetByIdAsync(ordinary));
        Assert.NotNull(await rows.GetByIdAsync(protectedId));
        Assert.Equal(0, (await (await owner.DeleteAsync($"/api/v1/sys/file/{ordinary}")).ReadEnvelope())
            .GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Chunk_probe_and_completion_do_not_clone_guarded_content_by_hash()
    {
        using var f = new AdminAppFactory { Overrides = services => services.AddScoped<IFileAccessGuard, ReadDenyGuard>() };
        await using var scope = f.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IFileService>();
        foreach (var fileName in new[] { "guard-deny.png", "unmanaged.png" })
        {
            var content = Encoding.UTF8.GetBytes(fileName);
            var hash = Convert.ToHexStringLower(SHA256.HashData(content));
            await service.SaveChunkAsync(new ChunkSaveInput
            {
                UploadId = hash, Index = 0, Content = new MemoryStream(content),
            });
            await service.ChunkCompleteAsync(new ChunkCompleteInput
            {
                UploadId = hash, FileHash = hash, FileName = fileName, ChunkCount = 1,
            });

            var probe = await service.ChunkInitAsync(new ChunkInitInput
            {
                FileHash = hash, FileName = "alias.png", TotalSize = content.Length, ChunkCount = 1,
            });
            Assert.Equal(fileName == "unmanaged.png", probe.Uploaded);
            if (probe.Uploaded) continue;

            var missing = await Assert.ThrowsAsync<AdminException>(() => service.ChunkCompleteAsync(new ChunkCompleteInput
            {
                UploadId = hash, FileHash = hash, FileName = "alias.png", ChunkCount = 1,
            }));
            Assert.Equal(ErrorCode.ChunkMissing, missing.Code);
        }
    }

    private sealed class ReadAllowGuard : IFileAccessGuard
    {
        public Task<bool> IsProtectedFromDeleteAsync(SysFile file, long? actorUserId, CancellationToken ct) =>
            Task.FromResult(false);

        public Task<FileAccessDecision> EvaluateReadAsync(SysFile file, long? currentUserId, CancellationToken ct) =>
            Task.FromResult(currentUserId is not null && file.OriginalName.StartsWith("guard-", StringComparison.Ordinal)
                ? FileAccessDecision.Allow
                : FileAccessDecision.Abstain);
    }

    private sealed class ReadDenyGuard : IFileAccessGuard
    {
        public Task<bool> IsProtectedFromDeleteAsync(SysFile file, long? actorUserId, CancellationToken ct) =>
            Task.FromResult(false);

        public Task<FileAccessDecision> EvaluateReadAsync(SysFile file, long? currentUserId, CancellationToken ct) =>
            Task.FromResult(file.OriginalName == "guard-deny.png" ||
                (currentUserId is null && file.OriginalName == "guard-allow.png")
                ? FileAccessDecision.Deny
                : FileAccessDecision.Abstain);
    }

    private sealed class DeleteGuard : IFileAccessGuard
    {
        public Task<bool> IsProtectedFromDeleteAsync(SysFile file, long? actorUserId, CancellationToken ct) =>
            Task.FromResult(actorUserId is not null && file.OriginalName == "protected.png");

        public Task<FileAccessDecision> EvaluateReadAsync(SysFile file, long? currentUserId, CancellationToken ct) =>
            Task.FromResult(FileAccessDecision.Abstain);
    }
}
