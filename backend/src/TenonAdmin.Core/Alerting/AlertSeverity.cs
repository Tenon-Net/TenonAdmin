namespace TenonAdmin.Core;

/// <summary>外部告警严重级别。</summary>
public enum AlertSeverity
{
    /// <summary>提示信息。</summary>
    Info = 1,

    /// <summary>告警（需关注，如进入人工待核对）。</summary>
    Warning = 2,

    /// <summary>错误（如可靠投递失败或重试耗尽）。</summary>
    Error = 3,

    /// <summary>严重故障（如定时任务连续失败转入 Panic）。</summary>
    Critical = 4,
}
