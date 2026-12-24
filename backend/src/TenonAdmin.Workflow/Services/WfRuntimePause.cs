namespace TenonAdmin.Workflow;

/// <summary>
/// 运行中但没有待办的停顿判定:空审批人/异步节点阻断,或退回后等待发起人修改重提。
/// 供内核查询、管理员干预以及消费方业务单据状态投影复用同一份单一事实源。
/// </summary>
public static class WfRuntimePause
{
    /// <summary>单个运行态实例的暂停与当前节点快照。</summary>
    public readonly record struct Snapshot(
        IReadOnlyList<string> CurrentNodeIds,
        IReadOnlyList<string> BlockedNodeIds,
        bool ReturnedToStarter,
        bool HasPendingTask);

    /// <summary>
    /// 结合流程模型、实例全部 token、开放待办与「是否处于退回等待重提」标记,计算当前节点与暂停态快照。
    /// </summary>
    public static Snapshot Describe(
        WfModel? model,
        IEnumerable<WfToken> tokens,
        IEnumerable<(long TokenId, string NodeId)> tasks,
        bool returnedAwaitingResubmit = false)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(tasks);

        var tokenList = tokens as IReadOnlyList<WfToken> ?? tokens.ToList();
        var taskList = tasks.ToList();
        var taskTokenIds = taskList.Select(task => task.TokenId).ToHashSet();
        var current = taskList
            .Select(task => task.NodeId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var blocked = new List<string>();
        var returned = false;
        var index = model is null ? null : WfModelIndex.Build(model);
        var isPausedReturn = returnedAwaitingResubmit && CanWaitForResubmit(tokenList, taskList.Count > 0);

        foreach (var token in tokenList)
        {
            if (token.Status != WfTokenStatus.Active || taskTokenIds.Contains(token.Id))
                continue;
            if (string.IsNullOrWhiteSpace(token.NodeId))
                continue;
            if (!current.Contains(token.NodeId, StringComparer.Ordinal))
                current.Add(token.NodeId);

            var type = index?.Find(token.NodeId)?.Type;
            if (type == WfNodeType.Start || isPausedReturn)
                returned = true;
            else
                blocked.Add(token.NodeId);
        }

        return new Snapshot(
            current,
            blocked.Distinct(StringComparer.Ordinal).ToList(),
            returned,
            taskList.Count > 0);
    }

    /// <summary>
    /// 判定实例当前是否处于「主动退回或强制退回后暂停、等待发起人重提」态
    /// (即便退回目标是非 <c>start</c> 的中间审批节点)。
    /// 不依赖调用方预先排序,按 <c>(Sequence, CreateTime, Id)</c> 确定最新生命周期事件。
    /// </summary>
    public static bool IsReturnedAwaitingResubmit(
        IEnumerable<WfHistory> events,
        IReadOnlyList<WfToken> tokens,
        bool hasOpenTask)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(tokens);

        if (!CanWaitForResubmit(tokens, hasOpenTask))
            return false;

        WfHistory? latest = null;
        foreach (var item in events)
        {
            if (item is null)
                continue;
            if (item.EventType is not (WfHistoryEventType.TaskReturned or WfHistoryEventType.InstanceResubmitted))
                continue;

            if (latest is null || CompareLifecycleOrder(item, latest) >= 0)
                latest = item;
        }

        return latest?.EventType == WfHistoryEventType.TaskReturned;
    }

    /// <summary>
    /// 判定 token 集合与开放任务状态是否满足「可等待发起人重提」的结构条件:
    /// 无开放待办、无并行 <see cref="WfTokenStatus.WaitingJoin"/>,且恰好存在唯一一个根 <see cref="WfTokenStatus.Active"/> token。
    /// </summary>
    public static bool CanWaitForResubmit(IReadOnlyList<WfToken> tokens, bool hasOpenTask)
    {
        ArgumentNullException.ThrowIfNull(tokens);

        if (hasOpenTask)
            return false;

        WfToken? active = null;
        foreach (var token in tokens)
        {
            if (token.Status == WfTokenStatus.WaitingJoin)
                return false;
            if (token.Status != WfTokenStatus.Active)
                continue;
            if (active is not null || token.ParentTokenId is not null || token.ForkId is not null)
                return false;
            active = token;
        }

        return active is not null;
    }

    private static int CompareLifecycleOrder(WfHistory left, WfHistory right)
    {
        var cmp = left.Sequence.CompareTo(right.Sequence);
        if (cmp != 0) return cmp;
        cmp = left.CreateTime.CompareTo(right.CreateTime);
        if (cmp != 0) return cmp;
        return left.Id.CompareTo(right.Id);
    }

    /// <summary>审批节点的空人策略最终是阻断(含未配置转交人的转交)。</summary>
    internal static bool MayBlockWithoutApprover(WfModel model)
    {
        foreach (var node in WfModelIndex.Build(model).Nodes)
        {
            if (node.Type != WfNodeType.Approval)
                continue;
            var action = node.Props?.Nobody ?? model.Nobody ?? WfNobodyAction.Block;
            if (action == WfNobodyAction.Block)
                return true;
            if (action == WfNobodyAction.Transfer)
            {
                var userId = node.Props?.NobodyTransferUserId ?? model.NobodyTransferUserId ?? 0;
                if (userId <= 0)
                    return true;
            }
        }

        return false;
    }
}
