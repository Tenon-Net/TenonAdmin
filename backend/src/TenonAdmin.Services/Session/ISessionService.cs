using TenonAdmin.Core;

namespace TenonAdmin.Services;

/// <summary>
/// <see cref="ISessionService.ValidateRefreshTokenBindingAsync"/> 的结构化核验结果。
/// </summary>
/// <param name="IsSupported">当前 <see cref="ISessionService"/> 是否实现基于刷新令牌的强绑定校验（未覆写默认方法时为 <c>false</c>）。</param>
/// <param name="IsValid">强绑定与活跃态核验是否通过。</param>
/// <param name="SessionId">关联的会话标识。</param>
public readonly record struct SessionRefreshTokenBindingResult(
    bool IsSupported,
    bool IsValid,
    string? SessionId)
{
    /// <summary>自定义 <see cref="ISessionService"/> 未覆写刷新令牌绑定核验能力。</summary>
    public static SessionRefreshTokenBindingResult Unsupported => new(false, false, null);

    /// <summary>刷新令牌不存在、已轮换/失效、用户不匹配或对应会话无效。</summary>
    public static SessionRefreshTokenBindingResult Invalid => new(true, false, null);

    /// <summary>刷新令牌与会话归属/活跃态校验通过。</summary>
    public static SessionRefreshTokenBindingResult Valid(string sessionId) => new(true, true, sessionId);
}

/// <summary>
/// <see cref="ISessionService.ResolveOwnedSessionIdAsync"/> 的结构化查找结果。
/// </summary>
/// <param name="IsSupported">当前 <see cref="ISessionService"/> 是否实现归属会话解析（未覆写默认方法时为 <c>false</c>）。</param>
/// <param name="SessionId">确认归属目标用户的会话标识；不存在或已不符合条件时为 <c>null</c>。</param>
public readonly record struct OwnedSessionLookupResult(bool IsSupported, string? SessionId)
{
    /// <summary>自定义 <see cref="ISessionService"/> 未覆写归属会话解析能力。</summary>
    public static OwnedSessionLookupResult Unsupported => new(false, null);

    /// <summary>找到归属当前用户的目标会话。</summary>
    public static OwnedSessionLookupResult Found(string sessionId) => new(true, sessionId);

    /// <summary>未找到归属当前用户的目标会话（或与预期刷新令牌不一致）。</summary>
    public static OwnedSessionLookupResult NotFound => new(true, null);
}

/// <summary>
/// 会话与刷新令牌服务(设计 §15)——登录建会话、每请求校验活跃、刷新轮换 + 复用检测、登出/强退、在线列表。
/// <para>类 public、方法 virtual 便于覆写(设计 §5.3)。</para>
/// </summary>
public interface ISessionService
{
    /// <summary>登录成功后开会话:落库 + 落缓存 + 存刷新令牌哈希;按单端/限并发策略吊销旧会话。</summary>
    Task OpenAsync(SysUser user, string sessionId, TokenPair pair);

    /// <summary>会话是否活跃(数据库校验吊销与有效期，缓存辅助活动时间)。强退/登出/过期后即为 false。</summary>
    Task<bool> IsActiveAsync(string sessionId);

    /// <summary>
    /// 校验会话归属和有效性，保持网页活动时间不变。
    /// 自定义会话服务未实现此能力时拒绝依赖该会话的授权。
    /// </summary>
    Task<bool> IsActiveWithoutTouchAsync(long userId, string sessionId) => Task.FromResult(false);

    /// <summary>用刷新令牌换发新令牌对:校验 + 轮换(旧置 Used)+ 复用检测(重放整会话吊销)。失败抛 40007。</summary>
    Task<RefreshedSession> RefreshAsync(string refreshToken);

    /// <summary>吊销会话(登出 / 强退):标记会话与其刷新令牌失效 + 清缓存。原访问令牌下次请求即 401。</summary>
    Task RevokeAsync(string sessionId);

    /// <summary>吊销某用户的<b>全部</b>活跃会话(停用/删除用户时调用),使其持有的所有访问令牌下次请求即 401。</summary>
    Task RevokeAllForUserAsync(long userId);

    /// <summary>
    /// 吊销某用户的活跃会话,但保留 <paramref name="exceptSessionId"/>(若非空)——自助改密等场景下,
    /// 当前会话应保留以便本次 HTTP 请求正常返回,由前端据此自愿登出;其余会话立即失效。
    /// <para>默认实现直接吊销全部(不排除任何会话),使既有第三方 <see cref="ISessionService"/> 实现无需改动即可编译;
    /// 内置 <see cref="SessionService"/> 覆写为精确排除。</para>
    /// </summary>
    Task RevokeAllForUserExceptAsync(long userId, string? exceptSessionId) => RevokeAllForUserAsync(userId);

    /// <summary>在线会话分页(活跃且未过期)。</summary>
    Task<PagedList<OnlineSessionItem>> ListOnlineAsync(SessionPageInput input);

    /// <summary>
    /// 按刷新令牌（及可选预期会话标识）校验会话归属、活跃态与刷新令牌绑定。
    /// <para>默认返回 <see cref="SessionRefreshTokenBindingResult.Unsupported"/> 以保持外部自定义会话存储替换
    /// <see cref="ISessionService"/> 的向后兼容；内置 <see cref="SessionService"/> 已覆写实现严格落库核验。</para>
    /// </summary>
    Task<SessionRefreshTokenBindingResult> ValidateRefreshTokenBindingAsync(
        long expectedUserId,
        string refreshToken,
        string? expectedSessionId = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(SessionRefreshTokenBindingResult.Unsupported);

    /// <summary>
    /// 按刷新令牌或候选会话标识解析确实归属指定用户的会话标识。
    /// <para>默认返回 <see cref="OwnedSessionLookupResult.Unsupported"/> 以兼容自定义 <see cref="ISessionService"/> 实现。</para>
    /// </summary>
    Task<OwnedSessionLookupResult> ResolveOwnedSessionIdAsync(
        long expectedUserId,
        string? refreshToken,
        string? expectedSessionId = null,
        bool requireUnrevoked = true,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(OwnedSessionLookupResult.Unsupported);
}
