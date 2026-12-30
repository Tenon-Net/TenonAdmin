using TenonAdmin.Core;

namespace TenonAdmin.Workflow;

/// <summary>
/// 移动端免登分享审批服务：管理个人偏好、资格判定、凭证签发/校验/解锁/决断、手动发送及管理端治理。
/// 消费方在定制 <see cref="IWorkflowNotifier"/> 时可注入本接口查询 <see cref="EvaluateEligibilityAsync"/>
/// 并按需调用 <see cref="IssueAsync"/> 自行编排消息模板（合发一条或拆两条）。
/// </summary>
public interface IWfMobileApprovalService
{
    Task<WfMobileUserPrefOutput> GetPreferenceAsync(
        long userId,
        CancellationToken cancellationToken = default);

    Task<WfMobileUserPrefOutput> SetPreferenceAsync(
        long userId,
        bool enabled,
        CancellationToken cancellationToken = default);

    Task<WfMobileEligibilityOutput> EvaluateEligibilityAsync(
        long taskId,
        long userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 服务端签发单任务凭证（同时作废该任务 + 办理人此前的活跃旧链）；返回的明文链接与提取码仅限通知编排层使用。
    /// 默认实现忽略 <paramref name="baseUrlOverride"/>，强制使用已校验的 <see cref="MobileApprovalOptions.PublicBaseUrl"/>。
    /// </summary>
    Task<WfMobileShareIssuedSecret> IssueAsync(
        long taskId,
        long userId,
        long? issuedByUserId = null,
        string? baseUrlOverride = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 由已登录用户触发投递（通过 <see cref="IWfMobileShareDelivery"/> 直达审批人本人，不回显链接或提取码）。
    /// 默认实现忽略不可信的 <paramref name="requestBaseUrl"/>，强制使用已校验的 <see cref="MobileApprovalOptions.PublicBaseUrl"/>。
    /// </summary>
    Task<WfMobileShareSendOutput> SendAsync(
        WfMobileShareSendInput input,
        long callerUserId,
        string? requestBaseUrl = null,
        CancellationToken cancellationToken = default);

    /// <summary>匿名读取分享信封（未解锁仅返脱敏提示；解锁后按实时状态返待审批卡片或精简回执）。</summary>
    Task<WfMobileEnvelopeOutput> GetEnvelopeAsync(
        string? rawToken,
        string? rawUnlockTicket,
        CancellationToken cancellationToken = default);

    /// <summary>校验 4 位提取码并签发当前浏览器短时解锁票据；连续输错达上限立即锁定作废。</summary>
    Task<WfMobileUnlockOutput> UnlockAsync(
        string? rawToken,
        string? accessCode,
        CancellationToken cancellationToken = default);

    /// <summary>凭有效分享令牌 + 解锁票据执行 approve / reject / return，沿用既有工作流服务语义与审计。</summary>
    Task<WfMobileEnvelopeOutput> DecideAsync(
        string? rawToken,
        string? rawUnlockTicket,
        WfMobileDecideInput input,
        Action<long, long>? onAuthenticatedActor = null,
        CancellationToken cancellationToken = default);

    /// <summary>管理端分页查询分享链接（自动继承 <c>WfInstance</c> 机构数据范围）。</summary>
    Task<PagedList<WfMobileShareItemOutput>> PageLinksAsync(
        WfMobileSharePageInput input,
        CancellationToken cancellationToken = default);

    /// <summary>管理端一键作废分享链接（自动继承 <c>WfInstance</c> 机构数据范围）。</summary>
    Task RevokeAsync(
        long id,
        long callerUserId,
        CancellationToken cancellationToken = default);
}
