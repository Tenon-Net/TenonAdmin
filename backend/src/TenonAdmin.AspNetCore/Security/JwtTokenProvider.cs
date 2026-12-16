using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using TenonAdmin.Core;

namespace TenonAdmin.AspNetCore;

/// <summary>
/// <see cref="ITokenProvider"/> 默认实现:HS256 JWT(设计 §5.5/§15)。
/// <para>AccessToken 携带 sub(用户 Id)、unique_name(账号)、sid(会话)、sadm(超管)四个 claim,
/// 短期有效、不落库;RefreshToken 是 64 字节加密随机串(不是 JWT——它只在换发接口出示一次,
/// 无需自包含结构;服务端将只存其哈希,§15 会话模块接入时落库)。</para>
/// <para>类 public、方法 virtual:要改 claim 集合/换签名算法,继承覆写 <see cref="Create(TokenSubject)"/> 即可(§5.3)。</para>
/// </summary>
public class JwtTokenProvider(AdminJwtOptions options, SymmetricSecurityKey signingKey, TimeProvider time) : ITokenProvider
{
    // JsonWebTokenHandler 是新一代无状态处理器(替代老 JwtSecurityTokenHandler),线程安全可复用
    private static readonly JsonWebTokenHandler HANDLER = new() { MapInboundClaims = false };

    /// <inheritdoc />
    public virtual TokenPair Create(TokenSubject subject) => Create(subject, null, null);

    /// <inheritdoc />
    public virtual TokenPair Create(TokenSubject subject, TimeSpan? accessTtl, TimeSpan? refreshTtl)
    {
        var now = time.GetUtcNow();
        // TTL 覆盖优先(会话超时运行时可配),缺省回退 Jwt 配置默认
        var expiresAt = now.Add(accessTtl ?? TimeSpan.FromMinutes(options.ExpireMinutes));

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = options.Issuer,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expiresAt.UtcDateTime,
            SigningCredentials = new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256),
            Subject = new ClaimsIdentity(BuildClaims(subject)),
        };

        return new TokenPair(
            AccessToken: HANDLER.CreateToken(descriptor),
            ExpiresAt: expiresAt,
            RefreshToken: CreateRefreshToken(),
            RefreshExpiresAt: now.Add(refreshTtl ?? TimeSpan.FromMinutes(options.RefreshExpireMinutes)));
    }

    /// <summary>访问令牌的 claim 集合(要附加自定义 claim,覆写这步)</summary>
    protected virtual IEnumerable<Claim> BuildClaims(TokenSubject subject)
    {
        yield return new Claim(JwtRegisteredClaimNames.Sub, subject.UserId.ToString());
        yield return new Claim(JwtRegisteredClaimNames.UniqueName, subject.Account);
        yield return new Claim(TokenClaimNames.SESSION_ID, subject.SessionId);
        if (subject.IsSuperAdmin)
            yield return new Claim(TokenClaimNames.SUPER_ADMIN, "true");
        if (subject.OrgId is { } orgId)
            yield return new Claim(TokenClaimNames.ORG_ID, orgId.ToString());
    }

    /// <summary>刷新令牌:64 字节加密随机 → Base64Url(512 位熵,不可猜测)</summary>
    protected virtual string CreateRefreshToken() =>
        Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(64));

    /// <inheritdoc />
    public virtual async Task<AccessTokenValidationResult> ValidateAccessTokenAsync(
        string accessToken,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(accessToken))
            return AccessTokenValidationResult.Invalid;

        var validationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = options.Issuer,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = signingKey,
            ValidateAudience = false,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            LifetimeValidator = (notBefore, expires, _, parameters) =>
            {
                var now = time.GetUtcNow().UtcDateTime;
                var skew = parameters.ClockSkew;
                if (notBefore is { } nbf && now + skew < nbf) return false;
                if (expires is not { } exp || now - skew >= exp) return false;
                return true;
            },
        };

        var result = await HANDLER.ValidateTokenAsync(accessToken, validationParameters);
        if (!result.IsValid || result.ClaimsIdentity is null)
            return AccessTokenValidationResult.Invalid;

        var identity = result.ClaimsIdentity;
        var sub = identity.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
        var sid = identity.FindFirst(TokenClaimNames.SESSION_ID)?.Value;
        if (!long.TryParse(sub, out var userId) || userId <= 0 || string.IsNullOrWhiteSpace(sid))
            return AccessTokenValidationResult.Invalid;

        var account = identity.FindFirst(JwtRegisteredClaimNames.UniqueName)?.Value ?? "";
        var isSuperAdmin = string.Equals(identity.FindFirst(TokenClaimNames.SUPER_ADMIN)?.Value, "true", StringComparison.Ordinal);
        long? orgId = long.TryParse(identity.FindFirst(TokenClaimNames.ORG_ID)?.Value, out var parsedOrgId)
            ? parsedOrgId
            : null;
        return AccessTokenValidationResult.Valid(new TokenSubject(userId, account, sid, isSuperAdmin, orgId));
    }
}
