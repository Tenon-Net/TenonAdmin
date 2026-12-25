namespace TenonAdmin.Workflow;

/// <summary>
/// 移动端审批详情白名单摘要投影 SPI（默认实现 <see cref="DefaultWfMobileSummaryProvider"/>）。
/// 内置动态表单按当前节点字段权限自动投影；接入自定义业务表单（<c>FormComponent</c>）的消费方
/// 可在 <c>AddTenonAdminWorkflow()</c> 前注册本接口，按 <see cref="WfMobileSummaryContext.BusinessKey"/> 返回只读摘要卡片。
/// </summary>
public interface IWfMobileSummaryProvider
{
    /// <summary>构建解锁后展示给指定审批人的只读摘要字段与可预览附件列表。</summary>
    Task<WfMobileSummaryProjection> BuildAsync(
        WfMobileSummaryContext context,
        CancellationToken cancellationToken = default);
}

public sealed record WfMobileSummaryContext
{
    public required WfInstance Instance { get; init; }
    public required WfTask Task { get; init; }
    public required WfModel Model { get; init; }
    public required WfNode Node { get; init; }
    public required long UserId { get; init; }
    public long DefinitionId { get; init; }
    public string DefinitionName { get; init; } = "";
    public string? BusinessKey { get; init; }
    public string? VisibleVariablesJson { get; init; }
}

public sealed record WfMobileSummaryProjection
{
    public IReadOnlyList<WfMobileSummaryFieldOutput> Fields { get; init; } = [];
    public IReadOnlyList<WfMobileAttachmentOutput> Attachments { get; init; } = [];
}

public sealed record WfMobileSummaryFieldOutput
{
    public string Key { get; init; } = "";
    public string Label { get; init; } = "";
    public string Value { get; init; } = "";
    /// <summary>text | money | number | date | select | user</summary>
    public string Kind { get; init; } = "text";
}

public sealed record WfMobileAttachmentOutput
{
    public long Id { get; init; }
    public string FieldLabel { get; init; } = "";
    public string OriginalName { get; init; } = "";
    public string Extension { get; init; } = "";
    public long SizeBytes { get; init; }
    /// <summary>image | pdf | null（不可安全内联预览时为空）</summary>
    public string? PreviewKind { get; init; }
    public string? ViewUrl { get; init; }
}
