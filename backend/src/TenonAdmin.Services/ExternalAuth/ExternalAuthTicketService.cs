using System.Security.Cryptography;
using System.Text.Json;
using TenonAdmin.Core;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Services;

/// <summary>
/// <see cref="IExternalAuthTicketService"/> 默认实现：
/// 负责一次性票据生成、兼容旧格式缓存载荷反序列化、以及兑换前对策略/提供方/用户/会话状态的复核。
/// <para>类 <c>public</c>、核心步骤均为 <c>virtual</c>，消费方可通过继承覆写或前置 <c>TryAddScoped</c> 替换。</para>
/// </summary>
public class ExternalAuthTicketService(
    ICacheProvider cache,
    IEnumerable<IExternalAuthProvider> externalProviders,
    ISysUserExternalService externalBindings,
    IRepository<SysUser> users,
    ISessionService sessions,
    IRepository<SysRefreshToken> refreshTokens,
    IAuthService auth,
    TimeProvider? time = null,
    ITokenProvider? tokens = null) : IExternalAuthTicketService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.General)
    {
        PropertyNameCaseInsensitive = true,
    };

    // 保留原构造函数参数以维持子类源码/二进制兼容（具体落库核验已收口至 ISessionService）。
    private readonly IRepository<SysRefreshToken> _reservedRefreshTokens = refreshTokens;

    private DateTime NowUtc => (time ?? TimeProvider.System).GetUtcNow().UtcDateTime;

    /// <summary>
    /// 是否允许兑换升级前遗留的无 <see cref="ExternalAuthTicket.Provider"/> 纯 <see cref="LoginOutput"/> 票据。
    /// <para>安全基线默认 <c>false</c>（fail-closed）；滚动升级窗口需短暂兼容旧缓存时可由子类覆写为 <c>true</c>。
    /// 注意：设为 <c>true</c> 时无法区分原签发 provider（仅校验存在至少一个已启用 provider）；
    /// 且共享 Redis 滚动升级期间，未升级的旧节点无法反序列化新版 <see cref="ExternalAuthTicket"/> 包装格式，
    /// 120 秒票据窗口内跨版本路由会导致兑换失败，建议先升级兑换入口或协调流量切流。</para>
    /// </summary>
    protected virtual bool AllowLegacyTicketWithoutProvider => false;

    /// <summary>
    /// 是否允许 <see cref="IAuthService.CompleteExternalTicketExchangeAsync"/> 替换票据原签发的令牌对。
    /// <para>安全基线默认 <c>false</c>（fail-closed）：认证策略钩子可拦截或返回原令牌对（含副本），
    /// 不得静默更换 <see cref="LoginOutput.AccessToken"/> 或 <see cref="LoginOutput.RefreshToken"/>；
    /// 仅当子类显式覆写为 <c>true</c> 时允许重签发。</para>
    /// </summary>
    protected virtual bool AllowOutputTokenReplacement => false;

    /// <inheritdoc />
    public virtual async Task<string> IssueAsync(
        string provider,
        LoginOutput output,
        TimeSpan ttl,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentNullException.ThrowIfNull(output);

        var normalizedProvider = provider.Trim();
        string? sessionId = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var ticket = GenerateTicket();
            sessionId = await ResolveSessionIdAsync(output, output.UserId, cancellationToken);
            var payload = new ExternalAuthTicket
            {
                Provider = normalizedProvider,
                UserId = output.UserId,
                SessionId = sessionId,
                Output = output,
                IsLegacyPayload = false,
            };

            await cache.SetAsync(CacheKeys.OAuthTicket(ticket), payload, ttl, cancellationToken);
            return ticket;
        }
        catch
        {
            try
            {
                await TryRevokeRejectedSessionAsync(new ExternalAuthTicket
                {
                    Provider = normalizedProvider,
                    UserId = output.UserId,
                    SessionId = sessionId,
                    Output = output,
                    IsLegacyPayload = false,
                });
            }
            catch
            {
                // 清理失败不得掩盖签票异常或取消异常
            }
            throw;
        }
    }

    /// <inheritdoc />
    public virtual async Task<LoginOutput> ExchangeAsync(string ticket, CancellationToken cancellationToken = default)
    {
        AdminException.ThrowIf(string.IsNullOrWhiteSpace(ticket), ErrorCode.OAuthStateInvalid);

        var payload = await ConsumeTicketAsync(ticket.Trim(), cancellationToken);
        AdminException.ThrowIf(payload is null || payload.Output is null, ErrorCode.OAuthStateInvalid);

        // 进入策略钩子前冻结票据快照：即使自定义 IAuthService 原地篡改入参属性，
        // 后续提供方/用户/会话复核与拒绝清理仍严格依据原始缓存载荷执行。
        var snapshot = CloneTicket(payload!);

        try
        {
            // 策略钩子先行：确保禁用外部登录或自定义认证策略的消费方可单点拦截全部票据（含历史旧格式）。
            var output = await auth.CompleteExternalTicketExchangeAsync(CloneTicket(snapshot), cancellationToken);
            AdminException.ThrowIf(output is null, ErrorCode.OAuthStateInvalid);

            await ValidateProviderAsync(snapshot, cancellationToken);
            await ValidateUserAsync(snapshot, output!, cancellationToken);
            await ValidateSessionAsync(snapshot, output!, cancellationToken);
            return output!;
        }
        catch
        {
            try
            {
                await TryRevokeRejectedSessionAsync(snapshot);
            }
            catch
            {
                // 子类覆写 TryRevokeRejectedSessionAsync 抛出异常时不得掩盖原始业务拒绝或取消异常
            }
            throw;
        }
    }

    /// <summary>
    /// 一次性消费缓存票据，同时兼容升级前纯 <see cref="LoginOutput"/>（含内存对象与 Redis <see cref="JsonElement"/>）。
    /// </summary>
    protected virtual async Task<ExternalAuthTicket?> ConsumeTicketAsync(
        string ticket,
        CancellationToken cancellationToken)
    {
        // MemoryCacheProvider 直接做 (T?)v 强转；必须按 object 取回后再分流，避免旧缓存 LoginOutput 触发 InvalidCastException。
        var raw = await cache.GetAndRemoveAsync<object>(CacheKeys.OAuthTicket(ticket), cancellationToken);
        if (raw is null) return null;

        if (raw is ExternalAuthTicket wrapped)
        {
            if (wrapped.Output is null) return null;
            if (wrapped.UserId <= 0) wrapped.UserId = wrapped.Output.UserId;
            return wrapped;
        }

        if (raw is LoginOutput legacy)
            return WrapLegacyOutput(legacy);

        if (raw is JsonElement el && el.ValueKind == JsonValueKind.Object)
        {
            try
            {
                if (HasPropertyIgnoreCase(el, nameof(ExternalAuthTicket.Output)))
                {
                    var deserialized = el.Deserialize<ExternalAuthTicket>(JsonOptions);
                    if (deserialized?.Output is null) return null;
                    if (deserialized.UserId <= 0) deserialized.UserId = deserialized.Output.UserId;
                    return deserialized;
                }

                if (HasPropertyIgnoreCase(el, nameof(LoginOutput.AccessToken)))
                {
                    var legacyOutput = el.Deserialize<LoginOutput>(JsonOptions);
                    return legacyOutput is null ? null : WrapLegacyOutput(legacyOutput);
                }
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>复核外部提供方当前仍然已注册且处于启用状态。</summary>
    protected virtual async Task ValidateProviderAsync(
        ExternalAuthTicket ticket,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(ticket.Provider))
        {
            if (!AllowLegacyTicketWithoutProvider)
                throw new AdminException(ErrorCode.OAuthProviderDisabled);

            foreach (var p in externalProviders)
            {
                if (await externalBindings.IsEnabledAsync(p.Code))
                    return;
            }
            throw new AdminException(ErrorCode.OAuthProviderDisabled);
        }

        var provider = externalProviders.FirstOrDefault(p => p.Code == ticket.Provider);
        AdminException.ThrowIf(
            provider is null || !await externalBindings.IsEnabledAsync(ticket.Provider),
            ErrorCode.OAuthProviderDisabled);
    }

    /// <summary>复核实际交付用户的身份一致性、存在性与启用状态。</summary>
    protected virtual async Task ValidateUserAsync(
        ExternalAuthTicket ticket,
        LoginOutput output,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AdminException.ThrowIf(output.UserId <= 0, ErrorCode.UserNotFound);
        AdminException.ThrowIf(ticket.UserId > 0 && output.UserId != ticket.UserId, ErrorCode.TokenInvalid);

        var user = await users.GetByIdAsync(output.UserId);
        AdminException.ThrowIf(user is null, ErrorCode.UserNotFound);
        AdminException.ThrowIf(!user!.Enabled, ErrorCode.AccountDisabled);
    }

    /// <summary>对最终交付结果执行 fail-closed 刷新令牌与数据库会话状态校验。</summary>
    protected virtual async Task ValidateSessionAsync(
        ExternalAuthTicket ticket,
        LoginOutput output,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AdminException.ThrowIf(
            string.IsNullOrWhiteSpace(output.AccessToken) || string.IsNullOrWhiteSpace(output.RefreshToken),
            ErrorCode.TokenInvalid);

        var tokenReplaced = !string.Equals(output.AccessToken, ticket.Output.AccessToken, StringComparison.Ordinal)
            || !string.Equals(output.RefreshToken, ticket.Output.RefreshToken, StringComparison.Ordinal);

        AdminException.ThrowIf(
            !AllowOutputTokenReplacement && tokenReplaced,
            ErrorCode.TokenInvalid);

        var binding = await sessions.ValidateRefreshTokenBindingAsync(
            output.UserId,
            output.RefreshToken,
            expectedSessionId: AllowOutputTokenReplacement ? null : ticket.SessionId,
            cancellationToken);
        if (binding.IsSupported)
        {
            AdminException.ThrowIf(!binding.IsValid || string.IsNullOrWhiteSpace(binding.SessionId), ErrorCode.TokenInvalid);
            await ValidateAccessTokenBindingAsync(output, binding.SessionId!, requireValidation: tokenReplaced, cancellationToken);
            return;
        }

        // 自定义 ISessionService 未覆写刷新令牌绑定核验时，无法证明新 RefreshToken 的归属与状态，
        // 故严禁令牌换发（即使子类覆写 AllowOutputTokenReplacement = true），仅允许未换发原票据回退校验。
        AdminException.ThrowIf(tokenReplaced, ErrorCode.TokenInvalid);

        // 自定义 ISessionService 未覆写刷新令牌绑定核验时，保留原会话存在性/活跃态接缝兼容。
        string? resolvedSessionId = null;
        if (tokens is not null)
        {
            var tokenValidation = await tokens.ValidateAccessTokenAsync(output.AccessToken, cancellationToken);
            if (tokenValidation.IsSupported)
            {
                AdminException.ThrowIf(
                    tokenValidation.Subject is null
                    || tokenValidation.Subject.UserId != output.UserId
                    || string.IsNullOrWhiteSpace(tokenValidation.Subject.SessionId),
                    ErrorCode.TokenInvalid);
                AdminException.ThrowIf(
                    !string.IsNullOrWhiteSpace(ticket.SessionId)
                    && !string.Equals(tokenValidation.Subject!.SessionId, ticket.SessionId, StringComparison.Ordinal),
                    ErrorCode.TokenInvalid);
                resolvedSessionId = tokenValidation.Subject!.SessionId;
            }
            else
            {
                resolvedSessionId = ticket.SessionId;
            }
        }
        else
        {
            resolvedSessionId = ticket.SessionId;
        }

        AdminException.ThrowIf(
            string.IsNullOrWhiteSpace(resolvedSessionId) || !await sessions.IsActiveAsync(resolvedSessionId!),
            ErrorCode.TokenInvalid);
    }

    /// <summary>
    /// 核对最终交付的访问令牌自身有效，且主体与会话标识均绑定到已核验的用户与会话。
    /// <para>未发生换发且宿主使用未覆写校验能力的既有自定义 <see cref="ITokenProvider"/> 时保持兼容；
    /// 一旦发生令牌换发（<paramref name="requireValidation"/> 为 <c>true</c>），必须经过明确验签与声明核对。</para>
    /// </summary>
    protected virtual async Task ValidateAccessTokenBindingAsync(
        LoginOutput output,
        string expectedSessionId,
        bool requireValidation,
        CancellationToken cancellationToken)
    {
        if (tokens is null)
        {
            AdminException.ThrowIf(requireValidation, ErrorCode.TokenInvalid);
            return;
        }

        var result = await tokens.ValidateAccessTokenAsync(output.AccessToken, cancellationToken);
        if (!result.IsSupported)
        {
            AdminException.ThrowIf(requireValidation, ErrorCode.TokenInvalid);
            return;
        }

        AdminException.ThrowIf(
            result.Subject is null
            || result.Subject.UserId != output.UserId
            || !string.Equals(result.Subject.SessionId, expectedSessionId, StringComparison.Ordinal),
            ErrorCode.TokenInvalid);
    }

    /// <summary>兑换被拒绝或中断时，按已确认的用户归属幂等吊销仍未吊销的会话，避免残留幽灵在线记录。</summary>
    protected virtual async Task TryRevokeRejectedSessionAsync(ExternalAuthTicket ticket)
    {
        try
        {
            var sessionId = await ResolveOwnedSessionIdAsync(ticket);
            if (!string.IsNullOrWhiteSpace(sessionId))
                await sessions.RevokeAsync(sessionId);
        }
        catch
        {
            // 清理失败不得掩盖原始业务拒绝或取消异常
        }
    }

    /// <summary>解析并校验待清理会话确实归属本次签发（内置实现经 <see cref="ISessionService"/> 核验刷新令牌映射与会话归属，自定义实现按令牌归属+活跃态回退）。</summary>
    protected virtual async Task<string?> ResolveOwnedSessionIdAsync(ExternalAuthTicket ticket)
    {
        var expectedUserId = ticket.UserId > 0 ? ticket.UserId : ticket.Output.UserId;
        if (expectedUserId <= 0) return null;

        var lookup = await sessions.ResolveOwnedSessionIdAsync(
            expectedUserId,
            ticket.Output.RefreshToken,
            ticket.SessionId,
            requireUnrevoked: true,
            CancellationToken.None);
        if (lookup.IsSupported)
            return lookup.SessionId;

        if (tokens is not null)
        {
            var tokenValidation = await tokens.ValidateAccessTokenAsync(ticket.Output.AccessToken, CancellationToken.None);
            if (tokenValidation.IsSupported)
            {
                if (tokenValidation.Subject is not { } subject
                    || subject.UserId != expectedUserId
                    || string.IsNullOrWhiteSpace(subject.SessionId))
                    return null;
                if (!string.IsNullOrWhiteSpace(ticket.SessionId)
                    && !string.Equals(ticket.SessionId, subject.SessionId, StringComparison.Ordinal))
                    return null;
                return await sessions.IsActiveAsync(subject.SessionId) ? subject.SessionId : null;
            }
        }

        var fallbackSessionId = !string.IsNullOrWhiteSpace(ticket.SessionId)
            ? ticket.SessionId
            : ExternalAuthSessionTracker.TryTake(expectedUserId, ticket.Output.AccessToken, ticket.Output.RefreshToken);
        if (!string.IsNullOrWhiteSpace(fallbackSessionId) && await sessions.IsActiveAsync(fallbackSessionId))
            return fallbackSessionId;

        return null;
    }

    /// <summary>按会话服务或访问令牌反查本次签发对应的会话标识。</summary>
    protected virtual async Task<string?> ResolveSessionIdAsync(
        LoginOutput output,
        long expectedUserId,
        CancellationToken cancellationToken)
    {
        var trackedSessionId = ExternalAuthSessionTracker.TryTake(expectedUserId, output.AccessToken, output.RefreshToken);
        var lookup = await sessions.ResolveOwnedSessionIdAsync(
            expectedUserId,
            output.RefreshToken,
            expectedSessionId: null,
            requireUnrevoked: false,
            cancellationToken);
        if (lookup.IsSupported)
            return lookup.SessionId;

        if (tokens is not null && !string.IsNullOrWhiteSpace(output.AccessToken))
        {
            var tokenValidation = await tokens.ValidateAccessTokenAsync(output.AccessToken, cancellationToken);
            if (tokenValidation.IsSupported)
            {
                return tokenValidation.Subject is { } subject
                    && (expectedUserId <= 0 || subject.UserId == expectedUserId)
                    && !string.IsNullOrWhiteSpace(subject.SessionId)
                    ? subject.SessionId
                    : null;
            }
        }

        return trackedSessionId;
    }

    /// <summary>生成 256 位随机 base64url 一次性票据（仅用 BCL，不引入额外依赖）。</summary>
    protected virtual string GenerateTicket()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static ExternalAuthTicket CloneTicket(ExternalAuthTicket source) => new()
    {
        Provider = source.Provider,
        UserId = source.UserId,
        SessionId = source.SessionId,
        IsLegacyPayload = source.IsLegacyPayload,
        Output = source.Output with { },
    };

    private static ExternalAuthTicket WrapLegacyOutput(LoginOutput legacy) => new()
    {
        Provider = "",
        UserId = legacy.UserId,
        Output = legacy,
        IsLegacyPayload = true,
    };

    private static bool HasPropertyIgnoreCase(JsonElement element, string name)
    {
        foreach (var prop in element.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
