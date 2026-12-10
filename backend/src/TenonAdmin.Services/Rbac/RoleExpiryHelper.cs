namespace TenonAdmin.Services;

using TenonAdmin.SqlSugar;

/// <summary>
/// 临时角色授权的 UTC 归一化、活跃过滤与缓存 TTL 收紧辅助，确保存在即将到期角色时
/// 权限/数据范围/门户缓存不会越过到期时间继续命中（P1 防止权限滞留）。
/// </summary>
internal static class RoleExpiryHelper
{
    /// <summary>
    /// 将授权到期时间统一归一化为整秒精度 UTC：
    /// MySQL <c>datetime(0)</c> 会对毫秒四舍五入、SQL Server <c>datetime</c> 会按 <c>1/300</c> 秒取整、
    /// PostgreSQL 会截断微秒，统一向下取整到整秒可保证跨库读写完全一致，
    /// 也避免 <see cref="RequiresDelegationCheck"/> 在未改动期限的原值重提时误判“延长期限”。
    /// </summary>
    internal static DateTime? NormalizeUtc(DateTime? value)
    {
        if (value is not { } dt) return null;
        var utc = dt.Kind switch
        {
            DateTimeKind.Utc => dt,
            DateTimeKind.Local => dt.ToUniversalTime(),
            _ => DateTime.SpecifyKind(dt, DateTimeKind.Utc),
        };
        return new DateTime(utc.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, DateTimeKind.Utc);
    }

    /// <summary>
    /// 判断某条授权记录在 <paramref name="nowUtc"/> 下是否仍处于有效期内。
    /// </summary>
    internal static bool IsActive(DateTime? expiresAt, DateTime nowUtc) =>
        NormalizeUtc(expiresAt) is not { } exp || exp > nowUtc;

    /// <summary>
    /// 判断一次角色重新分配是否新增、重新激活已过期项或延长既有有效期（用于非超管转授防提权校验）。
    /// </summary>
    internal static bool RequiresDelegationCheck(bool existed, DateTime? oldExpiry, DateTime? newExpiry, DateTime nowUtc)
    {
        if (!existed) return true;
        var oldNorm = NormalizeUtc(oldExpiry);
        var newNorm = NormalizeUtc(newExpiry);
        if (oldNorm is { } oe && oe <= nowUtc) return true;
        return oldNorm is { } activeOld && (newNorm is null || newNorm > activeOld);
    }

    /// <summary>
    /// 同一 SQL 快照下查询用户当前启用且未过期的角色 Id 列表及其最早 UTC 到期时间，
    /// 避免“先查到期时间、再查生效角色”在并发授角时发生跨查询窗口不一致。
    /// </summary>
    internal static async Task<(List<long> RoleIds, DateTime? EarliestExpiryUtc)> GetActiveRolesSnapshotAsync(
        IRepository<SysUserRole> userRoles,
        long userId,
        DateTime nowUtc)
    {
        var rows = await userRoles.AsQueryable()
            .InnerJoin<SysRole>((ur, r) => ur.RoleId == r.Id && r.Enabled == true)
            .Where((ur, r) => ur.UserId == userId && (ur.ExpiresAt == null || ur.ExpiresAt > nowUtc))
            .Select((ur, r) => new { ur.RoleId, ur.ExpiresAt })
            .ToListAsync();

        var roleIds = new List<long>(rows.Count);
        DateTime? earliest = null;
        foreach (var row in rows)
        {
            roleIds.Add(row.RoleId);
            if (NormalizeUtc(row.ExpiresAt) is { } dt && (earliest is null || dt < earliest.Value))
                earliest = dt;
        }
        return (roleIds, earliest);
    }

    internal sealed class ExpiryCapture
    {
        internal bool HasValue { get; set; }
        internal DateTime? EarliestExpiryUtc { get; set; }
    }

    internal static async Task<(T Result, DateTime? EarliestExpiryUtc)> RunWithExpiryCaptureAsync<T>(
        AsyncLocal<ExpiryCapture?> slot,
        Func<Task<T>> loadAsync,
        IRepository<SysUserRole> userRoles,
        long userId,
        DateTime fallbackNowUtc)
    {
        var capture = new ExpiryCapture();
        var prev = slot.Value;
        slot.Value = capture;
        T result;
        try
        {
            result = await loadAsync();
        }
        finally
        {
            slot.Value = prev;
        }

        var earliest = capture.HasValue
            ? capture.EarliestExpiryUtc
            : await GetEarliestActiveExpiryUtcAsync(userRoles, userId, fallbackNowUtc);
        return (result, earliest);
    }

    internal static void RecordCapturedExpiry(AsyncLocal<ExpiryCapture?> slot, DateTime? earliestExpiryUtc)
    {
        if (slot.Value is not { } capture) return;
        capture.HasValue = true;
        capture.EarliestExpiryUtc = earliestExpiryUtc;
    }

    /// <summary>
    /// 查询用户当前仍处于有效期内的启用角色中最早到期的 UTC 时间（无限时返回 <c>null</c>）。
    /// </summary>
    internal static async Task<DateTime?> GetEarliestActiveExpiryUtcAsync(
        IRepository<SysUserRole> userRoles,
        long userId,
        DateTime nowUtc)
    {
        var list = await userRoles.AsQueryable()
            .InnerJoin<SysRole>((ur, r) => ur.RoleId == r.Id && r.Enabled == true)
            .Where((ur, r) => ur.UserId == userId && ur.ExpiresAt != null && ur.ExpiresAt > nowUtc)
            .Select((ur, r) => ur.ExpiresAt)
            .ToListAsync();
        DateTime? min = null;
        foreach (var raw in list)
        {
            if (NormalizeUtc(raw) is { } dt && (min is null || dt < min.Value))
                min = dt;
        }
        return min;
    }

    /// <summary>
    /// 按最早到期时间收紧缓存 TTL。若最早到期时间已不晚于 <paramref name="nowUtc"/>，
    /// 置 <paramref name="shouldCache"/> 为 <c>false</c>（跳过写入，避免写入负/零 TTL）。
    /// </summary>
    internal static TimeSpan? ClampTtl(
        TimeSpan? defaultTtl,
        DateTime? earliestExpiryUtc,
        DateTime nowUtc,
        out bool shouldCache)
    {
        if (earliestExpiryUtc is not { } exp)
        {
            shouldCache = true;
            return defaultTtl;
        }

        var normalized = NormalizeUtc(exp)!.Value;
        var remaining = normalized - nowUtc;
        if (remaining <= TimeSpan.Zero)
        {
            shouldCache = false;
            return null;
        }

        shouldCache = true;
        return defaultTtl is { } def && def < remaining ? def : remaining;
    }
}
