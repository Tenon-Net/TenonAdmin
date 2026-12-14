using System.Text.Json;
using Microsoft.Extensions.Logging;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Workflow;

/// <summary>
/// 内置实例运行态服务。发起走引擎;<c>formComponent</c> 从版本模型透出供前端挂载。
/// </summary>
public class WfInstanceService(
    IRepository<WfInstance> instances,
    IRepository<WfDefinition> definitions,
    IRepository<WfDefinitionVersion> versions,
    IRepository<WfHistory> histories,
    IRepository<WfHisTask> hisTasks,
    IRepository<WfTask> tasks,
    IRepository<WfTaskActor> actors,
    IRepository<WfCc> ccs,
    IRepository<WfAiDecision> aiDecisions,
    IRepository<SysUserRole> userRoles,
    IWorkflowEngine engine,
    ICurrentUser? currentUser = null,
    IPermissionProvider? permissions = null,
    TimeProvider? timeProvider = null,
    ILogger<WfInstanceService>? logger = null,
    IEnumerable<IWorkflowInstanceReadPolicy>? readPolicies = null) : IWfInstanceService, IWfAiDecisionAuditReader
{
    private const int MaximumAiAuditJsonCharacters = AiDecisionProposalParser.MaximumJsonCharacters;
    private static readonly HashSet<string> HistoryPayloadFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "action", "toUserId", "targetNodeId", "fromNodeId", "comment", "payloadHash",
        "eventName", "forkId", "armId", "armName", "isDefault", "parentTokenId", "childTokenId",
        "parentNodeVisitId", "childEntryNodeVisitId", "reason", "status", "arms",
        "nodeId", "nodeName", "userIds", "adminUserId",
    };

    protected sealed record CurrentTaskSnapshot(
        long TaskId,
        long TokenId,
        long? NodeVisitId,
        string NodeId,
        WfApprovalMode ApprovalMode = WfApprovalMode.Any,
        DateTime? CreatedTime = null);
    protected sealed record PastTaskAnchor(
        long TaskId,
        long? TokenId,
        long? NodeVisitId,
        string NodeId,
        string? NodeName,
        DateTime CreateTime,
        long SortId,
        WfApprovalMode? ApprovalMode = null);

    /// <summary>保留新增实例读取策略前的构造签名。</summary>
    public WfInstanceService(
        IRepository<WfInstance> instances,
        IRepository<WfDefinition> definitions,
        IRepository<WfDefinitionVersion> versions,
        IRepository<WfHistory> histories,
        IRepository<WfHisTask> hisTasks,
        IRepository<WfTask> tasks,
        IRepository<WfTaskActor> actors,
        IRepository<WfCc> ccs,
        IRepository<WfAiDecision> aiDecisions,
        IRepository<SysUserRole> userRoles,
        IWorkflowEngine engine,
        ICurrentUser? currentUser,
        IPermissionProvider? permissions,
        TimeProvider? timeProvider,
        ILogger<WfInstanceService>? logger)
        : this(instances, definitions, versions, histories, hisTasks, tasks, actors, ccs,
            aiDecisions, userRoles, engine, currentUser, permissions, timeProvider, logger, null)
    {
    }

    /// <summary>保留 M3b-0 前的构造签名，供继承内置服务的消费者继续编译。</summary>
    public WfInstanceService(
        IRepository<WfInstance> instances,
        IRepository<WfDefinition> definitions,
        IRepository<WfDefinitionVersion> versions,
        IRepository<WfHistory> histories,
        IRepository<WfHisTask> hisTasks,
        IRepository<WfTask> tasks,
        IRepository<WfTaskActor> actors,
        IRepository<WfCc> ccs,
        IRepository<SysUserRole> userRoles,
        IWorkflowEngine engine,
        ICurrentUser? currentUser = null,
        IPermissionProvider? permissions = null)
        : this(
            instances, definitions, versions, histories, hisTasks, tasks, actors, ccs,
            null!, userRoles, engine, currentUser, permissions, null, null)
    {
    }

    /// <summary>监控列表权限码 = 规范化路由,与 <c>[RolePermission]</c> 同一套。</summary>
    public const string MonitorPermission = "GET:/api/v1/workflow/instance/monitor";

    /// <inheritdoc />
    public virtual async Task<IReadOnlyList<WfStartableDefinitionOutput>> ListStartableAsync(
        long userId,
        long? orgId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (userId <= 0)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.StarterInvalid);

        var defs = await definitions.AsQueryable()
            .ClearFilter<IOrgScoped>()
            .Where(d => d.Status == WfDefinitionStatus.Published && d.CurrentVersion >= 1)
            .OrderBy(d => d.Name, OrderByType.Asc)
            .ToListAsync();
        if (defs.Count == 0)
            return [];

        var defIds = defs.Select(d => d.Id).ToList();
        var snapshotMap = (await versions.AsQueryable()
                .Where(v => defIds.Contains(v.DefinitionId) && v.Version >= 1)
                .ToListAsync())
            .GroupBy(v => v.DefinitionId)
            .ToDictionary(g => g.Key, g => g.ToDictionary(v => v.Version));
        var roleIds = await GetRoleIdsAsync(userId, cancellationToken);
        var result = new List<WfStartableDefinitionOutput>();

        foreach (var def in defs)
        {
            if (!snapshotMap.TryGetValue(def.Id, out var byVersion)
                || !byVersion.TryGetValue(def.CurrentVersion, out var snapshot))
                continue;
            var model = WfModelJson.Deserialize(snapshot.ModelJson)
                        ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.DefinitionVersionNotFound);
            if (!model.AllowStandaloneStart || !CanStart(model, userId, orgId, roleIds))
                continue;
            var unavailable = await DescribeUnavailableAsync(model, cancellationToken);
            // 已发布版本办理人不合法时不出现在发起列表里。详情和发起接口仍返回 48002。
            if (unavailable.Reason is not null)
                continue;
            result.Add(new WfStartableDefinitionOutput
            {
                Id = def.Id,
                Name = def.Name,
                Icon = def.Icon,
                GroupName = def.GroupName,
                Version = snapshot.Version,
                FormComponent = model.FormComponent,
                UnavailableReason = unavailable.Reason,
                UnavailableNodeId = unavailable.NodeId,
                UnavailableNodeName = unavailable.NodeName,
            });
        }

        return result;
    }

    /// <inheritdoc />
    public virtual async Task<WfStartableDefinitionDetailOutput> GetStartableAsync(
        long definitionId,
        long userId,
        long? orgId,
        CancellationToken cancellationToken = default)
    {
        var (def, version, model) = await RequireStartableAsync(
            definitionId, userId, orgId, cancellationToken);
        return new WfStartableDefinitionDetailOutput
        {
            Id = def.Id,
            Name = def.Name,
            Icon = def.Icon,
            GroupName = def.GroupName,
            Version = version.Version,
            FormComponent = model.FormComponent,
            DefinitionVersionId = version.Id,
            Model = WfRuntimeModelProjector.Project(
                model,
                await WfListText.UserNamesAsync(
                    definitions.Db,
                    WfAssigneeDisplay.CollectUserIds(model),
                    cancellationToken))!,
            MayBlockWithoutApprover = WfRuntimePause.MayBlockWithoutApprover(model),
        };
    }

    /// <inheritdoc />
    public virtual async Task<WfEngineResult> StartAsync(
        WfStartInput input,
        long starterUserId,
        long? starterOrgId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (input.DefinitionId <= 0)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.DefinitionNotFound);
        if (starterUserId <= 0)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.StarterInvalid);

        var (_, version, _) = await RequireStartableAsync(
            input.DefinitionId, starterUserId, starterOrgId, cancellationToken);
        var businessKey = string.IsNullOrWhiteSpace(input.BusinessKey) ? null : input.BusinessKey.Trim();
        if (businessKey?.Length > 128)
        {
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.ModelFieldTooLong,
                new Dictionary<string, object?> { ["field"] = "businessKey", ["maxLength"] = 128 });
        }

        return await engine.ExecuteAsync(
            new StartInstanceCmd
            {
                DefinitionVersionId = version.Id,
                StarterUserId = starterUserId,
                StarterOrgId = starterOrgId,
                BusinessKey = businessKey,
                VariablesJson = input.VariablesJson,
                AllowAnyFileOwner = currentUser?.IsSuperAdmin == true,
                SelectedUserIdsByNode = input.SelectedUserIdsByNode,
                RequestId = input.RequestId,
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public virtual async Task<PagedList<WfInstanceListItemOutput>> PageMineAsync(
        long starterUserId,
        WfInstancePageInput input,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // DefinitionId 过滤:实例只存 versionId,先解析该定义下已发布版本 Id 集。
        List<long>? versionIds = null;
        if (input.DefinitionId is > 0)
        {
            versionIds = await versions.AsQueryable()
                .Where(v => v.DefinitionId == input.DefinitionId.Value && v.Version >= 1)
                .Select(v => v.Id)
                .ToListAsync();
            if (versionIds.Count == 0)
            {
                return new PagedList<WfInstanceListItemOutput>
                {
                    Current = input.Current <= 0 ? 1 : input.Current,
                    Size = input.Size <= 0 ? 20 : input.Size,
                    Total = 0,
                    Items = [],
                };
            }
        }

        // 先分页实例,再补定义名/版本号(避免多表 Join 与数据范围过滤器缠绕)。
        var page = await instances.AsQueryable()
            .ClearFilter<IOrgScoped>()
            .Where(i => i.StarterUserId == starterUserId)

            .WhereIF(input.Status.HasValue, i => i.Status == input.Status!.Value)
            .WhereIF(versionIds is not null, i => versionIds!.Contains(i.DefinitionVersionId))
            .WhereIF(!string.IsNullOrWhiteSpace(input.BusinessKey), i => i.BusinessKey == input.BusinessKey)
            .ToPagedListAsync(input, q => q.OrderBy(i => i.Id, OrderByType.Desc));

        return await MapInstancePageAsync(page, cancellationToken);
    }

    /// <inheritdoc />
    public virtual async Task<PagedList<WfInstanceListItemOutput>> PageMonitorAsync(
        WfInstanceMonitorPageInput input,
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
            {
                return new PagedList<WfInstanceListItemOutput>
                {
                    Current = input.Current <= 0 ? 1 : input.Current,
                    Size = input.Size <= 0 ? 20 : input.Size,
                    Total = 0,
                    Items = [],
                };
            }
        }

        var actorId = input.ActorUserId.GetValueOrDefault();
        var ccId = input.CcUserId.GetValueOrDefault();
        var businessKey = string.IsNullOrWhiteSpace(input.BusinessKey) ? null : input.BusinessKey.Trim();

        // 不 ClearFilter<IOrgScoped>:监控叠在现有机构范围上,参与条件通过 EXISTS 子查询过滤避免 IN 参数上限爆炸。
        var page = await instances.AsQueryable()
            .WhereIF(input.StarterUserId is > 0, i => i.StarterUserId == input.StarterUserId!.Value)
            .WhereIF(actorId > 0, i =>
                SqlFunc.Subqueryable<WfHisTask>()
                    .Where(h => h.InstanceId == i.Id && h.UserId == actorId)
                    .Any()
                || SqlFunc.Subqueryable<WfTask>()
                    .InnerJoin<WfTaskActor>((t, a) => t.Id == a.TaskId)
                    .Where((t, a) => t.InstanceId == i.Id
                                     && a.UserId == actorId
                                     && a.ActorType == WfActorType.Approver
                                     && a.Status == WfActorStatus.Pending)
                    .Any())
            .WhereIF(ccId > 0, i =>
                SqlFunc.Subqueryable<WfCc>()
                    .Where(c => c.InstanceId == i.Id && c.UserId == ccId)
                    .Any())
            .WhereIF(input.Status.HasValue, i => i.Status == input.Status!.Value)
            .WhereIF(versionIds is not null, i => versionIds!.Contains(i.DefinitionVersionId))
            .WhereIF(businessKey is not null, i => i.BusinessKey == businessKey)
            .ToPagedListAsync(input, q => q.OrderBy(i => i.Id, OrderByType.Desc));

        return await MapInstancePageAsync(page, cancellationToken);
    }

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

    /// <inheritdoc />
    public virtual Task<WfEngineResult> CancelAsync(
        long instanceId,
        long callerUserId,
        string? requestId = null,
        CancellationToken cancellationToken = default) =>
        engine.ExecuteAsync(
            new CancelInstanceCmd
            {
                InstanceId = instanceId,
                CallerUserId = callerUserId,
                RequestId = requestId,
            },
            cancellationToken);

    /// <inheritdoc />
    public virtual Task<WfEngineResult> ResubmitAsync(
        long instanceId,
        long callerUserId,
        string? variablesJson,
        IReadOnlyDictionary<string, List<long>>? selectedUserIdsByNode,
        string? requestId = null,
        CancellationToken cancellationToken = default) =>
        engine.ExecuteAsync(
            new ResubmitInstanceCmd
            {
                InstanceId = instanceId,
                CallerUserId = callerUserId,
                VariablesJson = variablesJson,
                SelectedUserIdsByNode = selectedUserIdsByNode,
                AllowAnyFileOwner = currentUser?.IsSuperAdmin == true,
                RequestId = requestId,
            },
            cancellationToken);

    /// <summary>
    /// 查看详情即已读:把当前用户在本实例上未读的 <c>wf_cc</c> 行翻掉。
    /// 无抄送行时是空操作;已读幂等。对齐语义契约「抄送已读由查看详情页标记」。
    /// </summary>
    protected virtual async Task MarkMyCcReadAsync(
        long instanceId,
        long userId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (userId <= 0) return;

        var unreadIds = await ccs.AsQueryable()
            .Where(c => c.InstanceId == instanceId && c.UserId == userId && c.IsRead == false)
            .Select(c => c.Id)
            .ToListAsync();
        if (unreadIds.Count == 0) return;

        var now = (timeProvider ?? TimeProvider.System).GetLocalNow().DateTime;
        await ccs.Db.Updateable<WfCc>()
            .SetColumns(c => new WfCc { IsRead = true, ReadTime = now })
            .Where(c => unreadIds.Contains(c.Id))
            .ExecuteCommandAsync(cancellationToken);
    }

    /// <summary>按 Id 取实例;不存在抛 <see cref="WorkflowErrorCode.InstanceNotFound"/>。</summary>
    protected virtual async Task<WfInstance> RequireInstanceAsync(long id)
    {
        if (id <= 0)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.InstanceNotFound);
        var instance = await instances.AsQueryable()
            .ClearFilter<IOrgScoped>()
            .Where(i => i.Id == id)
            .FirstAsync();
        if (instance is null)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.InstanceNotFound);
        return instance;
    }

    protected virtual async Task<PagedList<WfInstanceListItemOutput>> MapInstancePageAsync(
        PagedList<WfInstance> page,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (page.Items.Count == 0)
        {
            return new PagedList<WfInstanceListItemOutput>
            {
                Current = page.Current,
                Size = page.Size,
                Total = page.Total,
                Items = [],
            };
        }

        var versionIds = page.Items.Select(i => i.DefinitionVersionId).Distinct().ToList();
        var versionRows = await versions.AsQueryable()
            .Where(v => versionIds.Contains(v.Id))
            .ToListAsync();
        var versionMap = versionRows.ToDictionary(v => v.Id);

        var defIds = versionRows.Select(v => v.DefinitionId).Distinct().ToList();
        var defMap = (await definitions.AsQueryable()
                .ClearFilter<IOrgScoped>()
                .Where(d => defIds.Contains(d.Id))
                .ToListAsync())
            .ToDictionary(d => d.Id);

        var instanceIds = page.Items.Select(i => i.Id).ToList();
        var tokenRows = await instances.Db.Queryable<WfToken>()
            .Where(token => instanceIds.Contains(token.InstanceId))
            .ToListAsync(cancellationToken);
        var taskRows = await tasks.AsQueryable()
            .Where(task => instanceIds.Contains(task.InstanceId))
            .Select(task => new { task.Id, task.InstanceId, task.TokenId, task.NodeId })
            .ToListAsync(cancellationToken);
        var openTaskIds = taskRows.Select(t => t.Id).ToList();
        var pendingActorRows = openTaskIds.Count == 0
            ? []
            : await actors.AsQueryable()
                .Where(a => openTaskIds.Contains(a.TaskId)
                            && a.ActorType == WfActorType.Approver
                            && a.Status == WfActorStatus.Pending)
                .OrderBy(a => a.Sort, OrderByType.Asc)
                .OrderBy(a => a.Id, OrderByType.Asc)
                .Select(a => new { a.TaskId, a.UserId })
                .ToListAsync(cancellationToken);
        var runningIds = page.Items
            .Where(i => i.Status == WfInstanceStatus.Running)
            .Select(i => i.Id)
            .ToList();
        var lifecycleRows = runningIds.Count == 0
            ? []
            : await histories.AsQueryable()
                .Where(h => runningIds.Contains(h.InstanceId)
                            && (h.EventType == WfHistoryEventType.TaskReturned
                                || h.EventType == WfHistoryEventType.InstanceResubmitted))
                .OrderBy(h => h.Sequence, OrderByType.Asc)
                .OrderBy(h => h.CreateTime, OrderByType.Asc)
                .OrderBy(h => h.Id, OrderByType.Asc)
                .ToListAsync(cancellationToken);

        var userNames = await WfListText.UserNamesAsync(
            instances.Db,
            page.Items.Select(i => i.StarterUserId).Concat(pendingActorRows.Select(a => a.UserId)),
            cancellationToken);

        var parsedModels = new Dictionary<long, (WfModel? Model, WfModelIndex? Index)>();
        foreach (var verRow in versionRows)
        {
            var parsed = WfModelJson.Deserialize(verRow.ModelJson);
            parsedModels[verRow.Id] = (parsed, parsed is null ? null : WfModelIndex.Build(parsed));
        }

        var tokensByInstance = tokenRows.ToLookup(t => t.InstanceId);
        var tasksByInstance = taskRows.ToLookup(t => t.InstanceId);
        var actorsByTask = pendingActorRows.ToLookup(a => a.TaskId, a => a.UserId);
        var lifecycleByInstance = lifecycleRows.ToLookup(h => h.InstanceId);

        var items = page.Items.Select(i =>
        {
            versionMap.TryGetValue(i.DefinitionVersionId, out var ver);
            parsedModels.TryGetValue(i.DefinitionVersionId, out var cached);
            var defName = "";
            var defId = 0L;
            var verNo = 0;
            var model = cached.Model;
            if (ver is not null)
            {
                defId = ver.DefinitionId;
                verNo = ver.Version;
                if (defMap.TryGetValue(ver.DefinitionId, out var def))
                    defName = def.Name;
            }

            var instTokens = tokensByInstance[i.Id].ToList();
            var instTasks = tasksByInstance[i.Id].ToList();
            var isReturned = i.Status == WfInstanceStatus.Running
                && WfRuntimePause.IsReturnedAwaitingResubmit(lifecycleByInstance[i.Id], instTokens, instTasks.Count > 0);
            var pause = WfRuntimePause.Describe(
                model,
                instTokens,
                instTasks.Select(task => (task.TokenId, task.NodeId)),
                isReturned);

            string? currentNodeSummary = null;
            if (i.Status == WfInstanceStatus.Running)
            {
                if (instTasks.Count > 0)
                {
                    var parts = instTasks.Select(task =>
                    {
                        var nodeTitle = cached.Index?.Find(task.NodeId)?.Name?.Trim();
                        if (string.IsNullOrEmpty(nodeTitle))
                            nodeTitle = task.NodeId;
                        var names = actorsByTask[task.Id]
                            .Select(uid => userNames.GetValueOrDefault(uid) ?? $"#{uid}")
                            .Distinct(StringComparer.Ordinal)
                            .ToList();
                        return names.Count > 0 ? $"{nodeTitle}：{string.Join("、", names)}" : nodeTitle;
                    }).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
                    if (parts.Count > 0)
                        currentNodeSummary = string.Join("；", parts);
                }
                else if (pause.CurrentNodeIds.Count > 0)
                {
                    var names = pause.CurrentNodeIds
                        .Select(nodeId => cached.Index?.Find(nodeId)?.Name?.Trim() is { Length: > 0 } n ? n : nodeId)
                        .Where(s => !string.IsNullOrWhiteSpace(s))
                        .ToList();
                    if (names.Count > 0)
                        currentNodeSummary = string.Join("；", names);
                }
            }

            return new WfInstanceListItemOutput
            {
                Id = i.Id,
                DefinitionId = defId,
                DefinitionName = defName,
                Version = verNo,
                BusinessKey = i.BusinessKey,
                Status = i.Status,
                VariablesJson = model?.FormSchema is null ? i.VariablesJson : null,
                StarterUserId = i.StarterUserId,
                StarterName = userNames.GetValueOrDefault(i.StarterUserId),
                Summary = WfListText.Summarize(model, i.VariablesJson),
                CreateTime = i.CreateTime,
                BlockedNodeIds = pause.BlockedNodeIds,
                ReturnedToStarter = pause.ReturnedToStarter,
                HasPendingTask = pause.HasPendingTask,
                CurrentNodeSummary = currentNodeSummary,
            };
        }).ToList();

        return new PagedList<WfInstanceListItemOutput>
        {
            Current = page.Current,
            Size = page.Size,
            Total = page.Total,
            Items = items,
        };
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

    /// <summary>旧快照办理人不合法时返回原因,不中断发起列表。</summary>
    private async Task<(string? Reason, string? NodeId, string? NodeName)> DescribeUnavailableAsync(
        WfModel model,
        CancellationToken cancellationToken)
    {
        try
        {
            WfAssigneeRules.EnsureConfigured(model);
            await WfAssigneeRules.EnsureEnabledUsersAsync(instances.Db, model, cancellationToken);
            return (null, null, null);
        }
        catch (AdminException ex) when ((int)ex.Code == WorkflowErrorCode.ModelInvalid)
        {
            return (Arg(ex, "reason"), Arg(ex, "nodeId"), Arg(ex, "nodeName"));
        }
    }

    private static string? Arg(AdminException ex, string key) =>
        ex.Args is not null && ex.Args.TryGetValue(key, out var value) ? value?.ToString() : null;

    protected virtual async Task<HashSet<long>> GetRoleIdsAsync(
        long userId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var nowUtc = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var ids = await userRoles.Db.Queryable<SysUserRole>()
            .InnerJoin<SysRole>((ur, r) => ur.RoleId == r.Id && r.Enabled)
            .Where((ur, r) => ur.UserId == userId && (ur.ExpiresAt == null || ur.ExpiresAt > nowUtc))
            .Select((ur, r) => ur.RoleId)
            .ToListAsync();
        return ids.ToHashSet();
    }

    protected virtual bool CanStart(
        WfModel model,
        long userId,
        long? orgId,
        IReadOnlySet<long> roleIds)
    {
        var scope = model.Root.Props?.InitiatorScope;
        if (scope is null || scope.Count == 0)
            return true;

        return scope.Any(item =>
            item.Id > 0
            && (item.Type.Trim().ToLowerInvariant() switch
            {
                "user" => item.Id == userId,
                "role" => roleIds.Contains(item.Id),
                "org" => orgId == item.Id,
                _ => false,
            }));
    }

    /// <summary>
    /// 流程图回放:取最后一次向后跳转之后的 <see cref="WfHistoryEventType.NodeEnter"/> 节点。
    /// 重提/拒绝/退回会让同一节点反复进出;丢掉 cutoff 会把回退前旧路径一起点亮。
    /// </summary>
    protected virtual IReadOnlyList<string> CollectVisitedNodeIds(IReadOnlyList<WfHistory> events)
    {
        var pathsByToken = new Dictionary<long, List<string>>();
        var tokenOrder = new List<long>();

        List<string> PathFor(long tokenId)
        {
            if (!pathsByToken.TryGetValue(tokenId, out var list))
            {
                list = [];
                pathsByToken[tokenId] = list;
                tokenOrder.Add(tokenId);
            }

            return list;
        }

        static string? ExtractPayloadString(string? payloadJson, string propertyName)
        {
            if (string.IsNullOrWhiteSpace(payloadJson))
                return null;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(payloadJson);
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                    && doc.RootElement.TryGetProperty(propertyName, out var prop)
                    && prop.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    return prop.GetString();
                }
            }
            catch (System.Text.Json.JsonException)
            {
            }

            return null;
        }

        static long? ExtractPayloadInt64(string? payloadJson, string propertyName)
        {
            if (string.IsNullOrWhiteSpace(payloadJson))
                return null;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(payloadJson);
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                    && doc.RootElement.TryGetProperty(propertyName, out var prop)
                    && prop.TryGetInt64(out var val))
                {
                    return val;
                }
            }
            catch (System.Text.Json.JsonException)
            {
            }

            return null;
        }

        foreach (var e in events)
        {
            var tokenKey = e.TokenId ?? 0;
            switch (e.EventType)
            {
                case WfHistoryEventType.TaskReturned:
                case WfHistoryEventType.InstanceResubmitted:
                    pathsByToken.Clear();
                    tokenOrder.Clear();
                    break;

                case WfHistoryEventType.ParallelCancelled:
                {
                    var childTokenId = ExtractPayloadInt64(e.PayloadJson, "childTokenId");
                    if (childTokenId.HasValue)
                        pathsByToken.Remove(childTokenId.Value);
                    break;
                }

                case WfHistoryEventType.TakeBack:
                {
                    var targetId = ExtractPayloadString(e.PayloadJson, "targetNodeId") ?? e.NodeId;
                    var path = PathFor(tokenKey);
                    var idx = string.IsNullOrWhiteSpace(targetId) ? -1 : path.IndexOf(targetId);
                    if (idx >= 0)
                        path.RemoveRange(idx, path.Count - idx);
                    else
                        path.Clear();
                    break;
                }

                case WfHistoryEventType.RejectRouted:
                {
                    var targetId = ExtractPayloadString(e.PayloadJson, "targetNodeId");
                    var path = PathFor(tokenKey);
                    var idx = string.IsNullOrWhiteSpace(targetId) ? -1 : path.IndexOf(targetId);
                    if (idx >= 0)
                        path.RemoveRange(idx, path.Count - idx);
                    else
                        path.Clear();
                    break;
                }

                case WfHistoryEventType.NodeEnter:
                {
                    if (string.IsNullOrWhiteSpace(e.NodeId))
                        break;
                    var path = PathFor(tokenKey);
                    if (!path.Contains(e.NodeId, StringComparer.Ordinal))
                        path.Add(e.NodeId);
                    break;
                }
            }
        }

        var visited = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tokenId in tokenOrder)
        {
            if (!pathsByToken.TryGetValue(tokenId, out var path))
                continue;
            foreach (var nodeId in path)
            {
                if (seen.Add(nodeId))
                    visited.Add(nodeId);
            }
        }

        return visited;
    }

    /// <summary>
    /// 超管,或持有监控列表权限的管理员,可以打开非自己参与的实例详情。
    /// 不把 GET <c>instance/{id}</c> 改成 RolePermission——参与人无监控码也要能看自己的单。
    /// </summary>
    protected virtual async Task<bool> CanMonitorInstancesAsync(
        long userId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (userId <= 0) return false;
        if (currentUser is { IsSuperAdmin: true, UserId: { } me } && me == userId)
            return true;
        if (permissions is null) return false;
        var codes = await permissions.GetPermissionCodesAsync(userId, cancellationToken);
        return codes.Contains(MonitorPermission);
    }

    /// <summary>详情与历史允许非参与者经业务策略补充授权。独立审计沿用参与者校验。</summary>
    protected virtual async Task EnsureReadableAsync(
        WfInstance instance,
        long userId,
        CancellationToken cancellationToken)
    {
        try
        {
            await EnsureParticipantAsync(instance, userId, cancellationToken);
        }
        catch (AdminException ex) when (
            userId > 0 && (int)ex.Code == WorkflowErrorCode.InstanceAccessDenied && readPolicies is not null)
        {
            foreach (var policy in readPolicies)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await policy.CanReadAsync(instance, userId, cancellationToken))
                    return;
            }
            throw;
        }
    }

    protected virtual async Task EnsureParticipantAsync(
        WfInstance instance,
        long userId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (userId <= 0)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.InstanceAccessDenied);
        if (await CanMonitorInstancesAsync(userId, cancellationToken))
        {
            if (await instances.AsQueryable().Where(i => i.Id == instance.Id).AnyAsync())
                return;
        }
        if (instance.StarterUserId == userId)
            return;

        var taskIds = await tasks.AsQueryable()
            .Where(t => t.InstanceId == instance.Id)
            .Select(t => t.Id)
            .ToListAsync();
        // 长期委托把 Pending 行的 UserId 改成受托人,原责任人只留在 OriginalUserId。
        // 提交仍只认受托人;原责任人要能看自己被委托出去的单,否则规则一生效就 48015。
        if (taskIds.Count > 0 && await actors.AsQueryable()
                .AnyAsync(a => taskIds.Contains(a.TaskId)
                               && a.ActorType == WfActorType.Approver
                               && a.Status == WfActorStatus.Pending
                               && (a.UserId == userId || a.OriginalUserId == userId)))
            return;
        if (await hisTasks.AnyAsync(h => h.InstanceId == instance.Id
                                         && (h.UserId == userId || h.OriginalUserId == userId)))
            return;
        if (await ccs.AnyAsync(c => c.InstanceId == instance.Id && c.UserId == userId))
            return;

        throw WorkflowErrorCode.Exception(WorkflowErrorCode.InstanceAccessDenied,
            new Dictionary<string, object?> { ["instanceId"] = instance.Id });
    }

    protected virtual WfHisTaskOutput MapHisTask(WfHisTask h) => new()
    {
        Id = h.Id,
        TaskId = h.TaskId,
        TokenId = h.TokenId,
        NodeVisitId = h.NodeVisitId,
        NodeId = h.NodeId,
        NodeName = h.NodeName,
        UserId = h.UserId,
        ActorId = h.ActorId,
        Action = h.Action,
        Comment = h.Comment,
        OriginalUserId = h.OriginalUserId,
        DelegationRuleId = h.DelegationRuleId,
        DelegationScopeOrgId = h.DelegationScopeOrgId,
        TransferToUserId = h.TransferToUserId,
        TargetUserId = h.TargetUserId,
        DurationMs = h.DurationMs,
        CreateTime = h.CreateTime,
    };

    /// <summary>批量解析运行时需要展示的用户姓名，避免按办理人逐条查询。</summary>
    protected virtual async Task<IReadOnlyDictionary<long, string>> ResolveUserDisplayNamesAsync(
        IReadOnlyCollection<long> userIds,
        CancellationToken cancellationToken)
    {
        if (userIds.Count == 0)
            return new Dictionary<long, string>();

        var ids = userIds.Distinct().ToList();
        var rows = await instances.Db.Queryable<SysUser>()
            .Where(user => ids.Contains(user.Id))
            .Select(user => new { user.Id, user.Name })
            .ToListAsync(cancellationToken);
        return rows
            .Where(user => !string.IsNullOrWhiteSpace(user.Name))
            .ToDictionary(user => user.Id, user => user.Name);
    }

    /// <summary>投影当前审批任务的实际办理人。</summary>
    protected virtual WfTaskParticipantOutput MapTaskParticipant(
        WfTaskActor actor,
        IReadOnlyDictionary<long, string> userNames) => new()
    {
        ActorId = actor.Id,
        UserId = actor.UserId,
        DisplayName = userNames.GetValueOrDefault(actor.UserId),
        OriginalUserId = actor.OriginalUserId,
        OriginalDisplayName = actor.OriginalUserId is { } originalUserId
            ? userNames.GetValueOrDefault(originalUserId)
            : null,
        Status = actor.Status,
        Sort = actor.Sort,
        ActivatedTime = actor.ActivatedTime,
    };

    /// <summary>把持久态签核模式映射为公开模型的字符串枚举。</summary>
    protected virtual WfApprovalMode MapApprovalMode(WfSignMode mode) => mode switch
    {
        WfSignMode.All => WfApprovalMode.All,
        WfSignMode.Sequential => WfApprovalMode.Seq,
        _ => WfApprovalMode.Any,
    };

    /// <summary>从实例绑定版本解析历史审批任务的模式；非审批节点不推测。</summary>
    protected virtual WfApprovalMode? ResolveModelApprovalMode(WfNode? node)
    {
        if (node?.Type != WfNodeType.Approval)
            return null;
        return node.Props?.Mode ?? WfApprovalMode.Any;
    }

    /// <summary>为历史动作补充当前用户目录中的展示名和可靠的自动处理标识。</summary>
    protected virtual WfHisTaskOutput EnrichHisTask(
        WfHisTaskOutput output,
        IReadOnlyDictionary<long, string> userNames,
        bool isAutomatic) => output with
    {
        OperatorName = userNames.GetValueOrDefault(output.UserId),
        IsAutomatic = isAutomatic,
        OriginalUserName = output.OriginalUserId is { } originalUserId
            ? userNames.GetValueOrDefault(originalUserId)
            : null,
        TransferToUserName = output.TransferToUserId is { } transferToUserId
            ? userNames.GetValueOrDefault(transferToUserId)
            : null,
        TargetUserName = output.TargetUserId is { } targetUserId
            ? userNames.GetValueOrDefault(targetUserId)
            : null,
    };

    /// <summary>
    /// 组合历史动作与 TaskCreated 事件生成已结束任务锚点。事件必须属于当前实例查询结果，且载荷版本与
    /// taskId 形状均受校验；旧 HisTask 只有 TaskId 时仍保留，token 可为空。
    /// </summary>
    protected virtual IReadOnlyList<PastTaskAnchor> BuildPastTaskAnchors(
        IReadOnlyList<WfHisTask> his,
        IReadOnlyList<WfHistory> events,
        IReadOnlyCollection<long> currentTaskIds)
    {
        var currentIds = currentTaskIds.ToHashSet();
        var anchors = new Dictionary<long, PastTaskAnchor>();

        foreach (var item in events.Where(item => item.EventType == WfHistoryEventType.TaskCreated))
        {
            if (!TryReadTaskCreatedPayload(item, out var taskId, out var approvalMode)
                || currentIds.Contains(taskId))
                continue;
            anchors[taskId] = new PastTaskAnchor(
                taskId,
                item.TokenId,
                item.NodeVisitId,
                item.NodeId ?? "",
                null,
                item.CreateTime,
                item.Id,
                approvalMode);
        }

        foreach (var item in his.Where(item => item.TaskId is > 0 && !currentIds.Contains(item.TaskId.Value)))
        {
            var taskId = item.TaskId!.Value;
            if (anchors.TryGetValue(taskId, out var anchor))
            {
                anchors[taskId] = anchor with
                {
                    TokenId = anchor.TokenId ?? item.TokenId,
                    NodeVisitId = anchor.NodeVisitId ?? item.NodeVisitId,
                    NodeId = string.IsNullOrWhiteSpace(anchor.NodeId) ? item.NodeId : anchor.NodeId,
                    NodeName = item.NodeName ?? anchor.NodeName,
                };
                continue;
            }

            anchors[taskId] = new PastTaskAnchor(
                taskId,
                item.TokenId,
                item.NodeVisitId,
                item.NodeId,
                item.NodeName,
                item.CreateTime,
                item.Id);
        }

        return anchors.Values
            .OrderBy(item => item.CreateTime)
            .ThenBy(item => item.SortId)
            .ToList();
    }

    /// <summary>
    /// TaskCompleted 事件与 HisTask 按同一 task/user/action 的序位一一对应；仅事件明确标记 Timeout 时
    /// 标为自动。若旧数据缺事件或数量不一致，则整组保持未知，避免把人工动作误标为自动。
    /// </summary>
    protected virtual IReadOnlySet<long> ResolveAutomaticHisTaskIds(
        IReadOnlyList<WfHisTask> his,
        IReadOnlyList<WfHistory> events)
    {
        var completed = events
            .Where(item => item.EventType == WfHistoryEventType.TaskCompleted)
            .Select(item => TryReadCompletedTaskKey(item, out var key)
                ? (Valid: true, Key: key, Event: item)
                : (Valid: false, Key: default((long TaskId, long UserId, WfTaskAction Action)), Event: item))
            .Where(item => item.Valid)
            .GroupBy(item => item.Key)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(item => item.Event.Sequence)
                    .ThenBy(item => item.Event.CreateTime)
                    .ThenBy(item => item.Event.Id)
                    .Select(item => item.Event)
                    .ToList());
        var history = his
            .Where(item => item.TaskId is > 0)
            .GroupBy(item => (item.TaskId!.Value, item.UserId, item.Action))
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(item => item.CreateTime).ThenBy(item => item.Id).ToList());
        var result = new HashSet<long>();

        foreach (var (key, rows) in history)
        {
            if (!completed.TryGetValue(key, out var matchingEvents) || matchingEvents.Count != rows.Count)
                continue;
            for (var index = 0; index < rows.Count; index++)
            {
                if (matchingEvents[index].ActorType == WfHistoryActorType.Timeout)
                    result.Add(rows[index].Id);
            }
        }

        return result;
    }

    private static bool TryReadPositiveTaskId(WfHistory item, out long taskId)
    {
        taskId = 0;
        if (!TryParsePayload(item, out var document))
            return false;
        using (document)
        {
            return document!.RootElement.ValueKind == JsonValueKind.Object
                   && document.RootElement.TryGetProperty("taskId", out var property)
                   && property.ValueKind == JsonValueKind.Number
                   && property.TryGetInt64(out taskId)
                   && taskId > 0;
        }
    }

    /// <summary>
    /// 读取 TaskCreated 的任务标识及实际签核模式。版本 0/1 的旧载荷允许缺少 signMode，
    /// 此时只建立任务锚点并保留未知模式；类型错误、未知枚举或数值枚举均不采信模式。
    /// </summary>
    protected virtual bool TryReadTaskCreatedPayload(
        WfHistory item,
        out long taskId,
        out WfApprovalMode? approvalMode)
    {
        taskId = 0;
        approvalMode = null;
        if (!TryParsePayload(item, out var document))
            return false;
        using (document)
        {
            var root = document!.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("taskId", out var taskProperty)
                || taskProperty.ValueKind != JsonValueKind.Number
                || !taskProperty.TryGetInt64(out taskId)
                || taskId <= 0)
                return false;

            if (!root.TryGetProperty("signMode", out var modeProperty))
                return true;
            if (modeProperty.ValueKind != JsonValueKind.String)
                return true;

            var signMode = modeProperty.GetString() switch
            {
                nameof(WfSignMode.Any) => WfSignMode.Any,
                nameof(WfSignMode.All) => WfSignMode.All,
                nameof(WfSignMode.Sequential) => WfSignMode.Sequential,
                _ => (WfSignMode?)null,
            };
            if (signMode is not null)
                approvalMode = MapApprovalMode(signMode.Value);
            return true;
        }
    }

    private static bool TryReadCompletedTaskKey(
        WfHistory item,
        out (long TaskId, long UserId, WfTaskAction Action) key)
    {
        key = default;
        if (!TryParsePayload(item, out var document))
            return false;
        using (document)
        {
            var root = document!.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("taskId", out var taskProperty)
                || taskProperty.ValueKind != JsonValueKind.Number
                || !taskProperty.TryGetInt64(out var taskId)
                || taskId <= 0
                || !root.TryGetProperty("userId", out var userProperty)
                || userProperty.ValueKind != JsonValueKind.Number
                || !userProperty.TryGetInt64(out var userId)
                || userId <= 0
                || !root.TryGetProperty("action", out var actionProperty)
                || actionProperty.ValueKind != JsonValueKind.String
                || !Enum.TryParse<WfTaskAction>(actionProperty.GetString(), false, out var action)
                || !Enum.IsDefined(action))
                return false;
            key = (taskId, userId, action);
            return true;
        }
    }

    private static bool TryParsePayload(WfHistory item, out JsonDocument? document)
    {
        document = null;
        if (item.PayloadVersion is not (0 or 1) || string.IsNullOrWhiteSpace(item.PayloadJson))
            return false;
        try
        {
            document = JsonDocument.Parse(item.PayloadJson);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    protected virtual IReadOnlyList<WfParallelForkOutput> MapParallelForks(
        WfModel? model,
        IReadOnlyList<WfToken> runtimeTokens,
        IReadOnlyList<WfParallelArm> runtimeArms,
        IReadOnlyList<WfHistory> events)
    {
        if (runtimeArms.Count == 0) return [];

        var tokenMap = runtimeTokens.ToDictionary(token => token.Id);
        var forkNodeIds = new Dictionary<long, string?>();
        foreach (var item in events.Where(item => item.EventType == WfHistoryEventType.ParallelFork))
        {
            if (string.IsNullOrWhiteSpace(item.PayloadJson)
                || !TryReadForkId(item.PayloadJson, out var forkId))
                continue;
            forkNodeIds[forkId] = item.NodeId;
        }

        var index = model is null ? null : WfModelIndex.Build(model);
        return runtimeArms
            .GroupBy(arm => arm.ForkId)
            .OrderBy(group => group.Key)
            .Select(group =>
            {
                var rows = group.ToList();
                var parent = tokenMap.GetValueOrDefault(rows[0].ParentTokenId);
                var status = rows.Any(row => row.Status == WfParallelArmStatus.Active)
                    ? WfParallelForkStatus.Waiting
                    : rows.All(row => row.Status == WfParallelArmStatus.Completed)
                        ? WfParallelForkStatus.Joined
                        : WfParallelForkStatus.Cancelled;
                var isCurrentFork = parent?.ForkId == group.Key;
                var activeArmCount = rows.Count(row => row.Status == WfParallelArmStatus.Active);
                var nodeId = forkNodeIds.GetValueOrDefault(group.Key);
                var node = nodeId is null ? null : index?.Find(nodeId);
                return new WfParallelForkOutput
                {
                    ForkId = group.Key,
                    ParentTokenId = rows[0].ParentTokenId,
                    ParentNodeVisitId = rows[0].ParentNodeVisitId,
                    NodeId = nodeId,
                    NodeName = node?.Name,
                    // 父 token 会被下一次重提复用；旧 fork 不能读取它当前代次的状态。
                    ParentTokenStatus = isCurrentFork
                        ? parent!.Status
                        : status switch
                        {
                            WfParallelForkStatus.Waiting => WfTokenStatus.WaitingJoin,
                            WfParallelForkStatus.Joined => WfTokenStatus.Active,
                            _ => WfTokenStatus.Cancelled,
                        },
                    PendingArmCount = isCurrentFork
                        ? parent!.PendingArmCount ?? activeArmCount
                        : activeArmCount,
                    Status = status,
                    Arms = rows.Select(row =>
                    {
                        var child = row.ChildTokenId is { } childId
                            ? tokenMap.GetValueOrDefault(childId)
                            : null;
                        var childNode = child is null ? null : index?.Find(child.NodeId);
                        return new WfParallelArmOutput
                        {
                            ForkId = row.ForkId,
                            ArmId = row.ArmId,
                            ParentTokenId = row.ParentTokenId,
                            ChildTokenId = row.ChildTokenId,
                            Status = row.Status,
                            ParentNodeVisitId = row.ParentNodeVisitId,
                            ChildEntryNodeVisitId = row.ChildEntryNodeVisitId,
                            CurrentNodeId = child?.NodeId,
                            CurrentNodeName = childNode?.Name,
                            ChildTokenStatus = child?.Status,
                            Reason = row.Reason,
                        };
                    }).ToList(),
                };
            })
            .ToList();
    }

    private static bool TryReadForkId(string payloadJson, out long forkId)
    {
        forkId = 0;
        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            return document.RootElement.TryGetProperty("forkId", out var value)
                   && value.TryGetInt64(out forkId);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    protected virtual WfAiDecisionAuditOutput MapAiDecisionAudit(WfAiDecision row) => new()
    {
        Id = row.Id,
        NodeId = row.NodeId,
        AttemptNo = row.AttemptNo,
        ProviderResultType = row.ProviderResultType,
        Provider = ReadOptionalHash(row.Provider),
        Model = ReadOptionalHash(row.Model),
        InputHash = ReadOptionalHash(row.InputHash),
        PromptVersion = ReadOptionalHash(row.PromptVersion),
        ProposalSchemaVersion = row.ProposalSchemaVersion,
        SchemaValid = row.SchemaValid,
        PolicyVersion = ReadOptionalHash(row.PolicyVersion),
        PolicyClassification = row.PolicyClassification,
        Recommendation = row.Recommendation,
        Confidence = row.Confidence,
        RiskFlags = ReadStringArray(row.RiskFlagsJson),
        EvidenceRefs = ReadEvidenceRefs(row.EvidenceRefsJson),
        LatencyMilliseconds = row.LatencyMilliseconds,
        PromptTokens = row.PromptTokens,
        CompletionTokens = row.CompletionTokens,
        TotalTokens = row.TotalTokens,
        FallbackReason = row.FallbackReason,
        ShadowMode = row.ShadowMode,
        CreateTime = row.CreateTime,
    };

    private static IReadOnlyList<string> ReadStringArray(string? json)
    {
        if (json is null) return [];
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaximumAiAuditJsonCharacters)
            throw AuditIntegrityException();
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                throw AuditIntegrityException();

            var values = document.RootElement.EnumerateArray().ToArray();
            if (values.Length > AiDecisionProposalParser.MaximumRiskFlagCount
                || values.Any(item => item.ValueKind != JsonValueKind.String
                                      || !AiDecisionEvidence.IsValidContentHash(item.GetString())))
                throw AuditIntegrityException();

            var result = values.Select(item => item.GetString()!).ToArray();
            if (result.Distinct(StringComparer.Ordinal).Count() != result.Length)
                throw AuditIntegrityException();
            return result;
        }
        catch (JsonException)
        {
            throw AuditIntegrityException();
        }
    }

    private static IReadOnlyList<WfAiDecisionEvidenceRefOutput> ReadEvidenceRefs(string? json)
    {
        if (json is null) return [];
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaximumAiAuditJsonCharacters)
            throw AuditIntegrityException();
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                throw AuditIntegrityException();

            var items = document.RootElement.EnumerateArray().ToArray();
            if (items.Length > AiDecisionProposalParser.MaximumEvidenceCount
                || items.Any(item => !IsValidEvidenceRef(item)))
            {
                throw AuditIntegrityException();
            }

            var result = items
                .Select(item => new WfAiDecisionEvidenceRefOutput
                {
                    Id = item.GetProperty("id").GetString()!,
                    Source = item.GetProperty("source").GetString()!,
                    ContentHash = item.GetProperty("contentHash").GetString()!,
                })
                .ToArray();
            if (result.Select(item => (item.Id, item.Source, item.ContentHash)).Distinct().Count() != result.Length)
                throw AuditIntegrityException();
            return result;
        }
        catch (JsonException)
        {
            throw AuditIntegrityException();
        }
    }

    private static bool IsValidEvidenceRef(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
            return false;

        var properties = item.EnumerateObject().ToArray();
        if (properties.Length != 3
            || properties.Select(property => property.Name).Distinct(StringComparer.Ordinal).Count() != 3
            || !item.TryGetProperty("id", out var id)
            || !item.TryGetProperty("source", out var source)
            || !item.TryGetProperty("contentHash", out var hash)
            || id.ValueKind != JsonValueKind.String
            || source.ValueKind != JsonValueKind.String
            || hash.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        return AiDecisionEvidence.IsValidContentHash(id.GetString())
               && AiDecisionEvidence.IsValidContentHash(source.GetString())
               && AiDecisionEvidence.IsValidContentHash(hash.GetString());
    }

    private static string? ReadOptionalHash(string? value)
    {
        if (value is not null && !AiDecisionEvidence.IsValidContentHash(value))
            throw AuditIntegrityException();
        return value;
    }

    private static AdminException AuditIntegrityException() =>
        WorkflowErrorCode.Exception(
            WorkflowErrorCode.OperationFailed,
            new Dictionary<string, object?> { ["reason"] = "aiAuditCorrupt" });
}
