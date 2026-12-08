using Microsoft.Extensions.Logging;
using TenonAdmin.Core;

namespace TenonAdmin.Integration;

/// <summary>默认告警出口:结构化 Warning 日志(日志平台据此告警)。</summary>
public class LoggingDeliveryAlertSink(ILogger<LoggingDeliveryAlertSink> logger) : IDeliveryAlertSink
{
    /// <inheritdoc />
    public virtual Task NotifyAsync(DeliveryAlert alert, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(alert);
        logger.LogWarning("可靠投递需要人工处理:{DeliveryKey}(Id={DeliveryId},适配器 {Adapter},操作 {Operation})进入 {Status},原因 {Reason}",
            alert.DeliveryKey, alert.DeliveryId, alert.Adapter, alert.Operation, alert.Status, alert.Reason);
        return Task.CompletedTask;
    }
}

/// <summary>把告警分发给全部出口;单个出口失败只记错误日志,不影响投递状态与其他出口。</summary>
public class DeliveryAlertPublisher(IEnumerable<IDeliveryAlertSink> sinks, TimeProvider time, ILogger<DeliveryAlertPublisher> logger)
{
    /// <summary>记录进入需要人工处理的状态后调用。</summary>
    public virtual async Task PublishAsync(IntegrationDelivery row, DeliveryTransition transition, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(transition);
        if (!transition.NeedsAttention) return;
        var alert = new DeliveryAlert(row.Id, row.DeliveryKey, row.Adapter, row.Operation, transition.Status,
            transition.Reason ?? transition.LastError, time.GetUtcNow());
        foreach (var sink in sinks)
        {
            try
            {
                await sink.NotifyAsync(alert, cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogError("投递告警出口 {Sink} 失败。DeliveryKey={DeliveryKey} ExceptionType={ExceptionType}",
                    sink.GetType().Name, row.DeliveryKey, ex.GetType().Name);
            }
        }
    }
}

/// <summary>
/// 投递告警桥接器：把可靠投递告警转发给所有已注册的通用 <see cref="IAlertSink"/>。
/// </summary>
public class AlertSinkDeliveryBridge(IEnumerable<IAlertSink> sinks, ILogger<AlertSinkDeliveryBridge> logger) : IDeliveryAlertSink
{
    /// <inheritdoc />
    public virtual async Task NotifyAsync(DeliveryAlert alert, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(alert);
        var message = MapAlert(alert);

        foreach (var sink in sinks)
        {
            try
            {
                await sink.SendAsync(message, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError("通用告警通道 {Sink} 处理投递告警失败。DeliveryKey={DeliveryKey} ExceptionType={ExceptionType}",
                    sink.GetType().Name, alert.DeliveryKey, ex.GetType().Name);
            }
        }
    }

    /// <summary>将投递告警映射为通用 <see cref="AlertMessage"/>。</summary>
    protected virtual AlertMessage MapAlert(DeliveryAlert alert)
    {
        var severity = alert.Status is DeliveryStatus.Failed or DeliveryStatus.Exhausted
            ? AlertSeverity.Error
            : AlertSeverity.Warning;
        var reasonPart = string.IsNullOrWhiteSpace(alert.Reason) ? "" : $"\n原因:{alert.Reason}";
        var body = $"投递任务 {alert.DeliveryKey}（Id={alert.DeliveryId}，适配器 {alert.Adapter}，操作 {alert.Operation}）进入状态 {alert.Status}{reasonPart}";

        return new AlertMessage(
            Category: "integration.delivery",
            Title: $"可靠投递告警:{alert.Adapter}/{alert.Operation}",
            Body: body,
            Severity: severity,
            SourceKey: alert.DeliveryKey,
            OccurredAt: alert.OccurredAt,
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["deliveryId"] = alert.DeliveryId.ToString(),
                ["deliveryKey"] = alert.DeliveryKey,
                ["adapter"] = alert.Adapter,
                ["operation"] = alert.Operation,
                ["status"] = alert.Status.ToString(),
            });
    }
}
