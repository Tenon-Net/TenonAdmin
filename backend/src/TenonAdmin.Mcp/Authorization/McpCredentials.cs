using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using TenonAdmin.Core;

namespace TenonAdmin.Mcp;

/// <summary>已通过凭据校验的授权引用。执行前仍需验证用户及授权状态。</summary>
public sealed record McpCredential(McpGrant Grant, IReadOnlySet<string>? TokenTools = null, DateTimeOffset? ExpiresAt = null);

/// <summary>个人令牌签发和传入凭据校验，可整体替换。</summary>
public interface IMcpCredentials
{
    string Issue(long grantId, out string digest);
    Task<McpCredential?> AuthenticateAsync(HttpContext http);
}

/// <summary>个人令牌使用 256 位随机秘密。OAuth 仅接受专用认证方案验证过的访问令牌。</summary>
public class McpCredentials(IMcpGrantStore store, McpOptions options, TimeProvider clock) : IMcpCredentials
{
    internal const string Scheme = "TenonMcpOAuth";
    private const string Prefix = "tmcp_";

    public virtual string Issue(long grantId, out string digest)
    {
        var token = Prefix + grantId.ToString(CultureInfo.InvariantCulture) + "." + WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        return token;
    }

    public virtual async Task<McpCredential?> AuthenticateAsync(HttpContext http)
    {
        var headers = http.Request.Headers.Authorization;
        if (headers.Count != 1 || headers[0] is not { } header ||
            !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        var token = header[7..];
        if (token.StartsWith(Prefix, StringComparison.Ordinal))
            return await AuthenticatePersonalAsync(token);
        if (!options.OAuthEnabled) return null;
        var result = await http.AuthenticateAsync(Scheme);
        return result.Succeeded ? await AuthenticateOAuthAsync(result.Principal!) : null;
    }

    protected virtual async Task<McpCredential?> AuthenticatePersonalAsync(string token)
    {
        var separator = token.IndexOf('.');
        if (separator <= Prefix.Length || separator > Prefix.Length + 19 || token.Length != separator + 44
            || !ReadId(token[Prefix.Length..separator], out var id)) return null;
        var grant = await store.FindAsync(id);
        if (grant is not { OAuthClientId: null, TokenHash: { Length: 64 } hash }) return null;
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return CryptographicOperations.FixedTimeEquals(digest, Convert.FromHexString(hash)) ? new(grant) : null;
    }

    /// <summary>外部授权服务器必须把批准的本地用户、授权、客户端和工具范围写入访问令牌。</summary>
    protected virtual async Task<McpCredential?> AuthenticateOAuthAsync(ClaimsPrincipal principal)
    {
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        if (!ReadId(principal.FindFirstValue("sub"), out var userId)
            || !ReadId(principal.FindFirstValue("mcp_grant_id"), out var grantId)
            || !ReadId(principal.FindFirstValue("iat"), out var issued)
            || !ReadId(principal.FindFirstValue("exp"), out var expires)
            || issued > now || expires <= now || expires - issued > 60L * options.OAuthAccessMinutes
            || principal.FindFirstValue("iss") != options.Authority
            || string.IsNullOrEmpty(principal.FindFirstValue("client_id"))) return null;
        var grant = await store.FindAsync(grantId);
        if (grant is null || grant.UserId != userId || grant.TokenHash is not null
            || grant.OAuthClientId != principal.FindFirstValue("client_id")) return null;
        var tools = principal.FindAll("scope").SelectMany(x => x.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(scope => scope.StartsWith("mcp:", StringComparison.Ordinal))
            .Select(scope => scope[4..]).ToHashSet(StringComparer.Ordinal);
        return new(grant, tools, DateTimeOffset.FromUnixTimeSeconds(expires));
    }

    private static bool ReadId(string? text, out long id) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;
}
