namespace TenonAdmin.Workflow;

/// <summary>挂载点共用当前命令的数据库事务，必须顺序执行，异常交由事务所有者处理。</summary>
internal sealed class WorkflowFormBinders(IEnumerable<IWorkflowFormBinder> binders) : IWorkflowFormBinder
{
    public Task ValidateOnStartAsync(WfFormBindContext context, CancellationToken cancellationToken) =>
        InvokeAsync(context, b => b.ValidateOnStartAsync(context, cancellationToken));

    public Task OnTaskReturnedAsync(WfFormBindContext context, string targetNodeId, CancellationToken cancellationToken) =>
        InvokeAsync(context, b => b.OnTaskReturnedAsync(context, targetNodeId, cancellationToken));

    public Task OnInstanceResubmittingAsync(WfFormBindContext context, CancellationToken cancellationToken) =>
        InvokeAsync(context, b => b.OnInstanceResubmittingAsync(context, cancellationToken));

    public Task OnNodeApprovedAsync(WfFormBindContext context, CancellationToken cancellationToken) =>
        InvokeAsync(context, b => b.OnNodeApprovedAsync(context, cancellationToken));

    public Task OnInstanceCompletedAsync(WfFormBindContext context, CancellationToken cancellationToken) =>
        InvokeAsync(context, b => b.OnInstanceCompletedAsync(context, cancellationToken));

    private async Task InvokeAsync(WfFormBindContext context, Func<IWorkflowFormBinder, Task> invoke)
    {
        foreach (var binder in binders)
            if (binder.CanHandle(context))
                await invoke(binder);
    }
}
