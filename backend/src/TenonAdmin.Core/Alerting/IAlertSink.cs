namespace TenonAdmin.Core;

/// <summary>
/// 通用外部告警出口抽象（集合注册：<c>TryAddEnumerable</c>）。
/// <para>内置任务 Panic 告警与集成投递告警在保留站内信/邮件/日志的同时，均会遍历已注册的 <see cref="IAlertSink"/>
/// （逐个隔离异常，不阻断主流程）。安装 <c>TenonAdmin.Alerting.Webhook</c> 或前置注册自定义实现即可接出。</para>
/// </summary>
public interface IAlertSink
{
    /// <summary>发送一条告警消息。</summary>
    Task SendAsync(AlertMessage message, CancellationToken cancellationToken = default);
}
