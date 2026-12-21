using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Mcp;

/// <summary>本次读取到的用户和可用工具，不能跨请求缓存。</summary>
public sealed record McpAccess(long UserId, bool IsSuperAdmin, bool RequireSession, IReadOnlyList<IMcpTool> Tools)
{
    /// <summary>仅缺访问令牌范围的工具，不能向客户端透露未批准或已无权使用的工具。</summary>
    public IReadOnlySet<string>? MissingTokenScopes { get; init; }
}

/// <summary>授权清单与执行共用策略。调用前须验证凭据或后台用户身份。</summary>
public interface IMcpAuthorization
{
    Task<McpAccess> ResolveAsync(long userId, McpGrant? grant, IReadOnlySet<string>? tokenTools, CancellationToken ct);
    Task<bool> IsActiveAsync(McpGrant grant, bool isSuperAdmin);
    Task CheckManagementScopeAsync(long userId);
}

/// <summary>校验用户、工具、授权、数据范围与可能绑定的原网页会话。</summary>
public class McpAuthorization(
    IRepository<SysUser> users, ISessionService sessions, IPermissionProvider permissions,
    IDataScopeProvider scopes, IDataScopeContext dataScope, IHttpContextAccessor accessor,
    IEnumerable<IMcpTool> registered, McpOptions options, TimeProvider clock, AdminApiOptions api) : IMcpAuthorization
{
    private readonly IMcpTool[] _tools = registered
        .Where(tool => tool is not LogTool || !api.DisabledModules.Contains("Log", StringComparer.OrdinalIgnoreCase))
        .OrderBy(t => t.Name, StringComparer.Ordinal).ToArray();

    public virtual async Task<McpAccess> ResolveAsync(
        long userId, McpGrant? grant, IReadOnlySet<string>? tokenTools, CancellationToken ct)
    {
        var user = await users.GetByIdAsync(userId);
        AdminException.ThrowIf(user is not { Enabled: true }, ErrorCode.TokenInvalid);
        if (grant is not null)
        {
            AdminException.ThrowIf(grant.UserId != userId || !await IsActiveAsync(grant, user.IsSuperAdmin), ErrorCode.TokenInvalid);
            // 仅在 MCP 请求上建立当前用户，绝不将绑定的网页 sid 传给工具或复用再认证窗口。
            accessor.HttpContext!.User = CreatePrincipal(user);
        }

        var scope = user.IsSuperAdmin ? DataScopeResult.Unrestricted : await scopes.ResolveAsync(userId, ct);
        dataScope.Current = scope ?? throw new AdminException(ErrorCode.NoPermission);
        var codes = user.IsSuperAdmin ? null : await permissions.GetPermissionCodesAsync(userId, ct);
        var approved = grant is null ? null : ReadTools(grant);
        var eligible = _tools.Where(tool =>
            (approved is null || approved.Contains(tool.Name))
            && (tool is CurrentUserTool || (tool.Permission is not null && (user.IsSuperAdmin || codes!.Contains(tool.Permission))))
            && (!tool.RequiresUnrestrictedScope || scope.IsUnrestricted)).ToArray();
        var visible = tokenTools is null ? eligible : eligible.Where(t => tokenTools.Contains(t.Name)).ToArray();
        return new McpAccess(userId, user.IsSuperAdmin, options.RequireSession || user.IsSuperAdmin, visible)
        {
            MissingTokenScopes = tokenTools is null ? null :
                eligible.Select(t => t.Name).Where(name => !tokenTools.Contains(name)).ToHashSet(StringComparer.Ordinal),
        };
    }

    public virtual async Task<bool> IsActiveAsync(McpGrant grant, bool isSuperAdmin)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (grant.RevokedAt is not null || grant.ExpiresAt <= now) return false;
        if (grant.OAuthClientId is not null && !options.OAuthEnabled) return false;
        var names = ReadTools(grant);
        var requiresSession = options.RequireSession || isSuperAdmin
            || _tools.Any(tool => tool.RequiresSession && names.Contains(tool.Name));
        if (grant.BoundSessionId is null) return !requiresSession;
        return grant.IssuedAt.AddHours(options.BoundHours) > now
            && await sessions.IsActiveWithoutTouchAsync(grant.UserId, grant.BoundSessionId);
    }

    public virtual async Task CheckManagementScopeAsync(long userId)
    {
        var principal = accessor.HttpContext!.User;
        if (principal.HasClaim(TokenClaimNames.SUPER_ADMIN, "true")) return;
        var target = await users.GetByIdAsync(userId);
        var scope = dataScope.Current;
        AdminException.ThrowIf(target is null || target.IsSuperAdmin || !(scope.IsUnrestricted
            || (scope.IncludeSelf && scope.UserId == userId)
            || (target.OrgId is long id && scope.OrgIds.Contains(id))), ErrorCode.NoPermission);
    }

    protected virtual ClaimsPrincipal CreatePrincipal(SysUser user)
    {
        var identity = new ClaimsIdentity("TenonMcp");
        identity.AddClaim(new("sub", user.Id.ToString(CultureInfo.InvariantCulture)));
        if (user.IsSuperAdmin) identity.AddClaim(new(TokenClaimNames.SUPER_ADMIN, "true"));
        if (user.OrgId is long orgId) identity.AddClaim(new(TokenClaimNames.ORG_ID, orgId.ToString(CultureInfo.InvariantCulture)));
        return new(identity);
    }

    internal static string[] ReadTools(McpGrant grant) =>
        JsonSerializer.Deserialize<string[]>(grant.ToolsJson) ?? [];
}
