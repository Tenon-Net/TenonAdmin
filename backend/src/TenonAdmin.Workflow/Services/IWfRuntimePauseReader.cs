namespace TenonAdmin.Workflow;

/// <summary>单个流程实例的运行态暂停快照(用于业务单据批量投影与对账)。</summary>
public sealed record WfInstancePauseState
{
    public required long InstanceId { get; init; }

    public required WfInstanceStatus Status { get; init; }

    public required IReadOnlyList<string> CurrentNodeIds { get; init; }

    public required IReadOnlyList<string> BlockedNodeIds { get; init; }

    public required bool ReturnedToStarter { get; init; }

    public required bool HasPendingTask { get; init; }
}

/// <summary>
/// 批量读取工作流实例的运行态暂停 / 退回等待重提快照。
/// 独立于 <see cref="IWfInstanceService"/>,消费者前置注册同接口即可整体替换内置实现。
/// </summary>
public interface IWfRuntimePauseReader
{
    /// <summary>
    /// 按实例 Id 批量计算暂停态快照。
    /// 遵循当前请求的机构数据范围(<c>IOrgScoped</c>)过滤;后台无用户上下文任务不受用户机构范围限制。
    /// 不存在或超出当前数据范围的实例不会出现在返回字典中。
    /// </summary>
    Task<IReadOnlyDictionary<long, WfInstancePauseState>> GetPauseStatesAsync(
        IEnumerable<long> instanceIds,
        CancellationToken cancellationToken = default);
}
