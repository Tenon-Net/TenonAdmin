using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TenonAdmin.Core;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Mcp;

/// <summary>协议端点使用独立凭据，绕过后台 JWT 和 MVC 信封。每次新请求都重新查询有效授权。</summary>
[NonController, AllowAnonymous, ApiExplorerSettings(IgnoreApi = true)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class McpController(
    McpOptions options, IMcpCredentials credentials, IMcpAuthorization authorization, IMcpProtocol protocol,
    IMcpGrantStore store, IMcpAuditWriter audit, IRepository<McpGrant> grants, ICacheProvider cache,
    TimeProvider clock) : ControllerBase
{
    private string MetadataUrl => new Uri(options.ResourceUrl!).GetLeftPart(UriPartial.Authority) + options.MetadataPath;

    [HttpGet("/.well-known/oauth-protected-resource/mcp")]
    public IActionResult Metadata()
    {
        if (!options.OAuthEnabled) return NotFound();
        return new JsonResult(new
        {
            resource = options.ResourceUrl,
            authorization_servers = new[] { options.Authority },
            bearer_methods_supported = new[] { "header" },
        });
    }

    [HttpGet("/mcp"), HttpPost("/mcp"), RequestSizeLimit(65536)]
    public async Task<IActionResult> Handle(CancellationToken ct)
    {
        if (!AllowedSource()) return StatusCode(403);
        if (await LimitedAsync($"ip:{HttpContext.Connection.RemoteIpAddress}", options.RequestsPerIpPerMinute, ct))
            return StatusCode(429);
        if (Request.QueryString.HasValue) return BadRequest();
        var stream = HttpMethods.IsGet(Request.Method);
        if (stream && Request.Headers["MCP-Protocol-Version"] == "2026-07-28") return StatusCode(405);
        if (!stream && !Request.HasJsonContentType()) return StatusCode(415);
        try
        {
            // 令牌签名和远端元数据发现不占数据库事务。事务中再次读取授权，覆盖其间的撤销。
            var credential = await credentials.AuthenticateAsync(HttpContext);
            if (credential is null) return await DenyAsync();
            var grant = credential.Grant;
            if (await LimitedAsync($"user:{grant.UserId}", options.RequestsPerMinute, ct)
                || await LimitedAsync($"grant:{grant.Id}", options.RequestsPerMinute, ct))
            {
                await audit.WriteAsync("rate-limit", grant.UserId, grant.Id, code: ErrorCode.TooManyRequests);
                return StatusCode(429);
            }

            Task<McpAccess> ReadAccessAsync() => grants.Db.ExecuteInTransactionAsync(async () =>
            {
                AdminException.ThrowIf(credential.ExpiresAt <= clock.GetUtcNow(), ErrorCode.TokenInvalid);
                var current = await store.FindAsync(grant.Id);
                AdminException.ThrowIf(current is null || current.TokenHash != grant.TokenHash
                    || current.OAuthClientId != grant.OAuthClientId, ErrorCode.TokenInvalid);
                return await authorization.ResolveAsync(grant.UserId, current, credential.TokenTools, ct);
            });
            var access = await ReadAccessAsync();
            if (credential.TokenTools is { Count: 0 })
            {
                await audit.WriteAsync("scope-denied", grant.UserId, grant.Id, code: ErrorCode.NoPermission);
                return ChallengeScope();
            }
            var codes = access.Tools.Select(t => t.Permission).OfType<string>().Distinct().ToArray();
            var caller = new McpToolContext(access.UserId, access.IsSuperAdmin, codes);
            var invocation = new McpInvocation(access.Tools, caller, (name, execute) =>
                InvokeAsync(grant, access.Tools, name, execute))
            {
                RefreshToolsAsync = async () => (await ReadAccessAsync()).Tools,
                ChallengeMissingScope = name => access.MissingTokenScopes?.Contains(name) == true ? ChallengeScope(name) : null,
            };
            if (stream) return McpToolStream.Open(HttpContext, invocation);
            return await protocol.DispatchAsync(HttpContext, invocation);
        }
        catch (AdminException ex) when (ex.Code is ErrorCode.TokenInvalid or ErrorCode.AccountDisabled)
        {
            return await DenyAsync();
        }
    }

    private IActionResult ChallengeScope(string? name = null)
    {
        var scope = name is null ? "" : $", scope=\"mcp:{name}\"";
        Response.Headers.WWWAuthenticate = $"Bearer error=\"insufficient_scope\", resource_metadata=\"{MetadataUrl}\"{scope}";
        return StatusCode(403);
    }

    /// <summary>无 Origin 的本地进程可连接。浏览器只允许可信来源，明文 HTTP 限本机。</summary>
    protected virtual bool AllowedSource()
    {
        if (!Request.IsHttps)
        {
            var remote = HttpContext.Connection.RemoteIpAddress;
            if (remote is null || !IPAddress.IsLoopback(remote)
                || !Uri.TryCreate($"http://{Request.Host}", UriKind.Absolute, out var host) || !host.IsLoopback)
                return false;
        }
        var origins = Request.Headers.Origin;
        return origins.Count == 0 || (origins.Count == 1 && options.AllowedOrigins.Contains(origins[0], StringComparer.OrdinalIgnoreCase));
    }

    protected virtual async Task<bool> LimitedAsync(string key, int limit, CancellationToken ct)
    {
        var seconds = clock.GetUtcNow().ToUnixTimeSeconds();
        var count = await cache.IncrementAsync($"mcp:{key}:{seconds / 60}", TimeSpan.FromMinutes(1), ct);
        if (count <= limit) return false;
        Response.Headers.RetryAfter = (60 - seconds % 60).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return true;
    }

    protected virtual async Task<IActionResult> DenyAsync()
    {
        Response.Headers.WWWAuthenticate = options.OAuthEnabled
            ? $"Bearer resource_metadata=\"{MetadataUrl}\"" : "Bearer";
        await audit.WriteAsync("authentication", null, null, code: ErrorCode.TokenInvalid);
        return Unauthorized();
    }

    protected virtual async Task<object> InvokeAsync(
        McpGrant grant, IReadOnlyList<IMcpTool> tools, string name, Func<Task<object>> execute)
    {
        var start = clock.GetTimestamp();
        var code = ErrorCode.SystemError;
        try
        {
            var result = await execute();
            await store.MarkUsedAsync(grant.Id);
            code = ErrorCode.Success;
            return result;
        }
        catch (AdminException error)
        {
            code = error.Code;
            throw;
        }
        finally
        {
            // 不将任意客户端提供的未知名称当作可信审计字段。
            var knownName = tools.Any(t => t.Name == name) ? name : null;
            await audit.WriteAsync("tools/call", grant.UserId, grant.Id, knownName, code,
                (long)clock.GetElapsedTime(start).TotalMilliseconds);
        }
    }
}
