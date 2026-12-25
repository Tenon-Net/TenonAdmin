using TenonAdmin.Core;

namespace TenonAdmin.Workflow;

/// <summary>当前用户手机免登审批偏好出参。</summary>
public sealed record WfMobileUserPrefOutput
{
    /// <summary>宿主是否开启了移动端免登分享审批能力。</summary>
    public bool HostEnabled { get; init; }

    /// <summary>当前用户是否启用了接收手机免登审批链接与提取码。</summary>
    public bool UserEnabled { get; init; }
}

/// <summary>更新个人手机免登审批偏好入参。</summary>
public sealed record WfMobileUserPrefInput
{
    public bool Enabled { get; init; }
}

/// <summary>指定任务 + 办理人的移动端免登资格判定结果（供消费方定制通知分流）。</summary>
public sealed record WfMobileEligibilityOutput
{
    public bool HostEnabled { get; init; }
    public bool NodeAllowed { get; init; }
    public bool UserEnabled { get; init; }
    public bool IsPendingActor { get; init; }
    public bool Eligible { get; init; }
}

/// <summary>服务端签发结果（含明文链接与提取码，仅供消费方通知编排使用，严禁透传至发起人 HTTP 响应）。</summary>
public sealed record WfMobileShareIssuedSecret
{
    public required long ShareLinkId { get; init; }
    public required WfMobileShareDeliveryContext DeliveryContext { get; init; }
}

/// <summary>手动发送/催发移动端审批链接入参。</summary>
public sealed record WfMobileShareSendInput
{
    public long InstanceId { get; init; }
    public long? TaskId { get; init; }
    public long? UserId { get; init; }
}

/// <summary>手动发送结果（仅返回脱敏接收人与到期时间，绝不回显链接或提取码）。</summary>
public sealed record WfMobileShareSendOutput
{
    public int SentCount { get; init; }
    public IReadOnlyList<string> MaskedRecipients { get; init; } = [];
    public DateTime ExpiresAtUtc { get; init; }
}

/// <summary>管理端分享链接分页查询。</summary>
public sealed record WfMobileSharePageInput : PageInputBase
{
    public long? InstanceId { get; init; }
    public WfMobileShareStatus? Status { get; init; }
}

/// <summary>管理端作废分享链接入参。</summary>
public sealed record WfMobileShareRevokeInput
{
    public long Id { get; init; }
}

/// <summary>管理端分享链接列表项（不含任何令牌/提取码/哈希）。</summary>
public sealed record WfMobileShareItemOutput
{
    public long Id { get; init; }
    public long InstanceId { get; init; }
    public long TaskId { get; init; }
    public long UserId { get; init; }
    public string? AssigneeName { get; init; }
    public string NodeId { get; init; } = "";
    public string? NodeName { get; init; }
    public string DefinitionName { get; init; } = "";
    public string? BusinessKey { get; init; }
    public WfMobileShareStatus Status { get; init; }
    public int FailedVerifyCount { get; init; }
    public DateTime ExpiresAtUtc { get; init; }
    public DateTime? UnlockedAtUtc { get; set; }
    public DateTime? ConsumedAtUtc { get; init; }
    public WfTaskAction? ConsumedAction { get; init; }
    public DateTime? RevokedAtUtc { get; init; }
    public DateTime CreateTime { get; init; }
}

/// <summary>解锁请求入参（分享链接 URL 凭证经请求头 X-Wf-Share-Token 传递）。</summary>
public sealed record WfMobileUnlockInput
{
    public string? AccessCode { get; init; }
}

/// <summary>解锁成功出参：返回当前浏览器短时票据及已解锁信封内容。</summary>
public sealed record WfMobileUnlockOutput
{
    public required string UnlockTicket { get; init; }
    public required DateTime UnlockExpiresAtUtc { get; init; }
    public required WfMobileEnvelopeOutput Envelope { get; init; }
}

/// <summary>移动端审批决断入参（approve / reject / return）。</summary>
public sealed record WfMobileDecideInput
{
    /// <summary>动作：approve | reject | return</summary>
    public string Action { get; init; } = "";
    public string? Comment { get; init; }
    public string? TargetNodeId { get; init; }
    public string? RequestId { get; init; }
}

/// <summary>
/// 公开移动端信封读取出参。
/// <para>未解锁（<c>locked</c>）与异常态（<c>disabled/invalid/expired/revoked/lockedOut</c>）绝不下发金额、表单明细与附件。</para>
/// </summary>
public sealed record WfMobileEnvelopeOutput
{
    /// <summary>disabled | invalid | expired | revoked | lockedOut | locked | pending | receipt</summary>
    public required string State { get; init; }
    public string? DefinitionName { get; init; }
    public string? NodeName { get; init; }
    public string? MaskedAssigneeName { get; init; }
    public DateTime? ExpiresAtUtc { get; init; }
    public int? AttemptsLeft { get; init; }
    public WfMobilePendingDetailOutput? Pending { get; init; }
    public WfMobileReceiptOutput? Receipt { get; init; }
}

/// <summary>解锁后的待审批卡片详情（仅白名单可见字段 + 安全签名预览附件）。</summary>
public sealed record WfMobilePendingDetailOutput
{
    public long InstanceId { get; init; }
    public long TaskId { get; init; }
    public string DefinitionName { get; init; } = "";
    public string? BusinessKey { get; init; }
    public string NodeName { get; init; } = "";
    public string? StarterName { get; init; }
    public DateTime TaskCreateTime { get; init; }
    public DateTime? DueTime { get; init; }
    public IReadOnlyList<WfMobileSummaryFieldOutput> SummaryFields { get; init; } = [];
    public IReadOnlyList<WfMobileAttachmentOutput> Attachments { get; init; } = [];
    /// <summary>当前节点存在尚未填写的必填可编辑内置表单字段时为 true，移动端提示回桌面端办理。</summary>
    public bool RequiresDesktopForm { get; init; }
    public bool CanApprove { get; init; }
    public bool CanReturn { get; init; }
    public bool CanReject { get; init; }
    public WfReturnPolicy? ReturnPolicy { get; init; }
    public IReadOnlyList<WfMobileReturnTargetOutput> ReturnTargets { get; init; } = [];
    public WfButtonLabels? ButtonLabels { get; init; }
}

public sealed record WfMobileReturnTargetOutput
{
    public string NodeId { get; init; } = "";
    public string NodeName { get; init; } = "";
}

/// <summary>解锁后的已流转/已处理精简回执（不包含多余历史或敏感表单明细）。</summary>
public sealed record WfMobileReceiptOutput
{
    /// <summary>actedByMe | handledByOther | returned | instanceClosed</summary>
    public required string Outcome { get; init; }
    public WfTaskAction? MyAction { get; init; }
    public DateTime? ActedAt { get; init; }
    public string? MyComment { get; init; }
    public WfInstanceStatus InstanceStatus { get; init; }
    public string? CurrentNodeSummary { get; init; }
}
