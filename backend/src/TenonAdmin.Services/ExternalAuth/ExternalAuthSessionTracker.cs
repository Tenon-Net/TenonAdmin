using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using TenonAdmin.Core;

namespace TenonAdmin.Services;

/// <summary>
/// 外部登录签票短窗会话追踪器：
/// 当宿主同时替换了自定义 <see cref="ISessionService"/>（未实现刷新令牌映射查找）
/// 与旧版自定义 <see cref="ITokenProvider"/>（未实现访问令牌验签解析）时，
/// 在同一次外部登录到签发一次性票据的短窗内，凭强绑定的 <c>(UserId, AccessTokenHash, RefreshTokenHash)</c>
/// 传递真实 <c>SessionId</c>，避免降级为无法校验/吊销的无会话票据。
/// </summary>
internal static class ExternalAuthSessionTracker
{
    private const long TtlMs = 120_000;
    private const int SweepThreshold = 256;
    private const int MaxEntries = 4096;

    private readonly record struct TrackedSession(
        long UserId,
        string AccessTokenHash,
        string SessionId,
        long ExpiresAtMs);

    private static readonly ConcurrentDictionary<string, TrackedSession> Entries = new(StringComparer.Ordinal);

    internal static void Record(long userId, TokenPair pair, string sessionId)
    {
        if (userId <= 0
            || string.IsNullOrWhiteSpace(sessionId)
            || string.IsNullOrWhiteSpace(pair.AccessToken)
            || string.IsNullOrWhiteSpace(pair.RefreshToken))
        {
            return;
        }

        var now = Environment.TickCount64;
        if (Entries.Count >= SweepThreshold)
            SweepExpired(now);
        if (Entries.Count >= MaxEntries)
            EvictOldest(Entries.Count - MaxEntries + 1);

        Entries[Sha256Hex(pair.RefreshToken)] = new TrackedSession(
            userId,
            Sha256Hex(pair.AccessToken),
            sessionId,
            now + TtlMs);
    }

    internal static string? TryTake(long expectedUserId, string? accessToken, string? refreshToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
            return null;

        var key = Sha256Hex(refreshToken);
        if (!Entries.TryGetValue(key, out var entry))
            return null;

        var now = Environment.TickCount64;
        if (entry.ExpiresAtMs <= now)
        {
            Entries.TryRemove(new KeyValuePair<string, TrackedSession>(key, entry));
            return null;
        }

        if ((expectedUserId > 0 && entry.UserId != expectedUserId)
            || string.IsNullOrWhiteSpace(accessToken)
            || !string.Equals(entry.AccessTokenHash, Sha256Hex(accessToken), StringComparison.Ordinal))
        {
            return null;
        }

        return Entries.TryRemove(new KeyValuePair<string, TrackedSession>(key, entry))
            ? entry.SessionId
            : null;
    }

    internal static void Remove(string? refreshToken)
    {
        if (!string.IsNullOrWhiteSpace(refreshToken))
            Entries.TryRemove(Sha256Hex(refreshToken), out _);
    }

    private static void SweepExpired(long now)
    {
        foreach (var kv in Entries)
        {
            if (kv.Value.ExpiresAtMs <= now)
                Entries.TryRemove(kv);
        }
    }

    private static void EvictOldest(int count)
    {
        if (count <= 0) return;
        foreach (var kv in Entries.OrderBy(static x => x.Value.ExpiresAtMs).Take(count))
            Entries.TryRemove(kv);
    }

    private static string Sha256Hex(string input) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
}
