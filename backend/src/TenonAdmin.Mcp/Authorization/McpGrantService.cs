using System.Text.Json;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Mcp;

/// <summary>只接受本次审批的客户端标签和工具清单，用户与会话来自后台认证。</summary>
public sealed record McpIssueInput(string ClientName, string[] Tools);

/// <summary>可向 MCP 客户端授予的工具元数据。</summary>
public sealed record McpToolInfo(string Name, string Description, bool RequiresSession);

/// <summary>已签发的 MCP 授权记录摘要。</summary>
public sealed record McpGrantInfo(long Id, string ClientName, string[] Tools, bool SessionBound, DateTime ExpiresAt,
    DateTime? LastUsedAt, DateTime CreatedAt, string Kind, bool Active)
{
    /// <summary>未撤销且未到期的授权均可主动撤销，包含因当前策略或会话检查而暂不可用的授权。</summary>
    public bool Revocable { get; init; } = Active;
}

/// <summary>新签发的 MCP 授权凭据及其元数据（明文令牌仅在签发当次返回）。</summary>
public sealed record McpIssuedGrant(string Token, McpGrantInfo Grant);

/// <summary>当前用户的 MCP 授权概览（可用工具、已签发授权与策略参数）。</summary>
public sealed record McpOverview(McpToolInfo[] Tools, McpGrantInfo[] Grants, bool RequireSession,
    int TokenHours, int BoundHours, string ResourceUrl, bool OAuthEnabled);

/// <summary>后台管理与授权服务器的用户批准入口。</summary>
public interface IMcpGrantService
{
    /// <summary>查询当前用户的 MCP 工具清单、授权记录及服务端策略概览。</summary>
    Task<McpOverview> OverviewAsync(string resourceUrl, CancellationToken ct);
    /// <summary>在当前用户会话内直接签发个人访问令牌式 MCP 授权。</summary>
    Task<McpIssuedGrant> IssueAsync(McpIssueInput input, CancellationToken ct);
    /// <summary>授权服务器在验证客户端和用户同意后调用，返回的授权 ID 用于访问令牌的 mcp_grant_id。</summary>
    Task<McpGrantInfo> ApproveOAuthAsync(string clientId, McpIssueInput input, CancellationToken ct);
    /// <summary>列出指定用户当前的 MCP 授权记录。</summary>
    Task<McpGrantInfo[]> ListAsync(long userId);
    /// <summary>撤销指定用户的单条（传入 <paramref name="id"/>）或全部 MCP 授权。</summary>
    Task RevokeAsync(long userId, long? id);
}

/// <summary>在授权事务内复核用户、会话和可授予的工具，控制授权的绝对期限。</summary>
public class McpGrantService(
    IMcpGrantStore store, IMcpAuthorization authorization, IMcpCredentials credentials,
    IMcpAuditWriter audit, ICurrentUser caller, ISessionService sessions, IRepository<SysUser> users,
    IIdGenerator ids, TimeProvider clock, McpOptions options) : IMcpGrantService
{
    private long UserId => caller.UserId ?? throw new AdminException(ErrorCode.TokenInvalid);

    public virtual async Task<McpOverview> OverviewAsync(string resourceUrl, CancellationToken ct)
    {
        var access = await users.Db.ExecuteInTransactionAsync(() => authorization.ResolveAsync(UserId, null, null, ct));
        var tools = access.Tools.Select(t => new McpToolInfo(t.Name, t.Description, t.RequiresSession)).ToArray();
        return new(tools, await ListAsync(UserId), access.RequireSession, options.TokenHours,
            Math.Min(options.BoundHours, options.TokenHours), resourceUrl, options.OAuthEnabled);
    }

    public virtual Task<McpIssuedGrant> IssueAsync(McpIssueInput input, CancellationToken ct) =>
        ApproveAsync(input, null, ct);

    public virtual async Task<McpGrantInfo> ApproveOAuthAsync(string clientId, McpIssueInput input, CancellationToken ct)
    {
        AdminException.ThrowIf(!options.OAuthEnabled || string.IsNullOrWhiteSpace(clientId)
            || clientId.Length > 256 || clientId.Any(char.IsControl), McpErrors.InvalidArguments);
        return (await ApproveAsync(input, clientId, ct)).Grant;
    }

    protected virtual Task<McpIssuedGrant> ApproveAsync(McpIssueInput input, string? clientId, CancellationToken ct)
    {
        AdminException.ThrowIf(string.IsNullOrWhiteSpace(input.ClientName) || input.ClientName.Length > 80
            || input.ClientName.Any(char.IsControl) || input.Tools is not { Length: > 0 and <= 128 }
            || input.Tools.Any(string.IsNullOrWhiteSpace)
            || input.Tools.Distinct(StringComparer.Ordinal).Count() != input.Tools.Length, McpErrors.InvalidArguments);
        var userId = UserId;
        var sessionId = caller.SessionId ?? throw new AdminException(ErrorCode.TokenInvalid);
        return users.Db.ExecuteInTransactionAsync(async () =>
        {
            // 与停用按同一用户行串行化。SQLite 使用写事务，其他数据库锁定该行后再复核会话。
            if (users.Db.CurrentConnectionConfig.DbType != DbType.Sqlite)
                await users.AsQueryable().Where(u => u.Id == userId).TranLock(DbLockType.Wait).FirstAsync();
            var access = await authorization.ResolveAsync(userId, null, null, ct);
            var selected = access.Tools.Where(tool => input.Tools.Contains(tool.Name)).ToArray();
            AdminException.ThrowIf(selected.Length != input.Tools.Length, ErrorCode.NoPermission);
            var bound = access.RequireSession || selected.Any(t => t.RequiresSession);
            // 独立授权由网页本人签发，兼容只实现原有会话校验的宿主。绑定授权必须支持无活动回写的归属核验。
            var active = bound ? await sessions.IsActiveWithoutTouchAsync(userId, sessionId)
                : await sessions.IsActiveAsync(sessionId);
            AdminException.ThrowIf(!active, ErrorCode.TokenInvalid);
            var hours = clientId is null ? options.TokenHours : options.OAuthGrantHours;
            var now = clock.GetUtcNow().UtcDateTime;
            var grant = new McpGrant
            {
                Id = ids.NextId(), UserId = userId, ClientName = input.ClientName.Trim(),
                ToolsJson = JsonSerializer.Serialize(input.Tools), BoundSessionId = bound ? sessionId : null,
                OAuthClientId = clientId, IssuedAt = now,
                ExpiresAt = now.AddHours(bound ? Math.Min(hours, options.BoundHours) : hours),
            };
            var token = "";
            if (clientId is null)
            {
                token = credentials.Issue(grant.Id, out var digest);
                grant.TokenHash = digest;
            }
            await store.InsertAsync(grant);
            await audit.WriteAsync("approve", userId, grant.Id);
            return new McpIssuedGrant(token, ToInfo(grant, true));
        });
    }

    public virtual async Task<McpGrantInfo[]> ListAsync(long userId)
    {
        var user = await users.GetByIdAsync(userId);
        var result = new List<McpGrantInfo>();
        foreach (var grant in await store.ListAsync(userId))
        {
            var active = user is { Enabled: true } && await authorization.IsActiveAsync(grant, user.IsSuperAdmin);
            result.Add(ToInfo(grant, active));
        }
        return [.. result];
    }

    public virtual Task RevokeAsync(long userId, long? id) => users.Db.ExecuteInTransactionAsync(async () =>
    {
        var changed = await store.RevokeAsync(userId, id);
        if (changed) await audit.WriteAsync(id.HasValue ? "revoke" : "revoke-all", userId, id);
    });

    protected virtual McpGrantInfo ToInfo(McpGrant grant, bool active) =>
        new(grant.Id, grant.ClientName, McpAuthorization.ReadTools(grant), grant.BoundSessionId is not null,
            DateTime.SpecifyKind(grant.ExpiresAt, DateTimeKind.Utc),
            grant.LastUsedAt is DateTime used ? DateTime.SpecifyKind(used, DateTimeKind.Utc) : null,
            DateTime.SpecifyKind(grant.IssuedAt, DateTimeKind.Utc), grant.OAuthClientId is null ? "personal" : "oauth", active)
        {
            Revocable = grant.RevokedAt is null && grant.ExpiresAt > clock.GetUtcNow().UtcDateTime,
        };
}
