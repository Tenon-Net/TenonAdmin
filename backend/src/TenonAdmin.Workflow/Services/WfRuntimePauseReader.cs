using SqlSugar;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Workflow;

/// <summary>
/// 内置批量暂停态读取器:复用 <see cref="WfRuntimePause"/> 单一事实源,按批查询运行中实例的
/// 模型快照、token、开放待办与退回/重提生命周期历史,避免消费方在业务代码中复刻内部判定逻辑。
/// </summary>
public class WfRuntimePauseReader(
    IRepository<WfInstance> instances,
    IRepository<WfDefinitionVersion> versions,
    IRepository<WfHistory> histories,
    IRepository<WfTask> tasks) : IWfRuntimePauseReader
{
    private const int BatchSize = 500;

    /// <inheritdoc />
    public virtual async Task<IReadOnlyDictionary<long, WfInstancePauseState>> GetPauseStatesAsync(
        IEnumerable<long> instanceIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instanceIds);
        cancellationToken.ThrowIfCancellationRequested();

        var ids = instanceIds.Where(id => id > 0).Distinct().ToList();
        var result = new Dictionary<long, WfInstancePauseState>(ids.Count);
        if (ids.Count == 0)
            return result;

        var parsedModels = new Dictionary<long, WfModel?>();
        foreach (var chunk in ids.Chunk(BatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await LoadBatchAsync(chunk, parsedModels, result, cancellationToken);
        }

        return result;
    }

    /// <summary>
    /// 查询单批实例并写入结果字典。保留 <see cref="WfInstance"/> 的机构数据范围过滤器,
    /// 不跨越当前请求的机构边界。
    /// </summary>
    protected virtual async Task LoadBatchAsync(
        long[] chunk,
        Dictionary<long, WfModel?> parsedModels,
        Dictionary<long, WfInstancePauseState> result,
        CancellationToken cancellationToken)
    {
        var visibleInstances = await instances.AsQueryable()
            .Where(i => chunk.Contains(i.Id))
            .Select(i => new { i.Id, i.DefinitionVersionId, i.Status })
            .ToListAsync(cancellationToken);
        if (visibleInstances.Count == 0)
            return;

        var runningInstances = new List<(long Id, long DefinitionVersionId, WfInstanceStatus Status)>();
        foreach (var inst in visibleInstances)
        {
            if (inst.Status != WfInstanceStatus.Running)
            {
                result[inst.Id] = new WfInstancePauseState
                {
                    InstanceId = inst.Id,
                    Status = inst.Status,
                    CurrentNodeIds = [],
                    BlockedNodeIds = [],
                    ReturnedToStarter = false,
                    HasPendingTask = false,
                };
                continue;
            }

            runningInstances.Add((inst.Id, inst.DefinitionVersionId, inst.Status));
        }

        if (runningInstances.Count == 0)
            return;

        var missingVersionIds = runningInstances
            .Select(i => i.DefinitionVersionId)
            .Distinct()
            .Where(id => !parsedModels.ContainsKey(id))
            .ToList();
        if (missingVersionIds.Count > 0)
        {
            var versionRows = await versions.AsQueryable()
                .Where(v => missingVersionIds.Contains(v.Id))
                .Select(v => new { v.Id, v.ModelJson })
                .ToListAsync(cancellationToken);
            foreach (var row in versionRows)
                parsedModels[row.Id] = WfModelJson.Deserialize(row.ModelJson);
        }

        var runningIds = runningInstances.Select(i => i.Id).ToList();
        var tokenRows = await instances.Db.Queryable<WfToken>()
            .Where(t => runningIds.Contains(t.InstanceId))
            .ToListAsync(cancellationToken);
        var taskRows = await tasks.AsQueryable()
            .Where(t => runningIds.Contains(t.InstanceId))
            .Select(t => new { t.InstanceId, t.TokenId, t.NodeId })
            .ToListAsync(cancellationToken);
        var lifecycleRows = await histories.AsQueryable()
            .Where(h => runningIds.Contains(h.InstanceId)
                        && (h.EventType == WfHistoryEventType.TaskReturned
                            || h.EventType == WfHistoryEventType.InstanceResubmitted))
            .OrderBy(h => h.Sequence, OrderByType.Asc)
            .OrderBy(h => h.CreateTime, OrderByType.Asc)
            .OrderBy(h => h.Id, OrderByType.Asc)
            .ToListAsync(cancellationToken);

        var tokensByInstance = tokenRows.ToLookup(t => t.InstanceId);
        var tasksByInstance = taskRows.ToLookup(t => t.InstanceId);
        var lifecycleByInstance = lifecycleRows.ToLookup(h => h.InstanceId);

        foreach (var inst in runningInstances)
        {
            parsedModels.TryGetValue(inst.DefinitionVersionId, out var model);
            var instTokens = tokensByInstance[inst.Id].ToList();
            var instTasks = tasksByInstance[inst.Id].ToList();
            var isReturned = WfRuntimePause.IsReturnedAwaitingResubmit(
                lifecycleByInstance[inst.Id],
                instTokens,
                instTasks.Count > 0);
            var pause = WfRuntimePause.Describe(
                model,
                instTokens,
                instTasks.Select(t => (t.TokenId, t.NodeId)),
                isReturned);

            result[inst.Id] = new WfInstancePauseState
            {
                InstanceId = inst.Id,
                Status = inst.Status,
                CurrentNodeIds = pause.CurrentNodeIds,
                BlockedNodeIds = pause.BlockedNodeIds,
                ReturnedToStarter = pause.ReturnedToStarter,
                HasPendingTask = pause.HasPendingTask,
            };
        }
    }
}
