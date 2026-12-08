namespace TenonAdmin.Core;

/// <summary>
/// 外部告警消息契约（用于后台任务 Panic、可靠投递告警等出口统一推送，零第三方依赖）。
/// </summary>
/// <param name="Category">告警分类（例如 <c>job.panic</c>、<c>integration.delivery</c>），供接收通道按分类过滤。</param>
/// <param name="Title">告警标题。</param>
/// <param name="Body">告警正文（纯文本描述，不应包含密钥或敏感凭据）。</param>
/// <param name="Severity">严重级别。</param>
/// <param name="SourceKey">可选来源业务键（如任务编码或投递幂等键）。</param>
/// <param name="OccurredAt">可选触发时间（UTC）。</param>
/// <param name="Metadata">可选附加结构化上下文字段（键/值均为短文本）。</param>
public sealed record AlertMessage(
    string Category,
    string Title,
    string Body,
    AlertSeverity Severity = AlertSeverity.Warning,
    string? SourceKey = null,
    DateTimeOffset? OccurredAt = null,
    IReadOnlyDictionary<string, string>? Metadata = null);
