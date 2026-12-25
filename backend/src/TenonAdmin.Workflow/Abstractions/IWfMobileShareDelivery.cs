namespace TenonAdmin.Workflow;

/// <summary>
/// 移动端分享审批投递 SPI（默认邮件实现 <see cref="EmailWfMobileShareDelivery"/>）。
/// 消费方在 <c>AddTenonAdminWorkflow()</c> 之前注册同接口即可接管投递渠道（如企业微信、钉钉、短信模板），
/// 自行决定发一条（链接+提取码合发）还是两条（流转提醒 + 独立验证码消息）。
/// </summary>
public interface IWfMobileShareDelivery
{
    /// <summary>向绑定办理人投递单任务分享链接与 4 位提取码明文。</summary>
    Task DeliverAsync(WfMobileShareDeliveryContext context, CancellationToken cancellationToken = default);
}

/// <summary>投递上下文：含完整 H5 链接与 4 位提取码明文，仅在签发瞬间传递给投递实现，不持久化、不回显发起人。</summary>
public sealed record WfMobileShareDeliveryContext
{
    public required long ShareLinkId { get; init; }
    public required long InstanceId { get; init; }
    public required long TaskId { get; init; }
    public required long ActorId { get; init; }
    public required long UserId { get; init; }
    public string? AssigneeName { get; init; }
    public string? AssigneeEmail { get; init; }
    public string? AssigneePhone { get; init; }
    public long DefinitionId { get; init; }
    public string DefinitionName { get; init; } = "";
    public string? BusinessKey { get; init; }
    public string NodeId { get; init; } = "";
    public string? NodeName { get; init; }
    public long StarterUserId { get; init; }
    public string? StarterName { get; init; }
    public required string ShareToken { get; init; }
    public required string ShareUrl { get; init; }
    public required string AccessCode { get; init; }
    public required DateTime ExpiresAtUtc { get; init; }
    public bool IsManualReminder { get; init; }
}
