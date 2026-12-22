using System.Text.Json;
using Microsoft.Extensions.Logging;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Workflow;

public partial class WfInstanceService
{
    /// <inheritdoc />
    public virtual async Task<WfInstanceDetailOutput> GetAsync(
        long instanceId,
        long currentUserId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var instance = await RequireInstanceAsync(instanceId);
        await EnsureReadableAsync(instance, currentUserId, cancellationToken);
        await MarkMyCcReadAsync(instance.Id, currentUserId, cancellationToken);

        var version = await versions.AsQueryable()
            .Where(v => v.Id == instance.DefinitionVersionId)
            .FirstAsync()
            ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.DefinitionVersionNotFound);

        // 链式 ClearFilter<A>().ClearFilter<B>() 会互相覆盖,第二次只清掉软删,机构范围仍在。
        // 定义常由超管创建(CreateOrgId 为空),受限办理人因此查不到名称,详情标题变成空白。
        var def = await definitions.AsQueryable()
            .ClearFilter<IOrgScoped, ISoftDelete>()
            .Where(d => d.Id == version.DefinitionId)
            .FirstAsync();
        var model = WfModelJson.Deserialize(version.ModelJson);
        var modelIndex = model is null ? null : WfModelIndex.Build(model);

        var his = await hisTasks.AsQueryable()
            .Where(h => h.InstanceId == instance.Id)
            .OrderBy(h => h.CreateTime, OrderByType.Asc)
            .ToListAsync();

        var events = await histories.AsQueryable()
            .Where(h => h.InstanceId == instance.Id)
            .OrderBy(h => h.Sequence, OrderByType.Asc)
            .OrderBy(h => h.CreateTime, OrderByType.Asc)
            .OrderBy(h => h.Id, OrderByType.Asc)
            .ToListAsync();

        var currentTasks = await tasks.AsQueryable()
            .Where(t => t.InstanceId == instance.Id)
            .OrderBy(t => t.Id)
            .Select(t => new { t.Id, t.NodeId, t.TokenId, t.NodeVisitId, t.SignMode, t.CreateTime })
            .ToListAsync();
        var currentTaskIds = currentTasks.Select(task => task.Id).ToList();
        var currentActors = currentTaskIds.Count == 0
            ? []
            : await actors.AsQueryable()
                .Where(actor => currentTaskIds.Contains(actor.TaskId)
                                && actor.ActorType == WfActorType.Approver)
                .OrderBy(actor => actor.TaskId, OrderByType.Asc)
                .OrderBy(actor => actor.Sort, OrderByType.Asc)
                .OrderBy(actor => actor.Id, OrderByType.Asc)
                .ToListAsync();
        var pastTaskAnchors = BuildPastTaskAnchors(his, events, currentTaskIds);
        var pastTaskIds = pastTaskAnchors.Select(item => item.TaskId).Distinct().ToList();
        var pastActors = pastTaskIds.Count == 0
            ? []
            : await actors.AsQueryable()
                .Where(actor => pastTaskIds.Contains(actor.TaskId)
                                && actor.ActorType == WfActorType.Approver)
                .OrderBy(actor => actor.TaskId, OrderByType.Asc)
                .OrderBy(actor => actor.Sort, OrderByType.Asc)
                .OrderBy(actor => actor.Id, OrderByType.Asc)
                .ToListAsync();
        var runtimeTokens = await instances.Db.Queryable<WfToken>()
            .Where(t => t.InstanceId == instance.Id)
            .OrderBy(t => t.Id)
            .ToListAsync();
        var runtimeTokenIds = runtimeTokens.Select(t => t.Id).ToList();
        var runtimeArms = runtimeTokenIds.Count == 0
            ? new List<WfParallelArm>()
            : await instances.Db.Queryable<WfParallelArm>()
                .Where(arm => runtimeTokenIds.Contains(arm.ParentTokenId))
                .OrderBy(arm => arm.ForkId, OrderByType.Asc)
                .OrderBy(arm => arm.ArmId, OrderByType.Asc)
                .ToListAsync();
        var isReturnedAwaitingResubmit = instance.Status == WfInstanceStatus.Running
            && WfRuntimePause.IsReturnedAwaitingResubmit(events, runtimeTokens, currentTasks.Count > 0);
        var pause = WfRuntimePause.Describe(
            model,
            runtimeTokens,
            currentTasks.Select(task => (task.TokenId, task.NodeId)),
            isReturnedAwaitingResubmit);
        var currentNodeIds = pause.CurrentNodeIds.ToList();
        long? currentTaskId = currentTasks.Count > 0 ? currentTasks[0].Id : null;

        IReadOnlyList<WfTodoItemOutput> myPendingTasks = [];
        if (currentUserId > 0 && instance.Status == WfInstanceStatus.Running)
        {
            myPendingTasks = await FindMyPendingTasksAsync(
                instance,
                currentUserId,
                def?.Name ?? "",
                version.DefinitionId,
                model,
                cancellationToken);
        }
        var viewerHistoryNodeIds = his
            .Where(item => item.UserId == currentUserId)
            .Select(item => item.NodeId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var ownNodeIds = myPendingTasks.Count > 0
            ? myPendingTasks
                .Select(task => task.NodeId)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal)
                .ToList()
            : viewerHistoryNodeIds;
        // 办理人只受自己节点的字段权限约束(多节点时隐藏优先)。
        // 发起人、监控人和抄送人没有自己的审批节点:任一适用节点没把字段标成隐藏,详情就要带回原值。
        // 否则列表摘要能看到「金额：8000」,业务表单却只剩空标签。
        // 阻断节点上没有办理人。它的隐藏权限不能把发起人/管理员的业务表单清空,
        // 否则列表摘要仍有「金额：8000」,详情里金额和事由却是空的。
        var blockedIds = pause.BlockedNodeIds.ToHashSet(StringComparer.Ordinal);
        var observerNodeIds = (currentNodeIds.Count > 0
                ? currentNodeIds
                : his.Select(item => item.NodeId).Where(id => !string.IsNullOrWhiteSpace(id)))
            .Where(id => !blockedIds.Contains(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var viewPermissions = ownNodeIds.Count > 0
            ? ResolveFormPermissions(model, ownNodeIds)
            : ResolveObserverFormPermissions(model, observerNodeIds);
        var myPending = myPendingTasks.FirstOrDefault();
        var currentTaskSnapshots = currentTasks
            .Select(task => new CurrentTaskSnapshot(
                task.Id, task.TokenId, task.NodeVisitId, task.NodeId,
                MapApprovalMode(task.SignMode), task.CreateTime))
            .ToList();
        var myTakeBackTaskId = currentUserId > 0
            ? await FindMyTakeBackTaskIdAsync(
                currentUserId,
                his,
                currentTaskSnapshots,
                model,
                instance.Id,
                cancellationToken)
            : null;
        var userIds = his.SelectMany(item => new long?[]
            {
                item.UserId,
                item.OriginalUserId,
                item.TransferToUserId,
                item.TargetUserId,
            })
            .Concat(currentActors.Concat(pastActors)
                .SelectMany(actor => new long?[] { actor.UserId, actor.OriginalUserId }))
            .Where(id => id is > 0)
            .Select(id => id!.Value)
            .Append(instance.StarterUserId)
            .Concat(WfAssigneeDisplay.CollectUserIds(model))
            .Where(id => id > 0)
            .Distinct()
            .ToList();
        var userNames = await ResolveUserDisplayNamesAsync(userIds, cancellationToken);
        var automaticHisTaskIds = ResolveAutomaticHisTaskIds(his, events);
        var actorsByTask = currentActors
            .GroupBy(actor => actor.TaskId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<WfTaskActor>)group.ToList());
        var pastActorsByTask = pastActors
            .GroupBy(actor => actor.TaskId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<WfTaskActor>)group.ToList());

        return new WfInstanceDetailOutput
        {
            Id = instance.Id,
            DefinitionId = version.DefinitionId,
            DefinitionName = def?.Name ?? "",
            DefinitionVersionId = version.Id,
            Version = version.Version,
            BusinessKey = instance.BusinessKey,
            StarterUserId = instance.StarterUserId,
            StarterName = userNames.GetValueOrDefault(instance.StarterUserId),
            Status = instance.Status,
            VariablesJson = WfFormRuntime.ProjectVisibleJson(model?.FormSchema, instance.VariablesJson, viewPermissions),
            FormComponent = model?.FormComponent,
            CreateTime = instance.CreateTime,
            MyPendingTask = myPending,
            MyPendingTasks = myPendingTasks,
            HisTasks = his.Select(item => EnrichHisTask(
                MapHisTask(item), userNames, automaticHisTaskIds.Contains(item.Id))).ToList(),
            Model = WfRuntimeModelProjector.Project(model, userNames),
            VisitedNodeIds = CollectVisitedNodeIds(events),
            CurrentNodeIds = currentNodeIds,
            BlockedNodeIds = pause.BlockedNodeIds,
            ReturnedToStarter = pause.ReturnedToStarter,
            HasPendingTask = pause.HasPendingTask,
            CurrentTaskId = currentTaskId,
            CurrentTasks = currentTaskSnapshots.Select(task => new WfCurrentTaskOutput
            {
                TaskId = task.TaskId,
                TokenId = task.TokenId,
                NodeVisitId = task.NodeVisitId,
                NodeId = task.NodeId,
                NodeName = modelIndex?.Find(task.NodeId)?.Name,
                CreatedTime = task.CreatedTime,
                ApprovalMode = task.ApprovalMode,
                Participants = actorsByTask.GetValueOrDefault(task.TaskId, [])
                    .Select(actor => MapTaskParticipant(actor, userNames))
                    .ToList(),
            }).ToList(),
            PastTasks = pastTaskAnchors.Select(task => new WfPastTaskOutput
            {
                TaskId = task.TaskId,
                TokenId = task.TokenId,
                NodeVisitId = task.NodeVisitId,
                NodeId = task.NodeId,
                NodeName = task.NodeName ?? modelIndex?.Find(task.NodeId)?.Name,
                CreatedTime = task.CreateTime,
                // TaskCreated 记录的是本轮真正落库的签核模式（例如无人转交固定创建 Any）。
                // 旧事件缺失或无法验证模式时保持未知，不用设计配置推断实际历史模式。
                ApprovalMode = task.ApprovalMode,
                Participants = pastActorsByTask.GetValueOrDefault(task.TaskId, [])
                    .Select(actor => MapTaskParticipant(actor, userNames))
                    .ToList(),
            }).ToList(),
            ParallelForks = MapParallelForks(model, runtimeTokens, runtimeArms, events),
            MyTakeBackTaskId = myTakeBackTaskId,
        };
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyList<WfHistoryItemOutput>> ListHistoryAsync(
        long instanceId,
        long currentUserId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var instance = await RequireInstanceAsync(instanceId);
        await EnsureReadableAsync(instance, currentUserId, cancellationToken);

        var list = await histories.AsQueryable()
            .Where(h => h.InstanceId == instanceId)
            .OrderBy(h => h.Sequence, OrderByType.Asc)
            .OrderBy(h => h.CreateTime, OrderByType.Asc)
            .OrderBy(h => h.Id, OrderByType.Asc)
            .ToListAsync();

        return list.Select(h => new WfHistoryItemOutput
        {
            Id = h.Id,
            Sequence = h.Sequence,
            EventType = h.EventType,
            NodeId = h.NodeId,
            TokenId = h.TokenId,
            NodeVisitId = h.NodeVisitId,
            PayloadJson = ProjectHistoryPayload(h.Id, h.PayloadJson),
            CreateTime = h.CreateTime,
        }).ToList();
    }

    private string? ProjectHistoryPayload(long historyId, string? payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson)) return null;
        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            var projected = ProjectHistoryObject(document.RootElement);
            return projected.Count == 0 ? null : JsonSerializer.Serialize(projected, WfModelJson.Options);
        }
        catch (JsonException)
        {
            logger?.LogWarning("工作流历史载荷损坏，已隐藏。HistoryId={HistoryId}", historyId);
            return null;
        }
    }

    private static Dictionary<string, JsonElement> ProjectHistoryObject(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return [];

        var projected = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!HistoryPayloadFields.Contains(property.Name)) continue;
            if (property.NameEquals("arms"))
            {
                if (property.Value.ValueKind != JsonValueKind.Array) continue;
                var arms = property.Value.EnumerateArray()
                    .Select(ProjectHistoryObject)
                    .Where(arm => arm.Count > 0)
                    .ToArray();
                if (arms.Length > 0)
                    projected[property.Name] = JsonSerializer.SerializeToElement(arms, WfModelJson.Options);
                continue;
            }

            if (property.Value.ValueKind == JsonValueKind.Array)
            {
                if (IsPrimitiveHistoryArray(property.Value))
                    projected[property.Name] = WfClientJson.ProjectHistoryValue(property.Name, property.Value);
                continue;
            }

            if (property.Value.ValueKind != JsonValueKind.Object)
                projected[property.Name] = WfClientJson.ProjectHistoryValue(property.Name, property.Value);
        }
        return projected;
    }

    /// <summary>允许 <c>userIds</c> 这类雪花 Id 数组;嵌套对象/数组仍拒绝,避免把内部结构透出。</summary>
    private static bool IsPrimitiveHistoryArray(JsonElement array) =>
        array.EnumerateArray().All(item => item.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array));

    /// <inheritdoc />
    public virtual async Task<IReadOnlyList<WfAiDecisionAuditOutput>> ListAiDecisionsAsync(
        long instanceId,
        long currentUserId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (aiDecisions is null)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.OperationFailed);
        var instance = await RequireInstanceAsync(instanceId);
        await EnsureParticipantAsync(instance, currentUserId, cancellationToken);

        var rows = await aiDecisions.AsQueryable()
            .Where(a => a.InstanceId == instanceId)
            .OrderBy(a => a.CreateTime, OrderByType.Asc)
            .OrderBy(a => a.Id, OrderByType.Asc)
            .ToListAsync();

        return rows.Select(MapAiDecisionAudit).ToList();
    }

    /// <summary>查当前用户在本实例上的 Pending 审批待办(至多一条活跃链)。</summary>
    protected virtual async Task<WfTodoItemOutput?> FindMyPendingAsync(
        long instanceId,
        long userId,
        string definitionName,
        long definitionId,
        CancellationToken cancellationToken)
    {
        var instance = await instances.AsQueryable()
            .ClearFilter<IOrgScoped>()
            .Where(i => i.Id == instanceId)
            .FirstAsync();
        if (instance is null)
            return null;
        var version = await versions.AsQueryable()
            .Where(v => v.Id == instance.DefinitionVersionId)
            .FirstAsync(cancellationToken);
        var model = version is null ? null : WfModelJson.Deserialize(version.ModelJson);
        return (await FindMyPendingTasksAsync(
            instance, userId, definitionName, definitionId, model, cancellationToken)).FirstOrDefault();
    }

    /// <summary>查当前用户在本实例上的全部 Pending 审批待办，按 actor Id 稳定排序。</summary>
    protected virtual async Task<IReadOnlyList<WfTodoItemOutput>> FindMyPendingTasksAsync(
        WfInstance instance,
        long userId,
        string definitionName,
        long definitionId,
        WfModel? model,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var activeTasks = await tasks.AsQueryable()
            .Where(t => t.InstanceId == instance.Id)
            .ToListAsync(cancellationToken);
        if (activeTasks.Count == 0)
            return [];

        var taskMap = activeTasks.ToDictionary(task => task.Id);
        var taskIds = activeTasks.Select(task => task.Id).ToList();
        var pendingActors = await actors.AsQueryable()
            .Where(a => taskIds.Contains(a.TaskId)
                        && a.UserId == userId
                        && a.ActorType == WfActorType.Approver
                        && a.Status == WfActorStatus.Pending)
            .OrderBy(a => a.Id, OrderByType.Asc)
            .ToListAsync(cancellationToken);
        var modelIndex = model is null ? null : WfModelIndex.Build(model);

        return pendingActors
            .Where(actor => taskMap.ContainsKey(actor.TaskId))
            .Select(actor =>
            {
                var task = taskMap[actor.TaskId];
                return new WfTodoItemOutput
                {
                    TaskId = task.Id,
                    ActorId = actor.Id,
                    InstanceId = instance.Id,
                    NodeId = task.NodeId,
                    NodeName = modelIndex?.Find(task.NodeId)?.Name,
                    SignMode = task.SignMode,
                    DueTime = task.DueTime,
                    DefinitionId = definitionId,
                    DefinitionName = definitionName,
                    BusinessKey = instance.BusinessKey,
                    StarterUserId = instance.StarterUserId,
                    VariablesJson = WfFormRuntime.ProjectVisibleJson(
                        model?.FormSchema,
                        instance.VariablesJson,
                        ResolveFormPermissions(model, [task.NodeId])),
                    CreateTime = task.CreateTime,
                };
            })
            .ToList();
    }

    protected virtual async Task<long?> FindMyTakeBackTaskIdAsync(
        long userId,
        IReadOnlyList<WfHisTask> history,
        IReadOnlyList<CurrentTaskSnapshot> currentTasks,
        WfModel? model,
        long instanceId,
        CancellationToken cancellationToken)
    {
        var index = model is null ? null : WfModelIndex.Build(model);
        foreach (var task in currentTasks)
        {
            var token = await instances.Db.Queryable<WfToken>()
                .Where(token => token.Id == task.TokenId && token.InstanceId == instanceId)
                .FirstAsync(cancellationToken);
            if (token is null || token.Status != WfTokenStatus.Active
                || token.ParentTokenId is not null || token.ForkId is not null)
                continue;

            var approval = history
                .Where(item => item.TokenId == task.TokenId
                               && item.UserId == userId
                               && item.Action == WfTaskAction.Approve)
                .OrderByDescending(item => item.Id)
                .FirstOrDefault();
            if (approval?.NodeVisitId is not { } approvalVisitId
                || approvalVisitId == task.NodeVisitId
                || index?.Find(approval.NodeId)?.Type != WfNodeType.Approval)
                continue;
            if (history.Any(item => item.TokenId == task.TokenId && item.Id > approval.Id))
                continue;

            var executions = await instances.Db.Queryable<WfNodeExecution>()
                .Where(execution => execution.InstanceId == instanceId
                                    && execution.TokenId == task.TokenId
                                    && execution.NodeVisitId != approvalVisitId
                                    && execution.CreateTime >= approval.CreateTime)
                .Select(execution => new { execution.Id, execution.Status })
                .ToListAsync(cancellationToken);
            if (executions.Any(execution => execution.Status is WfNodeExecutionStatus.Succeeded
                or WfNodeExecutionStatus.ManualFallback
                or WfNodeExecutionStatus.Cancelled
                or WfNodeExecutionStatus.Failed))
                continue;

            var executionIds = executions.Select(execution => execution.Id).ToList();
            if (executionIds.Count > 0 && await instances.Db.Queryable<WfOutbox>()
                    .Where(outbox => executionIds.Contains(outbox.ExecutionId)
                                     && (outbox.Status == WfOutboxStatus.Dispatched
                                         || outbox.Status == WfOutboxStatus.Failed))
                    .AnyAsync(cancellationToken))
                continue;

            return task.TaskId;
        }
        return null;
    }

    private static IReadOnlyList<WfFormFieldPerm> ResolveFormPermissions(
        WfModel? model,
        IEnumerable<string> nodeIds)
    {
        if (model?.FormSchema is null) return [];
        var index = WfModelIndex.Build(model);
        return nodeIds
            .Select(index.Find)
            .Where(node => node?.Type == WfNodeType.Approval)
            .SelectMany(node => node!.Props?.FormPerms ?? [])
            .GroupBy(permission => permission.Field, StringComparer.Ordinal)
            .Select(group => group.OrderBy(permission => permission.Access).First())
            .ToList();
    }

    /// <summary>
    /// 观察者没有自己的审批节点。字段只在每个适用审批节点都明确隐藏时才从详情里拿掉;
    /// 没写权限的节点按可编辑处理,不能被另一臂的隐藏项连带清空。
    /// </summary>
    private static IReadOnlyList<WfFormFieldPerm> ResolveObserverFormPermissions(
        WfModel? model,
        IEnumerable<string> nodeIds)
    {
        if (model?.FormSchema is null) return [];
        var index = WfModelIndex.Build(model);
        var approvalNodes = nodeIds
            .Select(index.Find)
            .Where(node => node?.Type == WfNodeType.Approval)
            .Select(node => node!)
            .ToList();
        if (approvalNodes.Count == 0) return [];

        return model.FormSchema.Fields
            .Where(field => approvalNodes.All(node =>
                AccessOf(field.Key, node.Props?.FormPerms) == WfFormPermAccess.Hidden))
            .Select(field => new WfFormFieldPerm
            {
                Field = field.Key,
                Access = WfFormPermAccess.Hidden,
            })
            .ToList();
    }

    private static WfFormPermAccess AccessOf(string field, IReadOnlyCollection<WfFormFieldPerm>? permissions) =>
        permissions?.FirstOrDefault(permission => permission is not null && permission.Field == field)?.Access
        ?? WfFormPermAccess.Editable;

    /// <summary>按 <see cref="WfModelIndex"/>(含分支臂内节点)解析节点名——不写第三次主链线性扫描。</summary>
    protected virtual async Task<string?> ResolveNodeName(long definitionVersionId, string nodeId)
    {
        var version = await versions.AsQueryable()
            .Where(v => v.Id == definitionVersionId)
            .FirstAsync();
        if (version is null)
            return null;
        var model = WfModelJson.Deserialize(version.ModelJson);
        return model is null ? null : WfModelIndex.Build(model).Find(nodeId)?.Name;
    }

    protected virtual async Task<(WfDefinition Definition, WfDefinitionVersion Version, WfModel Model)>
        RequireStartableAsync(
            long definitionId,
            long userId,
            long? orgId,
            CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (definitionId <= 0)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.DefinitionNotFound);
        if (userId <= 0)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.StarterInvalid);

        var def = await definitions.AsQueryable()
            .ClearFilter<IOrgScoped>()
            .Where(d => d.Id == definitionId)
            .FirstAsync()
                  ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.DefinitionNotFound);
        if (def.Status != WfDefinitionStatus.Published || def.CurrentVersion < 1)
        {
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.DefinitionStatusConflict,
                new Dictionary<string, object?>
                {
                    ["status"] = def.Status.ToString(),
                    ["currentVersion"] = def.CurrentVersion,
                    ["reason"] = "notPublished",
                });
        }

        var version = await versions.AsQueryable()
            .Where(v => v.DefinitionId == def.Id && v.Version == def.CurrentVersion)
            .FirstAsync()
                      ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.DefinitionVersionNotFound);
        var model = WfModelJson.Deserialize(version.ModelJson)
                    ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.DefinitionVersionNotFound);
        if (!model.AllowStandaloneStart)
            throw WorkflowErrorCode.ModelActionDisabled(WorkflowErrorCode.StandaloneStartNotAllowed);
        var roleIds = await GetRoleIdsAsync(userId, cancellationToken);
        if (!CanStart(model, userId, orgId, roleIds))
        {
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.InitiatorNotAllowed,
                new Dictionary<string, object?> { ["definitionId"] = definitionId });
        }

        // 发布校验上线前留下的空办理人/失效用户,发起时同样拒绝。
        WfAssigneeRules.EnsureConfigured(model);
        await WfAssigneeRules.EnsureEnabledUsersAsync(instances.Db, model, cancellationToken);

        return (def, version, model);
    }

}
