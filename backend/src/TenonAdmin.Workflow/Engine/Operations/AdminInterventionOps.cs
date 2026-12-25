using SqlSugar;
using TenonAdmin.Core;

namespace TenonAdmin.Workflow;

/// <summary>管理员干预共用的原因与目标校验。三条操作都要在历史里留下谁、做了什么、为什么。</summary>
internal static class AdminIntervention
{
    internal const int MaxReasonLength = 512;

    internal static string RequireReason(string? reason)
    {
        var text = reason?.Trim() ?? "";
        if (text.Length == 0)
            throw Denied("reasonRequired");
        if (text.Length > MaxReasonLength)
            throw Denied("reasonTooLong");
        return text;
    }

    internal static async Task RequireEnabledUserAsync(
        WfExecutionContext ctx,
        long userId,
        CancellationToken cancellationToken)
    {
        if (userId <= 0)
            throw Denied("targetRequired");

        var enabled = await ctx.Db.Queryable<TenonAdmin.Services.SysUser>()
            .Where(u => u.Id == userId && u.Enabled == true)
            .AnyAsync(cancellationToken);
        if (!enabled)
            throw Denied("userUnavailable");
    }

    internal static AdminException Denied(string reason) =>
        WorkflowErrorCode.Exception(
            WorkflowErrorCode.AdminInterventionNotAllowed,
            new Dictionary<string, object?> { ["reason"] = reason });

    internal static WfNotifyContext Notify(WfExecutionContext ctx, WfNode node, long? taskId = null) => new()
    {
        InstanceId = ctx.Instance.Id,
        DefinitionVersionId = ctx.Instance.DefinitionVersionId,
        TaskId = taskId,
        BusinessKey = ctx.Instance.BusinessKey,
        NodeId = node.Id,
        NodeName = node.Name,
        StarterUserId = ctx.Instance.StarterUserId,
        Status = ctx.Instance.Status,
    };

    internal static string NodeName(WfNode node) =>
        string.IsNullOrWhiteSpace(node.Name) ? node.Id : node.Name;

    internal static bool CanInterveneBlockedNode(WfNodeType type) =>
        type is WfNodeType.Approval or WfNodeType.Webhook or WfNodeType.AiDecision;

    internal static async Task EnsureNotReturnedAwaitingResubmitAsync(
        WfExecutionContext ctx,
        CancellationToken cancellationToken,
        bool hasOpenTask = false)
    {
        var tokens = await ctx.Db.Queryable<WfToken>()
            .Where(t => t.InstanceId == ctx.Instance.Id)
            .ToListAsync(cancellationToken);
        var lifecycle = await ctx.Db.Queryable<WfHistory>()
            .Where(h => h.InstanceId == ctx.Instance.Id
                        && (h.EventType == WfHistoryEventType.TaskReturned
                            || h.EventType == WfHistoryEventType.InstanceResubmitted))
            .OrderBy(h => h.Sequence, OrderByType.Asc)
            .OrderBy(h => h.CreateTime, OrderByType.Asc)
            .OrderBy(h => h.Id, OrderByType.Asc)
            .ToListAsync(cancellationToken);
        if (WfRuntimePause.IsReturnedAwaitingResubmit(lifecycle, tokens, hasOpenTask))
            throw Denied("returnedAwaitingResubmit");
    }

    internal static async Task EnsureNoActiveExecutionAsync(
        WfExecutionContext ctx,
        CancellationToken cancellationToken)
    {
        var hasActiveExecution = await ctx.Db.Queryable<WfNodeExecution>()
            .Where(e => e.InstanceId == ctx.Instance.Id
                        && e.TokenId == ctx.Token.Id
                        && (e.Status == WfNodeExecutionStatus.Pending
                            || e.Status == WfNodeExecutionStatus.RetryScheduled
                            || e.Status == WfNodeExecutionStatus.Running))
            .AnyAsync(cancellationToken);
        if (hasActiveExecution)
            throw Denied("executionStillActive");
    }
}

/// <summary>
/// 管理员强制转办。管理员不必是当前办理人。
/// 已有待办:跳过 Pending/Waiting 审批人,换成目标用户,并通知两边。
/// 阻断节点没有待办:按指定用户补建一件或签待办,只通知新办理人。
/// </summary>
public class AdminForceTransferOp(long toUserId, string? reason) : IWfOperation
{
    private const int MaxTimeoutHours = 87_600;

    public virtual async Task ExecuteAsync(WfExecutionContext ctx, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var text = AdminIntervention.RequireReason(reason);
        await AdminIntervention.RequireEnabledUserAsync(ctx, toUserId, cancellationToken);

        var node = ctx.FindNode(ctx.Token.NodeId)
                   ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.ModelInvalid,
                       new Dictionary<string, object?> { ["nodeId"] = ctx.Token.NodeId });
        ctx.CurrentNode = node;

        // 已有待办时只抢任务版本,和同意/转办同一把锁,避免先锁 token 再锁任务与审批路径死锁。
        // 阻断节点没有待办,只能抢 token,占住后再复查一次,防止两个人各补一行。
        var task = await ctx.Db.Queryable<WfTask>()
            .Where(t => t.InstanceId == ctx.Instance.Id && t.TokenId == ctx.Token.Id)
            .FirstAsync(cancellationToken);
        if (task is null)
        {
            if (!AdminIntervention.CanInterveneBlockedNode(node.Type))
                throw AdminIntervention.Denied("notApprovalNode");
            await AdminIntervention.EnsureNotReturnedAwaitingResubmitAsync(ctx, cancellationToken);
            await AdminIntervention.EnsureNoActiveExecutionAsync(ctx, cancellationToken);
            await ctx.ClaimTokenAsync(WfTokenStatus.Active, cancellationToken);
            await AdminIntervention.EnsureNoActiveExecutionAsync(ctx, cancellationToken);
            task = await ctx.Db.Queryable<WfTask>()
                .Where(t => t.InstanceId == ctx.Instance.Id && t.TokenId == ctx.Token.Id)
                .FirstAsync(cancellationToken);
            if (task is null)
            {
                await CreateBlockedTaskAsync(ctx, node, text, cancellationToken);
                return;
            }
        }

        await ReassignExistingTaskAsync(ctx, node, task, text, cancellationToken);
    }

    private async Task ReassignExistingTaskAsync(
        WfExecutionContext ctx,
        WfNode node,
        WfTask task,
        string text,
        CancellationToken cancellationToken)
    {
        var active = await ctx.Db.Queryable<WfTaskActor>()
            .Where(a => a.TaskId == task.Id && a.ActorType == WfActorType.Approver
                        && (a.Status == WfActorStatus.Pending || a.Status == WfActorStatus.Waiting))
            .ToListAsync(cancellationToken);
        if (active.Any(a => a.UserId == toUserId))
        {
            throw WorkflowErrorCode.Exception(
                WorkflowErrorCode.AdminInterventionNotAllowed,
                new Dictionary<string, object?> { ["reason"] = "alreadyActor", ["toUserId"] = toUserId });
        }

        var claimed = await ctx.Db.Updateable<WfTask>()
            .SetColumns(t => new WfTask { Version = task.Version + 1 })
            .Where(t => t.Id == task.Id && t.Version == task.Version)
            .ExecuteCommandAsync(cancellationToken);
        if (claimed != 1)
        {
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.TaskConflict,
                new Dictionary<string, object?> { ["taskId"] = task.Id });
        }

        var actorIds = active.Select(a => a.Id).ToList();
        if (actorIds.Count > 0)
        {
            await ctx.Db.Updateable<WfTaskActor>()
                .SetColumns(a => new WfTaskActor { Status = WfActorStatus.Skipped })
                .Where(a => actorIds.Contains(a.Id)
                            && (a.Status == WfActorStatus.Pending || a.Status == WfActorStatus.Waiting))
                .ExecuteCommandAsync(cancellationToken);
        }

        var now = ctx.TimeProvider.GetLocalNow().DateTime;
        await ctx.Db.Insertable(new WfTaskActor
        {
            TaskId = task.Id,
            UserId = toUserId,
            ActorType = WfActorType.Approver,
            Status = WfActorStatus.Pending,
            Sort = 0,
            ActivatedTime = now,
        }).ExecuteCommandAsync(cancellationToken);

        await WriteTransferRecordAsync(ctx, node, task.Id, task.NodeVisitId, text, cancellationToken);

        var displaced = active.Select(a => a.UserId).Distinct().ToList();
        if (displaced.Count > 0)
        {
            ctx.PendingTaskRecalledNotifications.Add((
                AdminIntervention.Notify(ctx, node),
                task.Id,
                displaced));
        }

        ctx.NewAssigneeUserIds.Add(toUserId);
        ctx.PendingTaskAssignedNotifications.Add((AdminIntervention.Notify(ctx, node, task.Id), [toUserId]));
    }

    /// <summary>阻断节点没有 wf_task。按管理员指定的人补建,不再走空审批人策略。</summary>
    private async Task CreateBlockedTaskAsync(
        WfExecutionContext ctx,
        WfNode node,
        string text,
        CancellationToken cancellationToken)
    {
        var task = new WfTask
        {
            InstanceId = ctx.Instance.Id,
            NodeId = node.Id,
            TokenId = ctx.Token.Id,
            SignMode = WfSignMode.Any,
            Version = 0,
            DueTime = ResolveDueTime(ctx, node),
            NodeVisitId = ctx.Token.NodeVisitId,
        };
        await ctx.Db.Insertable(task).ExecuteCommandAsync(cancellationToken);

        var now = ctx.TimeProvider.GetLocalNow().DateTime;
        await ctx.Db.Insertable(new WfTaskActor
        {
            TaskId = task.Id,
            UserId = toUserId,
            ActorType = WfActorType.Approver,
            Status = WfActorStatus.Pending,
            Sort = 0,
            ActivatedTime = now,
        }).ExecuteCommandAsync(cancellationToken);

        await ctx.AppendHistoryAsync(
            WfHistoryEventType.TaskCreated,
            node.Id,
            new { taskId = task.Id, signMode = WfSignMode.Any.ToString() },
            cancellationToken);

        await WriteTransferRecordAsync(ctx, node, task.Id, task.NodeVisitId, text, cancellationToken);
        ctx.CreatedTaskId = task.Id;
        ctx.NewAssigneeUserIds.Add(toUserId);
        ctx.PendingTaskAssignedNotifications.Add((AdminIntervention.Notify(ctx, node, task.Id), [toUserId]));
    }

    private async Task WriteTransferRecordAsync(
        WfExecutionContext ctx,
        WfNode node,
        long taskId,
        long? nodeVisitId,
        string text,
        CancellationToken cancellationToken)
    {
        var nodeName = AdminIntervention.NodeName(node);
        await ctx.Db.Insertable(new WfHisTask
        {
            InstanceId = ctx.Instance.Id,
            NodeId = node.Id,
            NodeName = nodeName,
            TaskId = taskId,
            TokenId = ctx.Token.Id,
            UserId = ctx.ActorUserId ?? 0,
            Action = WfTaskAction.AdminTransfer,
            Comment = text,
            DurationMs = 0,
            TransferToUserId = toUserId,
            NodeVisitId = nodeVisitId,
        }).ExecuteCommandAsync(cancellationToken);

        await ctx.AppendHistoryAsync(
            WfHistoryEventType.AdminForceTransferred,
            node.Id,
            new
            {
                nodeId = node.Id,
                nodeName,
                action = "forceTransfer",
                reason = text,
                comment = text,
                toUserId,
                adminUserId = ctx.ActorUserId,
            },
            cancellationToken);
    }

    private static DateTime? ResolveDueTime(WfExecutionContext ctx, WfNode node)
    {
        if (node.Props?.Timeout is not { } timeout || timeout.Hours <= 0)
            return null;
        var hours = Math.Min(timeout.Hours, MaxTimeoutHours);
        return ctx.TimeProvider.GetLocalNow().DateTime.AddHours(hours);
    }
}

/// <summary>
/// 管理员终止。运行中的实例都能停,包括已经有人同意过的(发起人撤销不允许那种情况)。
/// 状态是 Terminated,清掉活跃待办,通知发起人完结,并通知原待办人刷新。
/// </summary>
public class AdminTerminateOp(string? reason) : IWfOperation
{
    public virtual async Task ExecuteAsync(WfExecutionContext ctx, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var text = AdminIntervention.RequireReason(reason);

        await ctx.ClaimInstanceAsync(WfInstanceStatus.Running, cancellationToken);

        var tasks = await ctx.Db.Queryable<WfTask>()
            .Where(t => t.InstanceId == ctx.Instance.Id)
            .ToListAsync(cancellationToken);
        var taskIds = tasks.Select(t => t.Id).ToList();
        var pending = taskIds.Count == 0
            ? []
            : await ctx.Db.Queryable<WfTaskActor>()
                .Where(a => taskIds.Contains(a.TaskId)
                            && a.ActorType == WfActorType.Approver
                            && (a.Status == WfActorStatus.Pending || a.Status == WfActorStatus.Waiting))
                .ToListAsync(cancellationToken);

        await ctx.WriteInstanceTerminalStatusAsync(WfInstanceStatus.Terminated, cancellationToken);
        await ParallelControlOps.CancelInstanceRuntimeAsync(ctx, "adminTerminated", cancellationToken);

        var node = ctx.FindNode(ctx.Token.NodeId);
        var nodeName = node is null ? ctx.Token.NodeId : AdminIntervention.NodeName(node);
        await ctx.Db.Insertable(new WfHisTask
        {
            InstanceId = ctx.Instance.Id,
            NodeId = ctx.Token.NodeId,
            NodeName = nodeName,
            TokenId = ctx.Token.Id,
            UserId = ctx.ActorUserId ?? 0,
            Action = WfTaskAction.AdminTerminate,
            Comment = text,
            DurationMs = 0,
            NodeVisitId = ctx.Token.NodeVisitId,
        }).ExecuteCommandAsync(cancellationToken);

        await ctx.AppendHistoryAsync(
            WfHistoryEventType.InstanceCompleted,
            ctx.Token.NodeId,
            new
            {
                status = WfInstanceStatus.Terminated.ToString(),
                reason = text,
                comment = text,
                nodeId = ctx.Token.NodeId,
                nodeName,
                adminUserId = ctx.ActorUserId,
            },
            cancellationToken);

        await ctx.FormBinder.OnInstanceCompletedAsync(ctx.Binding(comment: text), cancellationToken);

        ctx.PendingInstanceCompletedNotification = new WfNotifyContext
        {
            InstanceId = ctx.Instance.Id,
            DefinitionVersionId = ctx.Instance.DefinitionVersionId,
            BusinessKey = ctx.Instance.BusinessKey,
            NodeId = ctx.Token.NodeId,
            NodeName = nodeName,
            StarterUserId = ctx.Instance.StarterUserId,
            Status = WfInstanceStatus.Terminated,
        };

        var recalled = new WfNotifyContext
        {
            InstanceId = ctx.Instance.Id,
            DefinitionVersionId = ctx.Instance.DefinitionVersionId,
            BusinessKey = ctx.Instance.BusinessKey,
            NodeId = ctx.Token.NodeId,
            NodeName = nodeName,
            StarterUserId = ctx.Instance.StarterUserId,
            Status = WfInstanceStatus.Terminated,
        };
        foreach (var group in pending.GroupBy(a => a.TaskId))
        {
            var users = group.Select(a => a.UserId).Distinct().ToList();
            if (users.Count == 0) continue;
            ctx.PendingTaskRecalledNotifications.Add((recalled, group.Key, users));
        }
    }
}

/// <summary>
/// 跳过阻断节点。只接受审批节点且当前 token 上没有待办;
/// 有待办说明还有人能批,不能由管理员直接往后推。
/// </summary>
public class AdminSkipNodeOp(string? reason) : IWfOperation
{
    public virtual async Task ExecuteAsync(WfExecutionContext ctx, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var text = AdminIntervention.RequireReason(reason);

        var node = ctx.FindNode(ctx.Token.NodeId)
                   ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.ModelInvalid,
                       new Dictionary<string, object?> { ["nodeId"] = ctx.Token.NodeId });
        if (!AdminIntervention.CanInterveneBlockedNode(node.Type))
            throw AdminIntervention.Denied("notApprovalNode");

        var hasTask = await ctx.Db.Queryable<WfTask>()
            .Where(t => t.InstanceId == ctx.Instance.Id && t.TokenId == ctx.Token.Id)
            .AnyAsync(cancellationToken);
        if (hasTask)
            throw AdminIntervention.Denied("taskStillOpen");

        await AdminIntervention.EnsureNotReturnedAwaitingResubmitAsync(ctx, cancellationToken);
        await AdminIntervention.EnsureNoActiveExecutionAsync(ctx, cancellationToken);

        ctx.CurrentNode = node;
        await ctx.ClaimTokenAsync(WfTokenStatus.Active, cancellationToken);
        await AdminIntervention.EnsureNoActiveExecutionAsync(ctx, cancellationToken);

        var nodeName = AdminIntervention.NodeName(node);
        await ctx.Db.Insertable(new WfHisTask
        {
            InstanceId = ctx.Instance.Id,
            NodeId = node.Id,
            NodeName = nodeName,
            TokenId = ctx.Token.Id,
            UserId = ctx.ActorUserId ?? 0,
            Action = WfTaskAction.AdminSkip,
            Comment = text,
            DurationMs = 0,
            NodeVisitId = ctx.Token.NodeVisitId,
        }).ExecuteCommandAsync(cancellationToken);

        await ctx.AppendHistoryAsync(
            WfHistoryEventType.AdminSkipped,
            node.Id,
            new
            {
                nodeId = node.Id,
                nodeName,
                action = "skip",
                reason = text,
                comment = text,
                adminUserId = ctx.ActorUserId,
            },
            cancellationToken);

        ctx.OperationComment = text;
        ctx.OperationNodeId = node.Id;
        ctx.Agenda.Plan(new TakeTransitionOp(node, ctx.Token));
    }
}

/// <summary>
/// 管理员强制退回。管理员不必是当前办理人,不受节点 <see cref="WfReturnPolicy"/> 限制。
/// 关闭实例当前全部活跃待办、失效活跃自动执行并收口并行分支,将唯一根 token 回退到指定目标节点
/// (缺省为流程起点 <c>model.Root.Id</c>),写 <see cref="WfHistoryEventType.TaskReturned"/> 使实例进入
/// 等待发起人重提态;不 plan 后续 Op。
/// </summary>
public class AdminForceReturnOp(string? targetNodeId, string? reason) : IWfOperation
{
    protected string? TargetNodeId { get; } = targetNodeId;
    protected string? Reason { get; } = reason;

    public virtual async Task ExecuteAsync(WfExecutionContext ctx, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var text = AdminIntervention.RequireReason(Reason);
        if (!ctx.Model.AllowDirectResubmit)
            throw AdminIntervention.Denied("directResubmitDisabled");

        var target = await ResolveTargetNodeAsync(ctx, cancellationToken);

        var hasOpenTask = await ctx.Db.Queryable<WfTask>()
            .Where(t => t.InstanceId == ctx.Instance.Id)
            .AnyAsync(cancellationToken);
        await AdminIntervention.EnsureNotReturnedAwaitingResubmitAsync(ctx, cancellationToken, hasOpenTask);

        var fromToken = ctx.Token;
        var fromNode = ctx.FindNode(fromToken.NodeId);
        var fromNodeId = fromToken.NodeId;
        var fromNodeName = fromNode is null ? fromNodeId : AdminIntervention.NodeName(fromNode);
        ctx.CurrentNode = fromNode;

        // 写锁顺序对齐自动执行回写与重提路径:execution → instance → arm/task/token。
        await ParallelControlOps.CancelActiveExecutionsAsync(ctx, cancellationToken);
        await ctx.ClaimInstanceAsync(WfInstanceStatus.Running, cancellationToken);

        var tasks = await ctx.Db.Queryable<WfTask>()
            .Where(t => t.InstanceId == ctx.Instance.Id)
            .ToListAsync(cancellationToken);
        var taskById = tasks.ToDictionary(t => t.Id);
        var taskIds = tasks.Select(t => t.Id).ToList();
        var pending = taskIds.Count == 0
            ? []
            : await ctx.Db.Queryable<WfTaskActor>()
                .Where(a => taskIds.Contains(a.TaskId)
                            && a.ActorType == WfActorType.Approver
                            && (a.Status == WfActorStatus.Pending || a.Status == WfActorStatus.Waiting))
                .ToListAsync(cancellationToken);

        await ParallelControlOps.ForceReturnInstanceRuntimeAsync(
            ctx, target.Id, "adminForceReturned", cancellationToken);

        // TokenId 写回退后的根 token(ctx.Token.Id),确保并行收口后根 token 重提时
        // EnterNodeOp.ResolveAdjacentApprovedUserIdsAsync 能以此行为界重置相邻审批人去重基线。
        await ctx.Db.Insertable(new WfHisTask
        {
            InstanceId = ctx.Instance.Id,
            NodeId = fromNodeId,
            NodeName = fromNodeName,
            TokenId = ctx.Token.Id,
            UserId = ctx.ActorUserId ?? 0,
            Action = WfTaskAction.AdminForceReturn,
            Comment = text,
            DurationMs = 0,
            NodeVisitId = fromToken.NodeVisitId,
        }).ExecuteCommandAsync(cancellationToken);

        await ctx.AppendHistoryAsync(
            WfHistoryEventType.TaskReturned,
            fromNodeId,
            new
            {
                fromNodeId,
                fromNodeName,
                targetNodeId = target.Id,
                action = "forceReturn",
                reason = text,
                comment = text,
                adminUserId = ctx.ActorUserId,
                payloadHash = ctx.RequestPayloadHash,
            },
            cancellationToken);

        await ctx.FormBinder.OnTaskReturnedAsync(ctx.Binding(fromNodeId, text), target.Id, cancellationToken);

        ctx.PendingInstanceReturnedNotification = (
            new WfNotifyContext
            {
                InstanceId = ctx.Instance.Id,
                DefinitionVersionId = ctx.Instance.DefinitionVersionId,
                BusinessKey = ctx.Instance.BusinessKey,
                NodeId = fromNodeId,
                NodeName = fromNodeName,
                StarterUserId = ctx.Instance.StarterUserId,
                Status = ctx.Instance.Status,
            },
            target.Id,
            text);

        foreach (var group in pending.GroupBy(a => a.TaskId))
        {
            var users = group.Select(a => a.UserId).Distinct().ToList();
            if (users.Count == 0) continue;

            var taskNodeId = taskById.TryGetValue(group.Key, out var task) ? task.NodeId : fromNodeId;
            var taskNode = ctx.FindNode(taskNodeId);
            var taskNodeName = taskNode is null ? taskNodeId : AdminIntervention.NodeName(taskNode);
            ctx.PendingTaskRecalledNotifications.Add((
                new WfNotifyContext
                {
                    InstanceId = ctx.Instance.Id,
                    DefinitionVersionId = ctx.Instance.DefinitionVersionId,
                    BusinessKey = ctx.Instance.BusinessKey,
                    NodeId = taskNodeId,
                    NodeName = taskNodeName,
                    StarterUserId = ctx.Instance.StarterUserId,
                    Status = ctx.Instance.Status,
                },
                group.Key,
                users));
        }
    }

    /// <summary>
    /// 解析目标节点:留空默认退回流程起点(<see cref="WfModel.Root"/>);
    /// 显式指定时须存在于模型且为本实例走过的节点(或流程起点),防止把 token 放进未经过的下游节点。
    /// </summary>
    protected virtual async Task<WfNode> ResolveTargetNodeAsync(
        WfExecutionContext ctx,
        CancellationToken cancellationToken)
    {
        var requested = string.IsNullOrWhiteSpace(TargetNodeId) ? null : TargetNodeId.Trim();
        if (requested is null)
            return ctx.Model.Root;

        var target = ctx.FindNode(requested)
                     ?? throw AdminIntervention.Denied("invalidTarget");
        if (target.Id == ctx.Model.Root.Id)
            return target;

        var walked = await ctx.Db.Queryable<WfHistory>()
            .Where(h => h.InstanceId == ctx.Instance.Id
                        && h.EventType == WfHistoryEventType.NodeEnter
                        && h.NodeId == target.Id)
            .AnyAsync(cancellationToken);
        if (!walked)
            throw AdminIntervention.Denied("invalidTarget");

        return target;
    }
}
