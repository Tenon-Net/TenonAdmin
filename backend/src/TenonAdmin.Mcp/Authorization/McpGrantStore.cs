using Microsoft.AspNetCore.Http;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Mcp;

/// <summary>授权记录存储。查询授权时必须读取已提交状态，不能按访问令牌的寿命缓存。</summary>
public interface IMcpGrantStore
{
    Task<McpGrant?> FindAsync(long id);
    Task<List<McpGrant>> ListAsync(long userId);
    /// <summary>按 ID 升序分页返回未到期、未撤销的独立授权，仅填充 Id 和 UserId。</summary>
    Task<List<McpGrant>> ListIndependentAsync(long afterId, int limit, CancellationToken ct) =>
        throw new NotSupportedException("启用 RequireSession 时，自定义授权存储须实现 ListIndependentAsync 以撤销旧的独立授权。");
    Task InsertAsync(McpGrant grant);
    Task<bool> RevokeAsync(long userId, long? id);
    Task MarkUsedAsync(long id);
}

/// <summary>默认与用户和会话同库，撤销只更新状态列，防止并发回写旧值。</summary>
public class McpGrantStore(IRepository<McpGrant> grants, TimeProvider clock) : IMcpGrantStore
{
    public virtual Task<McpGrant?> FindAsync(long id) => grants.GetByIdAsync(id);

    public virtual Task<List<McpGrant>> ListAsync(long userId) =>
        grants.AsQueryable().Where(g => g.UserId == userId).OrderByDescending(g => g.Id).ToListAsync();

    public virtual Task<List<McpGrant>> ListIndependentAsync(long afterId, int limit, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return grants.AsQueryable()
            .Where(g => g.Id > afterId && g.BoundSessionId == null && g.RevokedAt == null && g.ExpiresAt > now)
            .OrderBy(g => g.Id).Take(limit)
            .Select(g => new McpGrant { Id = g.Id, UserId = g.UserId }).ToListAsync(ct);
    }

    public virtual Task InsertAsync(McpGrant grant) => grants.InsertAsync(grant);

    public virtual async Task<bool> RevokeAsync(long userId, long? id)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var change = grants.Db.Updateable<McpGrant>()
            .SetColumns(g => g.RevokedAt == now)
            .Where(g => g.UserId == userId && g.RevokedAt == null);
        if (id is long target) change = change.Where(g => g.Id == target);
        return await change.ExecuteCommandAsync() > 0;
    }

    public virtual Task MarkUsedAsync(long id)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return grants.Db.Updateable<McpGrant>()
            .SetColumns(g => g.LastUsedAt == now)
            .Where(g => g.Id == id && g.RevokedAt == null && (g.LastUsedAt == null || g.LastUsedAt < now))
            .ExecuteCommandAsync();
    }
}

/// <summary>记录分配、撤销与工具执行结果，默认和授权使用同一数据库。</summary>
public interface IMcpAuditWriter
{
    Task WriteAsync(string action, long? userId, long? grantId, string? tool = null,
        ErrorCode code = ErrorCode.Success, long elapsedMs = 0);
}

/// <summary>授权相关事件与业务调用分开留痕，无需传入请求正文。</summary>
public class McpAuditWriter(IRepository<McpAudit> audit, IHttpContextAccessor http) : IMcpAuditWriter
{
    public virtual Task WriteAsync(string action, long? userId, long? grantId, string? tool = null,
        ErrorCode code = ErrorCode.Success, long elapsedMs = 0)
    {
        var trace = http.HttpContext?.TraceIdentifier ?? "";
        return audit.InsertAsync(new McpAudit
        {
            UserId = userId, GrantId = grantId, Action = action, Tool = tool,
            ResultCode = (int)code, ElapsedMs = elapsedMs, TraceId = trace[..Math.Min(128, trace.Length)],
        });
    }
}

/// <summary>用户停用、删除或管理员重置密码时同步撤销授权，避免旧凭据继续可用。</summary>
internal sealed class McpAccountRevocation(IMcpGrantStore store, IMcpAuditWriter audit) : IUserAccessRevocationHandler
{
    public async Task RevokeAsync(long userId)
    {
        if (await store.RevokeAsync(userId, null))
            await audit.WriteAsync("account-revoked", userId, null);
    }
}
