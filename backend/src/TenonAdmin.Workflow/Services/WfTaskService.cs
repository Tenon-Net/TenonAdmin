using Microsoft.Extensions.Logging;
using System.Text.Json;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Workflow;

/// <summary>
/// 内置审批任务服务:待办/已办列表 + 六动词(同意/拒绝/转办/委托/催办/退回)派发引擎 Cmd。
/// </summary>
public class WfTaskService(
    IWorkflowEngine engine,
    IRepository<WfTaskActor> actors,
    IRepository<WfTask> tasks,
    IRepository<WfHisTask> hisTasks,
    IRepository<WfInstance> instances,
    IRepository<WfDefinition> definitions,
    IRepository<WfDefinitionVersion> versions,
    IRepository<WfHistory> histories,
    IWorkflowNotifier notifier,
    ILogger<WfTaskService> logger,
    ICurrentUser? currentUser = null,
    TimeProvider? timeProvider = null) : IWfTaskService, IWfFormTaskService
{
    /// <summary>同一发起人对同一实例的催办间隔。</summary>
    public static readonly TimeSpan UrgeCooldown = TimeSpan.FromMinutes(5);
    /// <inheritdoc />
    public virtual async Task<PagedList<WfTodoItemOutput>> PageTodoAsync(
        long userId,
        WfTaskPageInput input,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        List<long>? versionIds = null;
        if (input.DefinitionId is > 0)
        {
            versionIds = await versions.AsQueryable()
                .Where(v => v.DefinitionId == input.DefinitionId.Value && v.Version >= 1)
                .Select(v => v.Id)
                .ToListAsync();
            if (versionIds.Count == 0)
                return EmptyTodoPage(input);
        }

        var businessKey = string.IsNullOrWhiteSpace(input.BusinessKey) ? null : input.BusinessKey.Trim();
        var actorPage = await actors.AsQueryable()
            .ClearFilter<IOrgScoped>()
            .InnerJoin<WfTask>((a, t) => a.TaskId == t.Id)
            .InnerJoin<WfInstance>((a, t, i) => t.InstanceId == i.Id)
            .Where((a, t, i) => a.UserId == userId
                                && a.ActorType == WfActorType.Approver
                                && a.Status == WfActorStatus.Pending)
            .WhereIF(versionIds is not null, (a, t, i) => versionIds!.Contains(i.DefinitionVersionId))
            .WhereIF(businessKey is not null, (a, t, i) => i.BusinessKey != null && i.BusinessKey.Contains(businessKey!))
            .OrderBy((a, t, i) => a.Id, OrderByType.Desc)
            .Select((a, t, i) => a)
            .ToPagedListAsync(input.Current, input.Size);

        if (actorPage.Items.Count == 0)
        {
            return new PagedList<WfTodoItemOutput>
            {
                Current = actorPage.Current,
                Size = actorPage.Size,
                Total = actorPage.Total,
                Items = [],
            };
        }

        var taskIds = actorPage.Items.Select(a => a.TaskId).Distinct().ToList();
        var taskMap = (await tasks.AsQueryable().Where(t => taskIds.Contains(t.Id)).ToListAsync())
            .ToDictionary(t => t.Id);
        var instanceIds = taskMap.Values.Select(t => t.InstanceId).Distinct().ToList();
        var instanceMap = (await instances.AsQueryable()
                .ClearFilter<IOrgScoped>()
                .Where(i => instanceIds.Contains(i.Id))
                .ToListAsync())
            .ToDictionary(i => i.Id);
        var pageVersionIds = instanceMap.Values.Select(i => i.DefinitionVersionId).Distinct().ToList();
        var versionMap = (await versions.AsQueryable().Where(v => pageVersionIds.Contains(v.Id)).ToListAsync())
            .ToDictionary(v => v.Id);
        var defIds = versionMap.Values.Select(v => v.DefinitionId).Distinct().ToList();
        var defMap = (await definitions.AsQueryable()
                .ClearFilter<IOrgScoped>()
                .Where(d => defIds.Contains(d.Id))
                .ToListAsync())
            .ToDictionary(d => d.Id);
        var parsedModels = new Dictionary<long, (WfModel? Model, WfModelIndex? Index)>();
        foreach (var (verId, verRow) in versionMap)
        {
            var parsed = WfModelJson.Deserialize(verRow.ModelJson);
            parsedModels[verId] = (parsed, parsed is null ? null : WfModelIndex.Build(parsed));
        }

        var starterNames = await WfListText.UserNamesAsync(
            instances.Db, instanceMap.Values.Select(i => i.StarterUserId), cancellationToken);

        var items = new List<WfTodoItemOutput>(actorPage.Items.Count);
        foreach (var actor in actorPage.Items)
        {
            if (!taskMap.TryGetValue(actor.TaskId, out var task))
                continue;
            if (!instanceMap.TryGetValue(task.InstanceId, out var instance))
                continue;

            versionMap.TryGetValue(instance.DefinitionVersionId, out var ver);
            parsedModels.TryGetValue(instance.DefinitionVersionId, out var cached);
            var defId = ver?.DefinitionId ?? 0;
            var defName = defId > 0 && defMap.TryGetValue(defId, out var def) ? def.Name : "";
            var node = cached.Index?.Find(task.NodeId);
            var visibleVariables = ver is null
                ? null
                : WfFormRuntime.ProjectVisibleJson(cached.Model?.FormSchema, instance.VariablesJson, node?.Props?.FormPerms);

            items.Add(new WfTodoItemOutput
            {
                TaskId = task.Id,
                ActorId = actor.Id,
                InstanceId = instance.Id,
                NodeId = task.NodeId,
                NodeName = node?.Name,
                SignMode = task.SignMode,
                DueTime = task.DueTime,
                DefinitionId = defId,
                DefinitionName = defName,
                BusinessKey = instance.BusinessKey,
                StarterUserId = instance.StarterUserId,
                StarterName = starterNames.GetValueOrDefault(instance.StarterUserId),
                Summary = WfListText.Summarize(cached.Model, visibleVariables),
                VariablesJson = visibleVariables,
                CreateTime = task.CreateTime,
            });
        }

        return new PagedList<WfTodoItemOutput>
        {
            Current = actorPage.Current,
            Size = actorPage.Size,
            Total = actorPage.Total,
            Items = items,
        };
    }

    /// <inheritdoc />
    public virtual async Task<PagedList<WfDoneItemOutput>> PageDoneAsync(
        long userId,
        WfTaskPageInput input,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        List<long>? versionIds = null;
        if (input.DefinitionId is > 0)
        {
            versionIds = await versions.AsQueryable()
                .Where(v => v.DefinitionId == input.DefinitionId.Value && v.Version >= 1)
                .Select(v => v.Id)
                .ToListAsync();
            if (versionIds.Count == 0)
                return EmptyDonePage(input);
        }

        var businessKey = string.IsNullOrWhiteSpace(input.BusinessKey) ? null : input.BusinessKey.Trim();
        var page = await hisTasks.AsQueryable()
            .ClearFilter<IOrgScoped>()
            .InnerJoin<WfInstance>((h, i) => h.InstanceId == i.Id)
            .Where((h, i) => h.UserId == userId)
            .WhereIF(versionIds is not null, (h, i) => versionIds!.Contains(i.DefinitionVersionId))
            .WhereIF(businessKey is not null, (h, i) => i.BusinessKey != null && i.BusinessKey.Contains(businessKey!))
            .OrderBy((h, i) => h.Id, OrderByType.Desc)
            .Select((h, i) => h)
            .ToPagedListAsync(input.Current, input.Size);

        return await MapDonePageAsync(page, cancellationToken);
    }

    /// <inheritdoc />
    public virtual Task<WfEngineResult> ApproveAsync(
        long taskId,
        long userId,
        string? comment = null,
        string? requestId = null,
        CancellationToken cancellationToken = default)
        => CompleteAsync(taskId, userId, WfTaskAction.Approve, WfCommentRules.NormalizeOptional(comment), requestId, cancellationToken, null);

    /// <inheritdoc />
    public virtual Task<WfEngineResult> RejectAsync(
        long taskId,
        long userId,
        string? comment = null,
        string? requestId = null,
        CancellationToken cancellationToken = default)
        => CompleteAsync(taskId, userId, WfTaskAction.Reject, WfCommentRules.Require(comment), requestId, cancellationToken, null);

    /// <inheritdoc />
    public virtual Task<WfEngineResult> ApproveWithVariablesAsync(
        long taskId,
        long userId,
        string? comment = null,
        string? requestId = null,
        CancellationToken cancellationToken = default,
        string? variablesJson = null)
        => CompleteAsync(taskId, userId, WfTaskAction.Approve, WfCommentRules.NormalizeOptional(comment), requestId, cancellationToken, variablesJson);

    /// <inheritdoc />
    public virtual Task<WfEngineResult> RejectWithVariablesAsync(
        long taskId,
        long userId,
        string? comment = null,
        string? requestId = null,
        CancellationToken cancellationToken = default,
        string? variablesJson = null)
        => CompleteAsync(taskId, userId, WfTaskAction.Reject, WfCommentRules.Require(comment), requestId, cancellationToken, variablesJson);

    /// <inheritdoc />
    public virtual Task<WfEngineResult> TransferAsync(
        long taskId,
        long userId,
        long toUserId,
        string? comment = null,
        string? requestId = null,
        CancellationToken cancellationToken = default)
    {
        return engine.ExecuteAsync(
            new TransferTaskCmd
            {
                TaskId = taskId,
                UserId = userId,
                ToUserId = toUserId,
                Comment = WfCommentRules.NormalizeOptional(comment),
                RequestId = requestId,
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public virtual Task<WfEngineResult> DelegateAsync(
        long taskId,
        long userId,
        long toUserId,
        string? comment = null,
        string? requestId = null,
        CancellationToken cancellationToken = default)
    {
        return engine.ExecuteAsync(
            new DelegateTaskCmd
            {
                TaskId = taskId,
                UserId = userId,
                ToUserId = toUserId,
                Comment = WfCommentRules.NormalizeOptional(comment),
                RequestId = requestId,
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public virtual async Task UrgeAsync(
        long taskId,
        long callerUserId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var task = await tasks.GetByIdAsync(taskId)
            ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.TaskNotFound);

        var instance = await instances.AsQueryable()
            .ClearFilter<IOrgScoped>()
            .Where(i => i.Id == task.InstanceId)
            .FirstAsync()
            ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.InstanceNotFound);

        if (instance.StarterUserId != callerUserId)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.UrgeNotAllowed);

        var toUserIds = (await actors.AsQueryable()
                .Where(a => a.TaskId == taskId
                            && a.ActorType == WfActorType.Approver
                            && a.Status == WfActorStatus.Pending)
                .Select(a => a.UserId)
                .ToListAsync())
            .Where(userId => userId != callerUserId)
            .Distinct()
            .ToList();

        if (toUserIds.Count == 0)
            return;

        var clock = timeProvider ?? TimeProvider.System;
        var latestUrge = await histories.AsQueryable()
            .Where(history => history.InstanceId == instance.Id
                              && history.EventType == WfHistoryEventType.TaskUrged
                              && history.ActorUserId == callerUserId)
            .OrderBy(history => history.CreateTime, OrderByType.Desc)
            .FirstAsync();
        if (latestUrge is not null)
        {
            var elapsed = clock.GetLocalNow().DateTime - latestUrge.CreateTime;
            if (elapsed < UrgeCooldown)
            {
                var retryAfterSeconds = Math.Max(1, (int)Math.Ceiling((UrgeCooldown - elapsed).TotalSeconds));
                throw WorkflowErrorCode.Exception(WorkflowErrorCode.UrgeNotAllowed, new Dictionary<string, object?>
                {
                    ["reason"] = "urgeTooSoon",
                    ["retryAfterSeconds"] = retryAfterSeconds,
                });
            }
        }

        await WfHistorySequence.WriteSystemRowAsync(histories.Db, new WfHistory
        {
            InstanceId = instance.Id,
            EventType = WfHistoryEventType.TaskUrged,
            NodeId = task.NodeId,
            TokenId = task.TokenId,
            NodeVisitId = task.NodeVisitId,
            ActorType = WfHistoryActorType.Human,
            ActorUserId = callerUserId,
            PayloadJson = JsonSerializer.Serialize(
                new { taskId, fromUserId = callerUserId, toUserIds }, WfModelJson.Options),
        }, cancellationToken);

        try
        {
            await notifier.TaskUrgedAsync(
                new WfNotifyContext
                {
                    InstanceId = instance.Id,
                    DefinitionVersionId = instance.DefinitionVersionId,
                    BusinessKey = instance.BusinessKey,
                    NodeId = task.NodeId,
                    StarterUserId = instance.StarterUserId,
                    Status = instance.Status,
                },
                taskId,
                callerUserId,
                toUserIds,
                cancellationToken);
        }
        catch (Exception ex)
        {
            // 通知失败不得影响已提交的历史写入 —— 但要留下痕迹。催办**不经引擎**,
            // 所以它的失败不会落进 DispatchPendingNotificationsAsync 的网里,这里是唯一的出口。
            logger.LogWarning(
                ex,
                "工作流催办通知失败。InstanceId={InstanceId} TaskId={TaskId} FromUserId={FromUserId} ToUserCount={ToUserCount}",
                instance.Id,
                taskId,
                callerUserId,
                toUserIds.Count);
        }
    }

    /// <inheritdoc />
    public virtual Task<WfEngineResult> ReturnAsync(
        long taskId,
        long userId,
        string? targetNodeId,
        string? comment = null,
        string? requestId = null,
        CancellationToken cancellationToken = default)
    {
        return engine.ExecuteAsync(
            new ReturnTaskCmd
            {
                TaskId = taskId,
                UserId = userId,
                TargetNodeId = targetNodeId,
                Comment = WfCommentRules.Require(comment),
                RequestId = requestId,
            },
            cancellationToken);
    }

    /// <summary>同意/拒绝共用 CompleteTaskCmd。</summary>
    protected virtual Task<WfEngineResult> CompleteAsync(
        long taskId,
        long userId,
        WfTaskAction action,
        string? comment,
        string? requestId,
        CancellationToken cancellationToken,
        string? variablesJson)
    {
        if (action is not (WfTaskAction.Approve or WfTaskAction.Reject))
        {
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.TaskConflict,
                new Dictionary<string, object?> { ["action"] = action.ToString() });
        }

        return engine.ExecuteAsync(
            new CompleteTaskCmd
            {
                TaskId = taskId,
                UserId = userId,
                Action = action,
                Comment = comment,
                VariablesJson = variablesJson,
                AllowAnyFileOwner = currentUser?.IsSuperAdmin == true,
                RequestId = requestId,
            },
            cancellationToken);
    }

    /// <summary>按定义收窄活跃待办 Id;未指定定义返回 null(不过滤)。</summary>
    protected virtual async Task<List<long>?> ResolveTaskIdsByDefinitionAsync(
        long? definitionId,
        CancellationToken cancellationToken)
    {
        var instanceIds = await ResolveInstanceIdsByDefinitionAsync(definitionId, cancellationToken);
        if (instanceIds is null)
            return null;
        if (instanceIds.Count == 0)
            return [];

        return await tasks.AsQueryable()
            .Where(t => instanceIds.Contains(t.InstanceId))
            .Select(t => t.Id)
            .ToListAsync();
    }

    /// <summary>按定义收窄实例 Id;未指定定义返回 null(不过滤)。</summary>
    protected virtual async Task<List<long>?> ResolveInstanceIdsByDefinitionAsync(
        long? definitionId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (definitionId is not > 0)
            return null;

        var versionIds = await versions.AsQueryable()
            .Where(v => v.DefinitionId == definitionId.Value && v.Version >= 1)
            .Select(v => v.Id)
            .ToListAsync();
        if (versionIds.Count == 0)
            return [];

        return await instances.AsQueryable()
            .ClearFilter<IOrgScoped>()
            .Where(i => versionIds.Contains(i.DefinitionVersionId))
            .Select(i => i.Id)
            .ToListAsync();
    }

    protected virtual async Task<PagedList<WfDoneItemOutput>> MapDonePageAsync(
        PagedList<WfHisTask> page,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (page.Items.Count == 0)
        {
            return new PagedList<WfDoneItemOutput>
            {
                Current = page.Current,
                Size = page.Size,
                Total = page.Total,
                Items = [],
            };
        }

        var instanceIds = page.Items.Select(h => h.InstanceId).Distinct().ToList();
        var instanceMap = (await instances.AsQueryable()
                .ClearFilter<IOrgScoped>()
                .Where(i => instanceIds.Contains(i.Id))
                .ToListAsync())
            .ToDictionary(i => i.Id);
        var versionIds = instanceMap.Values.Select(i => i.DefinitionVersionId).Distinct().ToList();
        var versionMap = (await versions.AsQueryable().Where(v => versionIds.Contains(v.Id)).ToListAsync())
            .ToDictionary(v => v.Id);
        var defIds = versionMap.Values.Select(v => v.DefinitionId).Distinct().ToList();
        var defMap = (await definitions.AsQueryable()
                .ClearFilter<IOrgScoped>()
                .Where(d => defIds.Contains(d.Id))
                .ToListAsync())
            .ToDictionary(d => d.Id);
        var starterNames = await WfListText.UserNamesAsync(
            instances.Db, instanceMap.Values.Select(i => i.StarterUserId), cancellationToken);

        var items = page.Items.Select(h =>
        {
            instanceMap.TryGetValue(h.InstanceId, out var instance);
            long defId = 0;
            var defName = "";
            WfModel? model = null;
            var status = instance?.Status ?? WfInstanceStatus.Running;
            if (instance is not null && versionMap.TryGetValue(instance.DefinitionVersionId, out var ver))
            {
                defId = ver.DefinitionId;
                if (defMap.TryGetValue(ver.DefinitionId, out var def))
                    defName = def.Name;
                model = WfModelJson.Deserialize(ver.ModelJson);
            }

            return new WfDoneItemOutput
            {
                HisTaskId = h.Id,
                InstanceId = h.InstanceId,
                NodeId = h.NodeId,
                NodeName = h.NodeName,
                Action = h.Action,
                Comment = h.Comment,
                OriginalUserId = h.OriginalUserId,
                DelegationRuleId = h.DelegationRuleId,
                DelegationScopeOrgId = h.DelegationScopeOrgId,
                TransferToUserId = h.TransferToUserId,
                TargetUserId = h.TargetUserId,
                DefinitionId = defId,
                DefinitionName = defName,
                BusinessKey = instance?.BusinessKey,
                InstanceStatus = status,
                StarterUserId = instance?.StarterUserId ?? 0,
                StarterName = instance is null ? null : starterNames.GetValueOrDefault(instance.StarterUserId),
                Summary = WfListText.Summarize(model, instance?.VariablesJson),
                CreateTime = h.CreateTime,
            };
        }).ToList();

        return new PagedList<WfDoneItemOutput>
        {
            Current = page.Current,
            Size = page.Size,
            Total = page.Total,
            Items = items,
        };
    }

    /// <summary>
    /// 按 <see cref="WfModelIndex"/>(含分支臂内节点)解析节点名,每个 <paramref name="modelCache"/> 未命中的
    /// definitionVersionId 只建一次索引、后续同页命中同版本的行 O(1) 查——不写第三次主链线性扫描。
    /// </summary>
    protected static string? ResolveNodeNameCached(
        long definitionVersionId,
        string nodeId,
        IReadOnlyDictionary<long, WfDefinitionVersion> versionMap,
        Dictionary<long, WfModelIndex?> modelCache)
    {
        if (!modelCache.TryGetValue(definitionVersionId, out var index))
        {
            var model = versionMap.TryGetValue(definitionVersionId, out var ver)
                ? WfModelJson.Deserialize(ver.ModelJson)
                : null;
            index = model is null ? null : WfModelIndex.Build(model);
            modelCache[definitionVersionId] = index;
        }

        return index?.Find(nodeId)?.Name;
    }

    private static string? ProjectTaskVariables(
        WfDefinitionVersion? version,
        string nodeId,
        string? variablesJson)
    {
        if (version is null) return null;
        var model = WfModelJson.Deserialize(version.ModelJson);
        var node = model is null ? null : WfModelIndex.Build(model).Find(nodeId);
        return WfFormRuntime.ProjectVisibleJson(model?.FormSchema, variablesJson, node?.Props?.FormPerms);
    }

    protected static PagedList<WfTodoItemOutput> EmptyTodoPage(WfTaskPageInput input) => new()
    {
        Current = input.Current <= 0 ? 1 : input.Current,
        Size = input.Size <= 0 ? 20 : input.Size,
        Total = 0,
        Items = [],
    };

    protected static PagedList<WfDoneItemOutput> EmptyDonePage(WfTaskPageInput input) => new()
    {
        Current = input.Current <= 0 ? 1 : input.Current,
        Size = input.Size <= 0 ? 20 : input.Size,
        Total = 0,
        Items = [],
    };
}
