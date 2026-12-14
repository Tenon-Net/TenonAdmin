namespace TenonAdmin.Workflow;

/// <summary>
/// 业务表单挂载点。引擎按注册顺序在同一事务内调用匹配的实现，异常中断命令。
/// 包内默认 <see cref="NoOpWorkflowFormBinder"/>,经 <c>TryAdd</c> 注册,可整体替换。
/// </summary>
public interface IWorkflowFormBinder
{
    /// <summary>是否处理本次事件。旧实现默认处理所有实例。</summary>
    bool CanHandle(WfFormBindContext context) => true;

    /// <summary>退回后、等待重提前。上下文的节点是退回来源。</summary>
    Task OnTaskReturnedAsync(WfFormBindContext context, string targetNodeId, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    /// <summary>重提通过校验并领取令牌后、重新进入起点前。</summary>
    Task OnInstanceResubmittingAsync(WfFormBindContext context, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    /// <summary>审批节点通过并即将推进。会签未满票时不触发。</summary>
    Task OnNodeApprovedAsync(WfFormBindContext context, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    /// <summary>发起前校验业务单据(失败抛 <see cref="TenonAdmin.Core.AdminException"/>)。</summary>
    Task ValidateOnStartAsync(WfFormBindContext context, CancellationToken cancellationToken = default);

    /// <summary>实例完结后回写业务状态(通过/拒绝等)。</summary>
    Task OnInstanceCompletedAsync(WfFormBindContext context, CancellationToken cancellationToken = default);
}

/// <summary>表单挂载点上下文。</summary>
public sealed class WfFormBindContext
{
    public long? DefinitionId { get; init; }
    public long? ActorUserId { get; init; }
    public string? Comment { get; init; }
    public string? NodeId { get; init; }
    public required long InstanceId { get; init; }
    public required long DefinitionVersionId { get; init; }
    public string? BusinessKey { get; init; }
    public string? VariablesJson { get; init; }
    public required WfInstanceStatus Status { get; init; }
    public required long StarterUserId { get; init; }
}

/// <summary>默认空操作挂载点。</summary>
public class NoOpWorkflowFormBinder : IWorkflowFormBinder
{
    /// <inheritdoc />
    public virtual bool CanHandle(WfFormBindContext context) => true;

    /// <inheritdoc />
    public virtual Task OnTaskReturnedAsync(WfFormBindContext context, string targetNodeId, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    /// <inheritdoc />
    public virtual Task OnInstanceResubmittingAsync(WfFormBindContext context, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    /// <inheritdoc />
    public virtual Task OnNodeApprovedAsync(WfFormBindContext context, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    /// <inheritdoc />
    public virtual Task ValidateOnStartAsync(WfFormBindContext context, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    /// <inheritdoc />
    public virtual Task OnInstanceCompletedAsync(WfFormBindContext context, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}
