namespace TenonAdmin.Services;

/// <summary>
/// 外部登录一次性兑换票据的缓存载荷。
/// <para>记录所属 <see cref="Provider"/>、目标用户 <see cref="UserId"/>、关联会话 <see cref="SessionId"/> 与登录结果
/// <see cref="Output"/>，用于兑换阶段二次校验策略与账号/提供方状态。</para>
/// </summary>
public class ExternalAuthTicket
{
    /// <summary>外部登录提供方编码（如 <c>github</c>/<c>feishu</c>）；升级前遗留的旧格式票据可能为空</summary>
    public string Provider { get; set; } = "";

    /// <summary>目标本地用户 Id</summary>
    public long UserId { get; set; }

    /// <summary>签发时建立的会话标识（用于兑换校验与拒绝时清理未兑换会话）</summary>
    public string? SessionId { get; set; }

    /// <summary>回调阶段通过认证后签发的登录出参</summary>
    public LoginOutput Output { get; set; } = null!;

    /// <summary>是否反序列化自升级前的纯 <see cref="LoginOutput"/> 缓存格式</summary>
    public bool IsLegacyPayload { get; set; }
}

/// <summary>
/// 外部登录一次性票据签发与兑换服务。
/// <para>默认实现由 <see cref="ServicesSetup"/> 以 <c>TryAddScoped</c> 注册；
/// 消费方可在 <c>AddTenonAdmin()</c> 之前替换本服务，或覆写 <see cref="IAuthService.CompleteExternalTicketExchangeAsync"/>，
/// 以单点拦截全部 <c>POST /api/v1/auth/external/exchange</c> 请求。</para>
/// </summary>
public interface IExternalAuthTicketService
{
    /// <summary>为已通过外部登录认证的结果签发一次性票据并写入缓存。</summary>
    Task<string> IssueAsync(string provider, LoginOutput output, TimeSpan ttl, CancellationToken cancellationToken = default);

    /// <summary>一次性消费票据并校验策略、提供方、用户与会话状态，返回待交付的登录结果。</summary>
    Task<LoginOutput> ExchangeAsync(string ticket, CancellationToken cancellationToken = default);
}
