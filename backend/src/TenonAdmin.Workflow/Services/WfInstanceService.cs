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
public partial class WfInstanceService(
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
        "nodeId", "nodeName", "userIds", "adminUserId", "source", "shareLinkId", "taskId",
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
        var versionIds = await WfDefinitionQueryHelper.ResolvePublishedVersionIdsAsync(versions, input.DefinitionId, cancellationToken);
        if (versionIds is { Count: 0 })
            return WfDefinitionQueryHelper.EmptyPage<WfInstanceListItemOutput>(input);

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

        var versionIds = await WfDefinitionQueryHelper.ResolvePublishedVersionIdsAsync(versions, input.DefinitionId, cancellationToken);
        if (versionIds is { Count: 0 })
            return WfDefinitionQueryHelper.EmptyPage<WfInstanceListItemOutput>(input);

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

}
