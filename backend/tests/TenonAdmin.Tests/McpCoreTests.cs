using Microsoft.Extensions.DependencyInjection;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Tests;

public class McpCoreTests
{
    [Fact]
    public async Task Bound_session_checks_use_recent_web_activity_without_updating_it()
    {
        var clock = IntegrationTestSupport.NewClock();
        using var factory = new AdminAppFactory
        {
            Settings = new Dictionary<string, string?>
            {
                ["TenonAdmin:Security:Session:IdleMinutesNormal"] = "1",
                ["TenonAdmin:Security:Session:ActivityThrottleSeconds"] = "60",
            },
            Overrides = IntegrationTestSupport.UseClock(clock),
        };
        using var scope = factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var sessions = sp.GetRequiredService<ISessionService>();
        var cache = sp.GetRequiredService<ICacheProvider>();
        var rows = sp.GetRequiredService<IRepository<SysSession>>();
        var userId = await CreateUserAsync(sp);
        var sid = await OpenSessionAsync(sp, userId);
        var openedAt = clock.GetUtcNow().UtcDateTime;
        var cacheKey = CacheKeys.Session(sid);
        var throttleKey = CacheKeys.SessionActivityThrottle(sid);

        Assert.True(await sessions.IsActiveAsync(sid));
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.True(await sessions.IsActiveAsync(sid));
        var lastWebActivity = clock.GetUtcNow().UtcDateTime;
        Assert.Equal(openedAt, (await rows.GetFirstAsync(row => row.SessionId == sid))!.LastActivityAt);
        Assert.Equal(lastWebActivity, (await cache.GetAsync<SessionCacheInfo>(cacheKey))!.LastActivityAt);

        clock.Advance(TimeSpan.FromSeconds(40));
        // 数据库的活动时间已经越过闲置窗，节流窗口内的新网页活动仍在共享缓存。
        await rows.Db.ExecuteInTransactionAsync(async () =>
        {
            Assert.True(await sessions.IsActiveWithoutTouchAsync(userId, sid));
            Assert.False(await sessions.IsActiveWithoutTouchAsync(userId + 1, sid));
        });
        Assert.True(await sessions.IsActiveWithoutTouchAsync(userId, sid));
        Assert.Equal(openedAt, (await rows.GetFirstAsync(row => row.SessionId == sid))!.LastActivityAt);
        Assert.Equal(openedAt, await cache.GetAsync<DateTime?>(throttleKey));
        Assert.Equal(lastWebActivity, (await cache.GetAsync<SessionCacheInfo>(cacheKey))!.LastActivityAt);

        clock.Advance(TimeSpan.FromSeconds(20));
        Assert.False(await sessions.IsActiveWithoutTouchAsync(userId, sid));
    }

    [Fact]
    public async Task Bound_session_checks_respect_database_revocation_and_absolute_expiry()
    {
        var clock = IntegrationTestSupport.NewClock();
        using var factory = new AdminAppFactory
        {
            Settings = new Dictionary<string, string?> { ["TenonAdmin:Security:Session:AbsoluteHours"] = "1" },
            Overrides = IntegrationTestSupport.UseClock(clock),
        };
        using var scope = factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var sessions = sp.GetRequiredService<ISessionService>();
        var cache = sp.GetRequiredService<ICacheProvider>();
        var userId = await CreateUserAsync(sp);
        var revokedSid = await OpenSessionAsync(sp, userId);
        var expiringSid = await OpenSessionAsync(sp, userId);

        var revokedKey = CacheKeys.Session(revokedSid);
        var stale = await cache.GetAsync<SessionCacheInfo>(revokedKey);
        Assert.NotNull(stale);
        await sessions.RevokeAsync(revokedSid);
        await cache.SetAsync(revokedKey, stale, TimeSpan.FromHours(2));
        Assert.False(await sessions.IsActiveWithoutTouchAsync(userId, revokedSid));

        var expiringKey = CacheKeys.Session(expiringSid);
        await cache.RemoveAsync(expiringKey);
        Assert.True(await sessions.IsActiveWithoutTouchAsync(userId, expiringSid));
        Assert.Null(await cache.GetAsync<SessionCacheInfo>(expiringKey));
        clock.Advance(TimeSpan.FromHours(1));
        Assert.False(await sessions.IsActiveWithoutTouchAsync(userId, expiringSid));
    }

    [Fact]
    public async Task Account_disable_update_and_delete_revoke_access_through_all_handlers()
    {
        using var factory = new AdminAppFactory
        {
            Overrides = services => services
                .AddScoped<IUserAccessRevocationHandler>(sp => new RevocationMarker(sp, "first"))
                .AddScoped<IUserAccessRevocationHandler>(sp => new RevocationMarker(sp, "second")),
        };
        using var scope = factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var users = sp.GetRequiredService<IUserService>();
        var markers = sp.GetRequiredService<IRepository<SysConfig>>();
        var disabled = await CreateUserAsync(sp);
        var updated = await CreateUserAsync(sp);
        var deleted = await CreateUserAsync(sp);
        var batchOne = await CreateUserAsync(sp);
        var batchTwo = await CreateUserAsync(sp);
        var unchanged = await CreateUserAsync(sp);

        await users.SetEnabledAsync(disabled, false);
        await users.SetEnabledAsync(disabled, true);
        await users.UpdateAsync(updated, new UpdateUserInput { Name = "停用", Enabled = false });
        await users.DeleteAsync(deleted);
        await users.DeleteBatchAsync([batchOne, batchTwo, batchTwo]);
        await users.UpdateAsync(unchanged, new UpdateUserInput { Name = "启用", Enabled = true });

        var keys = (await markers.AsQueryable().Where(row => row.ConfigKey.StartsWith("test.mcp.revoke.")).ToListAsync())
            .Select(row => row.ConfigKey).Order().ToArray();
        var expected = new[] { disabled, updated, deleted, batchOne, batchTwo }
            .SelectMany(id => new[] { MarkerKey("first", id), MarkerKey("second", id) }).Order().ToArray();
        Assert.Equal(expected, keys);
    }

    [Fact]
    public async Task Failed_revocation_rolls_back_user_state_sessions_and_previous_handlers()
    {
        using var factory = new AdminAppFactory
        {
            Overrides = services => services
                .AddScoped<IUserAccessRevocationHandler>(sp => new RevocationMarker(sp, "first"))
                .AddScoped<IUserAccessRevocationHandler, FailingRevocation>(),
        };
        using var scope = factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var users = sp.GetRequiredService<IUserService>();
        var userId = await CreateUserAsync(sp);
        var sid = await OpenSessionAsync(sp, userId);

        await Assert.ThrowsAsync<InvalidOperationException>(() => users.SetEnabledAsync(userId, false));

        Assert.True((await sp.GetRequiredService<IRepository<SysUser>>().GetByIdAsync(userId))!.Enabled);
        Assert.True(await sp.GetRequiredService<ISessionService>().IsActiveWithoutTouchAsync(userId, sid));
        var marker = MarkerKey("first", userId);
        Assert.False(await sp.GetRequiredService<IRepository<SysConfig>>().AnyAsync(row => row.ConfigKey == marker));
    }

    private static async Task<long> CreateUserAsync(IServiceProvider sp)
    {
        var account = $"mcp-core-{Guid.NewGuid():N}";
        return (await sp.GetRequiredService<IUserService>().AddAsync(new AddUserInput { Account = account, Name = account })).Id;
    }

    private static async Task<string> OpenSessionAsync(IServiceProvider sp, long userId)
    {
        var user = (await sp.GetRequiredService<IRepository<SysUser>>().GetByIdAsync(userId))!;
        var sid = Guid.NewGuid().ToString("N");
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow();
        var pair = new TokenPair("access", now.AddMinutes(15), Guid.NewGuid().ToString("N"), now.AddDays(1));
        await sp.GetRequiredService<ISessionService>().OpenAsync(user, sid, pair);
        return sid;
    }

    private static string MarkerKey(string marker, long userId) => $"test.mcp.revoke.{marker}.{userId}";

    private sealed class RevocationMarker(IServiceProvider sp, string marker) : IUserAccessRevocationHandler
    {
        public async Task RevokeAsync(long userId)
        {
            var rows = sp.GetRequiredService<IRepository<SysConfig>>();
            Assert.NotNull(rows.Db.Ado.Transaction);
            await rows.InsertAsync(new SysConfig { ConfigKey = MarkerKey(marker, userId), Name = marker });
        }
    }

    private sealed class FailingRevocation : IUserAccessRevocationHandler
    {
        public Task RevokeAsync(long userId) => throw new InvalidOperationException("测试撤销失败");
    }
}
