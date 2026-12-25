using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Workflow;

/// <summary>
/// 内置引擎:一条 Cmd → 一个 DB 事务 → Agenda 循环直至空。
/// 方法拆成 <c>virtual</c> 小步,消费者可继承覆写单步或前置 <c>TryAdd</c> 整体替换。
/// </summary>
public partial class WorkflowEngine(
    IRepository<WfInstance> instances,
    IApproverResolver approverResolver,
    IWorkflowFormBinder formBinder,
    WorkflowOptions options,
    TimeProvider timeProvider,
    IWfConditionEvaluator conditionEvaluator,
    IWorkflowNotifier notifier,
    IWfOperationReceiptService receipts,
    ILogger<WorkflowEngine> logger,
    IIdGenerator idGenerator,
    IWfDelegationService? delegation = null,
    IWfMobileAutoDispatcher? mobileAutoDispatcher = null) : IWorkflowEngine
{
    // 消费方直接构造或继承引擎时，单个挂载点同样受 CanHandle 约束。
    private readonly WorkflowFormBinders _formBinders = formBinder as WorkflowFormBinders
        ?? new WorkflowFormBinders([formBinder]);

    /// <inheritdoc />
    public virtual async Task<WfEngineResult> ExecuteAsync(
        IWfCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        var commandName = command.GetType().Name;
        var started = timeProvider.GetTimestamp();
        using var activity = TenonDiagnostics.StartWorkflowCommandActivity(commandName);
        try
        {
            var db = instances.Db;
            WfExecutionContext? ctx = null;
            var identity = TryCreateIdentity(command);
            var ownsTransaction = db.Ado.Transaction is null;
            async Task<WfEngineResult> ExecuteInTransactionAsync()
            {
                // 幂等短路必须在 switch **之前**:任何 BeginXxxAsync 一跑就已经改了状态(领待办、插实例),
                // 那时再短路等于推进了两次却只回一次结果。identity 为 null = 本次不做幂等(没带 key,或
                // 是系统自己派的 TimeoutFireCmd),走原路。
                if (identity is not null)
                {
                    var hit = await receipts.TryBeginAsync(identity, cancellationToken);
                    if (hit is not null)
                    {
                        if (identity.PayloadHash is not null
                            && hit.PayloadHash is not null
                            && hit.PayloadHash != identity.PayloadHash)
                        {
                            throw WorkflowErrorCode.Exception(WorkflowErrorCode.RequestPayloadConflict,
                                new Dictionary<string, object?> { ["requestId"] = identity.RequestKey });
                        }

                        return DeserializeResult(hit);
                    }
                }

                if (command is NodeExecutionQuarantinedCmd quarantined)
                    return await QuarantineNodeExecutionAsync(db, quarantined, cancellationToken);

                ctx = command switch
                {
                    StartInstanceCmd start => await BeginStartAsync(db, start, cancellationToken),
                    CompleteTaskCmd complete => await BeginCompleteAsync(db, complete, cancellationToken),
                    TransferTaskCmd transfer => await BeginTransferAsync(db, transfer, cancellationToken),
                    DelegateTaskCmd delegateCmd => await BeginDelegateAsync(db, delegateCmd, cancellationToken),
                    AddSignTaskCmd addSign => await BeginSignAsync(db, addSign, add: true, cancellationToken: cancellationToken),
                    RemoveSignTaskCmd removeSign => await BeginSignAsync(db, removeSign, add: false, cancellationToken: cancellationToken),
                    TakeBackTaskCmd takeBack => await BeginTakeBackAsync(db, takeBack, cancellationToken),
                    CancelInstanceCmd cancel => await BeginCancelAsync(db, cancel, cancellationToken),
                    AdminForceTransferCmd force => await BeginAdminForceTransferAsync(db, force, cancellationToken),
                    AdminTerminateCmd terminate => await BeginAdminTerminateAsync(db, terminate, cancellationToken),
                    AdminSkipNodeCmd skip => await BeginAdminSkipAsync(db, skip, cancellationToken),
                    AdminForceReturnCmd forceReturn => await BeginAdminForceReturnAsync(db, forceReturn, cancellationToken),
                    ReturnTaskCmd ret => await BeginReturnAsync(db, ret, cancellationToken),
                    ResubmitInstanceCmd resubmit => await BeginResubmitAsync(db, resubmit, cancellationToken),
                    TimeoutFireCmd timeout => await BeginTimeoutAsync(db, timeout, cancellationToken),
                    NodeExecutionCompletedCmd done => await BeginNodeExecutionCompletedAsync(db, done, cancellationToken),
                    _ => throw WorkflowErrorCode.Exception(WorkflowErrorCode.OperationFailed,
                        new Dictionary<string, object?> { ["command"] = commandName }),
                };

                if (ctx is not null)
                    ctx.RequestPayloadHash = identity?.PayloadHash;

                ArgumentNullException.ThrowIfNull(ctx);
                await RunAgendaAsync(ctx, cancellationToken);
                var result = ctx.ToResult();

                // 回填占位行,与领域状态同一事务提交。业务失败走不到这里 —— 异常让整个事务回滚,
                // 占位行随之消失,重试可以干干净净地重来(这正是「业务失败不落回执」的实现方式)。
                if (identity is not null)
                    await receipts.CommitAsync(identity, 0, SerializeResult(result), cancellationToken);

                return result;
            }

            WfEngineResult outcome;
            if (ownsTransaction)
            {
                outcome = await db.ExecuteInTransactionAsync(ExecuteInTransactionAsync);

                // 命中回执时 ctx 为空，避免重试重复通知。使用独立取消边界，防止提交后被原请求取消打断。
                if (ctx is not null)
                    await DispatchPendingNotificationsAsync(ctx, CancellationToken.None);
            }
            else
            {
                // 外层已开启物理事务：不提前提交或回滚外层事务；
                // 若外层事务由 ExecuteInTransactionAsync 托管，则把待发通知登记到提交后回调（命中回执时 ctx 为空跳过）；
                // 若为原生手工事务（无托管作用域），保留既有行为不派发即时通知。
                outcome = await ExecuteInTransactionAsync();
                if (ctx is not null && db.HasTrackedTransaction())
                {
                    var pendingCtx = ctx;
                    await db.RunAfterCommitAsync(() => DispatchPendingNotificationsAsync(pendingCtx, CancellationToken.None));
                }
            }

            TenonDiagnostics.RecordWorkflowCommand(
                commandName, timeProvider.GetElapsedTime(started).TotalMilliseconds, succeeded: true, activity);
            return outcome;
        }
        catch (Exception ex)
        {
            TenonDiagnostics.RecordWorkflowCommand(
                commandName, timeProvider.GetElapsedTime(started).TotalMilliseconds, succeeded: false, activity, ex);
            throw;
        }
    }

    /// <summary>
    /// 解析这条命令的幂等身份;<c>null</c> = <b>本次不做幂等</b>(命令没带 <c>RequestId</c>,或者
    /// 是 <see cref="TimeoutFireCmd"/> 这种系统自己扫出来的动作——它不继承 <see cref="WfWriteCmd"/>,
    /// 没有「用户这一次点击」的身份可言,所以这里不必写它的特例分支)。
    /// <para><b>ScopeKey 只有 <see cref="WfCommandType.Start"/> 取机构</b>:发起的 <c>TargetId</c> 是
    /// <b>定义版本 Id</b>,同一份定义被多个机构共用,机构维度在那里是承重的;其余命令的 <c>TargetId</c>
    /// 是实例/待办的雪花 Id,全局唯一、机构已隐含,再去 load 一次实例只会拖慢短路却不增加区分度。</para>
    /// </summary>
    protected virtual WfOperationIdentity? TryCreateIdentity(IWfCommand command)
    {
        if (command is not WfWriteCmd write)
            return null;

        if (write.RequestId is null
            && command is AddSignTaskCmd or RemoveSignTaskCmd or TakeBackTaskCmd)
        {
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.RequestIdInvalid);
        }

        if (write.RequestId is null)
            return null;

        var key = write.RequestId;
        return write switch
        {
            StartInstanceCmd start => WfOperationIdentity.Create(
                start.StarterOrgId?.ToString(CultureInfo.InvariantCulture),
                WfCommandType.Start, WfTargetType.DefinitionVersion,
                start.DefinitionVersionId, start.StarterUserId, key, StartPayloadHash(start)),

            // 同意与拒绝共用 CompleteTaskCmd,但**必须**按 Action 分成两个 CommandType:否则
            // 「同一个 key 先同意、再拒绝」会被当成同一次动作的重试,直接把同意的结果回给拒绝。
            CompleteTaskCmd complete => WfOperationIdentity.Create(
                null,
                complete.Action switch
                {
                    WfTaskAction.Approve => WfCommandType.Approve,
                    WfTaskAction.Reject => WfCommandType.Reject,
                    _ => throw WorkflowErrorCode.Exception(WorkflowErrorCode.OperationFailed,
                        new Dictionary<string, object?> { ["action"] = complete.Action }),
                },
                WfTargetType.Task, complete.TaskId, complete.UserId, key, CompletePayloadHash(complete)),

            TransferTaskCmd transfer => WfOperationIdentity.Create(
                null, WfCommandType.Transfer, WfTargetType.Task,
                transfer.TaskId, transfer.UserId, key,
                PayloadHash(new { transfer.ToUserId, transfer.Comment })),

            DelegateTaskCmd delegateCmd => WfOperationIdentity.Create(
                null, WfCommandType.Delegate, WfTargetType.Task,
                delegateCmd.TaskId, delegateCmd.UserId, key,
                PayloadHash(new { delegateCmd.ToUserId, delegateCmd.Comment })),

            AddSignTaskCmd addSign => WfOperationIdentity.Create(
                null, WfCommandType.AddSign, WfTargetType.Task,
                addSign.TaskId, addSign.UserId, key,
                WfIdentityHash.ComputePayloadHash(addSign.TargetUserId, addSign.Comment)),

            RemoveSignTaskCmd removeSign => WfOperationIdentity.Create(
                null, WfCommandType.RemoveSign, WfTargetType.Task,
                removeSign.TaskId, removeSign.UserId, key,
                WfIdentityHash.ComputePayloadHash(removeSign.TargetUserId, removeSign.Comment)),

            TakeBackTaskCmd takeBack => WfOperationIdentity.Create(
                null, WfCommandType.TakeBack, WfTargetType.Task,
                takeBack.TaskId, takeBack.UserId, key,
                WfIdentityHash.ComputePayloadHash(0, takeBack.Comment)),

            ReturnTaskCmd ret => WfOperationIdentity.Create(
                null, WfCommandType.Return, WfTargetType.Task,
                ret.TaskId, ret.UserId, key,
                PayloadHash(new { ret.TargetNodeId, ret.Comment })),

            CancelInstanceCmd cancel => WfOperationIdentity.Create(
                null, WfCommandType.Cancel, WfTargetType.Instance,
                cancel.InstanceId, cancel.CallerUserId, key,
                cancel.Comment is null ? null : PayloadHash(new { cancel.Comment })),

            AdminForceTransferCmd force => WfOperationIdentity.Create(
                null, WfCommandType.AdminForceTransfer, WfTargetType.Instance,
                force.InstanceId, force.AdminUserId, key,
                PayloadHash(new { force.ToUserId, force.Reason, force.NodeId })),

            AdminTerminateCmd terminate => WfOperationIdentity.Create(
                null, WfCommandType.AdminTerminate, WfTargetType.Instance,
                terminate.InstanceId, terminate.AdminUserId, key,
                PayloadHash(new { terminate.Reason })),

            AdminSkipNodeCmd skip => WfOperationIdentity.Create(
                null, WfCommandType.AdminSkipNode, WfTargetType.Instance,
                skip.InstanceId, skip.AdminUserId, key,
                PayloadHash(new { skip.Reason, skip.NodeId })),

            AdminForceReturnCmd forceReturn => WfOperationIdentity.Create(
                null, WfCommandType.AdminForceReturn, WfTargetType.Instance,
                forceReturn.InstanceId, forceReturn.AdminUserId, key,
                PayloadHash(new { forceReturn.TargetNodeId, forceReturn.Reason })),

            ResubmitInstanceCmd resubmit => WfOperationIdentity.Create(
                null, WfCommandType.Resubmit, WfTargetType.Instance,
                resubmit.InstanceId, resubmit.CallerUserId, key, ResubmitPayloadHash(resubmit)),

            _ => throw WorkflowErrorCode.Exception(WorkflowErrorCode.OperationFailed,
                new Dictionary<string, object?> { ["command"] = write.GetType().Name }),
        };
    }

    private static string StartPayloadHash(StartInstanceCmd command) =>
        PayloadHash(new
        {
            command.BusinessKey,
            command.VariablesJson,
            SelectedUserIdsByNode = CanonicalSelectedUsers(command.SelectedUserIdsByNode),
        });

    private static string CompletePayloadHash(CompleteTaskCmd command) =>
        PayloadHash(new { command.Comment, command.VariablesJson });

    private static string ResubmitPayloadHash(ResubmitInstanceCmd command) =>
        PayloadHash(new
        {
            command.VariablesJson,
            SelectedUserIdsByNode = CanonicalSelectedUsers(command.SelectedUserIdsByNode),
            command.Comment,
        });

    private static string PayloadHash(object payload) =>
        WfIdentityHash.ComputePayloadHash(
            System.Text.Json.JsonSerializer.Serialize(payload, WfModelJson.Options));

    private static object? CanonicalSelectedUsers(
        IReadOnlyDictionary<string, List<long>>? selectedUserIdsByNode) =>
        selectedUserIdsByNode is null
            ? null
            : selectedUserIdsByNode
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new
                {
                    nodeId = pair.Key,
                    userIds = pair.Value.OrderBy(id => id).ToArray(),
                })
                .ToArray();

    /// <summary>把首次执行的结果序列化进回执。用 <see cref="WfModelJson.Options"/>,不另起一份配置。</summary>
    protected virtual string SerializeResult(WfEngineResult result) =>
        System.Text.Json.JsonSerializer.Serialize(result, WfModelJson.Options);

    /// <summary>
    /// 命中回执时把首次结果读回来。
    /// <para><see cref="WfOperationReceipt.ResultJson"/> 为空属于**损坏状态**而不是正常分支:占位行只
    /// 活在事务里,而 <c>CommitAsync</c> 的「0 行即抛」保证了「提交了却没回填」这条路走不通。这里宁可抛
    /// 也不兜底成空结果 —— 空结果的 <c>InstanceId = 0</c> 会被调用方当成一次成功。</para>
    /// </summary>
    protected virtual WfEngineResult DeserializeResult(WfOperationReceipt receipt)
    {
        var restored = string.IsNullOrEmpty(receipt.ResultJson)
            ? null
            : System.Text.Json.JsonSerializer.Deserialize<WfEngineResult>(
                receipt.ResultJson, WfModelJson.Options);

        return restored ?? throw WorkflowErrorCode.Exception(
            WorkflowErrorCode.OperationFailed,
            new Dictionary<string, object?>
            {
                ["reason"] = "receiptResultMissing",
                ["identityHash"] = receipt.IdentityHash,
            });
    }

    /// <summary>
    /// 事务提交成功后统一派发 <see cref="WfExecutionContext.PendingTaskAssignedNotifications"/> /
    /// <see cref="WfExecutionContext.PendingInstanceCompletedNotification"/>。通知失败仍要 try/catch——
    /// 此时事务已提交,不会回滚,但不能让通知异常炸掉这次 HTTP 响应。
    /// </summary>
    protected virtual async Task DispatchPendingNotificationsAsync(
        WfExecutionContext ctx,
        CancellationToken cancellationToken)
    {
        foreach (var (notifyCtx, userIds) in ctx.PendingTaskAssignedNotifications)
        {
            try
            {
                await ctx.Notifier.TaskAssignedAsync(notifyCtx, userIds, cancellationToken);
            }
            catch (Exception ex)
            {
                // 事务已提交,不能让通知异常炸掉这次响应 —— 但也不能像从前那样一声不吭。
                // 异常走 exception 形参而非拼进消息串:拼串会丢掉堆栈与 inner exception,
                // 而那正是排障要看的东西。
                logger.LogWarning(
                    ex,
                    "工作流待办到达通知失败。InstanceId={InstanceId} NodeId={NodeId} UserCount={UserCount}",
                    notifyCtx.InstanceId,
                    notifyCtx.NodeId,
                    userIds.Count);
            }

            if (mobileAutoDispatcher is not null && notifyCtx.TaskId is > 0)
            {
                try
                {
                    await mobileAutoDispatcher.OnTaskAssignedAsync(notifyCtx, userIds, cancellationToken);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(
                        ex,
                        "工作流移动端分享自动派发失败。InstanceId={InstanceId} TaskId={TaskId} UserCount={UserCount}",
                        notifyCtx.InstanceId,
                        notifyCtx.TaskId,
                        userIds.Count);
                }
            }
        }

        foreach (var (notifyCtx, taskId, userIds) in ctx.PendingTaskRecalledNotifications)
        {
            try
            {
                await ctx.Notifier.TaskRecalledAsync(notifyCtx, taskId, userIds, cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "工作流拿回通知失败。InstanceId={InstanceId} TaskId={TaskId} UserCount={UserCount}",
                    notifyCtx.InstanceId,
                    taskId,
                    userIds.Count);
            }
        }

        foreach (var (notifyCtx, taskId, action, userIds) in ctx.PendingTaskSignChangedNotifications)
        {
            try
            {
                await ctx.Notifier.TaskSignChangedAsync(notifyCtx, taskId, action, userIds, cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "工作流加减签通知失败。InstanceId={InstanceId} TaskId={TaskId} Action={Action} UserCount={UserCount}",
                    notifyCtx.InstanceId,
                    taskId,
                    action,
                    userIds.Count);
            }
        }

        if (ctx.PendingInstanceCompletedNotification is { } completedCtx)
        {
            try
            {
                await ctx.Notifier.InstanceCompletedAsync(completedCtx, cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "工作流实例完结通知失败。InstanceId={InstanceId} StarterUserId={StarterUserId} Status={Status}",
                    completedCtx.InstanceId,
                    completedCtx.StarterUserId,
                    completedCtx.Status);
            }
        }

        if (ctx.PendingInstanceReturnedNotification is { } returned)
        {
            try
            {
                await ctx.Notifier.InstanceReturnedAsync(
                    returned.Ctx, returned.TargetNodeId, returned.Reason, cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "工作流实例退回通知失败。InstanceId={InstanceId} StarterUserId={StarterUserId} TargetNodeId={TargetNodeId}",
                    returned.Ctx.InstanceId,
                    returned.Ctx.StarterUserId,
                    returned.TargetNodeId);
            }
        }
    }

    /// <summary>Agenda 出队循环;某 Op 不再 plan 则自然停(等人审批)。</summary>
    protected virtual async Task RunAgendaAsync(WfExecutionContext ctx, CancellationToken cancellationToken)
    {
        while (ctx.Agenda.TryTake(out var op))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await op.ExecuteAsync(ctx, cancellationToken);
        }
    }

    /// <summary>发起:校验挂载点 → 插 instance/token → 历史 → 入队 EnterNode(start)。</summary>
    protected virtual async Task<WfExecutionContext> BeginStartAsync(
        ISqlSugarClient db,
        StartInstanceCmd cmd,
        CancellationToken cancellationToken)
    {
        var version = await db.Queryable<WfDefinitionVersion>()
            .Where(v => v.Id == cmd.DefinitionVersionId)
            .FirstAsync();
        if (version is null)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.DefinitionVersionNotFound);

        var model = WfModelJson.Deserialize(version.ModelJson)
                    ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.ModelInvalid);
        if (model.Root.Type != WfNodeType.Start)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.ModelInvalid,
                new Dictionary<string, object?> { ["reason"] = "rootNotStart" });
        if (string.IsNullOrWhiteSpace(model.Root.Id))
            model.Root.Id = "start";

        var variablesJson = await WfFormRuntime.ApplyAsync(
            db,
            enabled: HasBuiltinForm(model),
            schema: model.FormSchema,
            currentJson: null,
            submittedJson: cmd.VariablesJson,
            permissions: null,
            cancellationToken: cancellationToken,
            actorUserId: cmd.StarterUserId,
            allowAnyFileOwner: cmd.AllowAnyFileOwner);

        await _formBinders.ValidateOnStartAsync(
            new WfFormBindContext
            {
                DefinitionId = version.DefinitionId,
                ActorUserId = cmd.StarterUserId,
                NodeId = model.Root.Id,
                InstanceId = 0,
                DefinitionVersionId = cmd.DefinitionVersionId,
                BusinessKey = cmd.BusinessKey,
                VariablesJson = variablesJson,
                Status = WfInstanceStatus.Running,
                StarterUserId = cmd.StarterUserId,
            },
            cancellationToken);

        var instance = new WfInstance
        {
            // 主管链解析发生在 INSERT 前，预分配与落库相同的实例 Id。
            Id = idGenerator.NextId(),
            DefinitionVersionId = cmd.DefinitionVersionId,
            BusinessKey = cmd.BusinessKey,
            StarterUserId = cmd.StarterUserId,
            Status = WfInstanceStatus.Running,
            VariablesJson = variablesJson,
            SelectedUserIdsJson = cmd.SelectedUserIdsByNode is null
                ? null
                : System.Text.Json.JsonSerializer.Serialize(cmd.SelectedUserIdsByNode, WfModelJson.Options),
        };
        var leaderChainByLevel = await SnapshotLeaderChainsAsync(
            cmd.StarterUserId, cmd.StarterOrgId, LeaderLevelsFor(model, instance), cancellationToken);
        instance.LeaderChainJson = leaderChainByLevel is null
            ? null
            : System.Text.Json.JsonSerializer.Serialize(leaderChainByLevel, WfModelJson.Options);
        await db.Insertable(instance).ExecuteCommandAsync();

        var token = new WfToken
        {
            InstanceId = instance.Id,
            NodeId = model.Root.Id,
            Status = WfTokenStatus.Active,
        };
        await db.Insertable(token).ExecuteCommandAsync();

        var agenda = new WfAgenda();
        var ctx = new WfExecutionContext
        {
            Db = db,
            Agenda = agenda,
            ApproverResolver = approverResolver,
            Delegation = delegation,
            FormBinder = _formBinders,
            Options = options,
            TimeProvider = timeProvider,
            ConditionEvaluator = conditionEvaluator,
            Notifier = notifier,
            RequestId = cmd.RequestId,
            ActorType = WfHistoryActorType.Human,
            ActorUserId = cmd.StarterUserId,
            IdGenerator = idGenerator,
            Instance = instance,
            Token = token,
            Model = model,
            DefinitionVersion = version,
            SelectedUserIdsByNode = cmd.SelectedUserIdsByNode
                                    ?? new Dictionary<string, List<long>>(StringComparer.Ordinal),
            StarterOrgId = cmd.StarterOrgId,
            LeaderChainByLevel = leaderChainByLevel,
        };

        await ctx.AppendHistoryAsync(
            WfHistoryEventType.InstanceStarted,
            model.Root.Id,
            new { starterUserId = cmd.StarterUserId, businessKey = cmd.BusinessKey },
            cancellationToken);

        agenda.Plan(new EnterNodeOp(model.Root));
        return ctx;
    }

    protected virtual IReadOnlyDictionary<string, List<long>> DeserializeSelectedUsers(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new Dictionary<string, List<long>>(StringComparer.Ordinal);
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, List<long>>>(
                       json, WfModelJson.Options)
                   ?? new Dictionary<string, List<long>>(StringComparer.Ordinal);
        }
        catch (System.Text.Json.JsonException)
        {
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.ModelInvalid,
                new Dictionary<string, object?> { ["reason"] = "selectedUsersInvalid" });
        }
    }

    /// <summary>
    /// 反序列化 <see cref="WfInstance.LeaderChainJson"/>。<c>null</c>/空白 json(老实例或无 multiLeader 节点)
    /// 保持返回 <c>null</c>(=没有快照);非空 json 读取为按 level 键控的链快照。
    /// 与 <see cref="DeserializeSelectedUsers"/> 不同——那里 null 会折叠成空字典,这里保留老实例语义。
    /// </summary>
    protected virtual IReadOnlyDictionary<int, IReadOnlyList<long>>? DeserializeLeaderChainsByLevel(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            var chains = System.Text.Json.JsonSerializer.Deserialize<Dictionary<int, List<long>>>(
                json, WfModelJson.Options);
            return chains?.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyList<long>)pair.Value);
        }
        catch (System.Text.Json.JsonException)
        {
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.ModelInvalid,
                new Dictionary<string, object?> { ["reason"] = "leaderChainInvalid" });
        }
    }

    // 用本次调用独有的参数集携带上下文，保留两个既有 virtual 方法及其覆写路径。
    private sealed class LeaderLevels : Dictionary<int, Dictionary<string, System.Text.Json.JsonElement>?>
    {
        internal WfInstance? Instance { get; set; }
        internal Dictionary<int, string> NodeIds { get; } = [];
    }

    private LeaderLevels LeaderLevelsFor(WfModel model, WfInstance instance)
    {
        var levels = ResolveLeaderLevels(model);
        if (levels is not LeaderLevels snapshot)
        {
            snapshot = new LeaderLevels();
            foreach (var (level, parameters) in levels)
                snapshot.Add(level, parameters);
        }
        snapshot.Instance = instance;
        return snapshot;
    }

    /// <summary>
    /// 扫描整棵模型树(含分支臂内,经 <see cref="WfModelIndex"/>)找出所有 <c>multiLeader</c> 节点,
    /// 将 <c>level</c> 归一化到至少 1 后去重,并保留该 level 首个节点的真实参数包。
    /// 内置 provider 只读取 level;消费者自定义 provider 若让同 level 节点的其它参数不同,
    /// 当前按 level 键控的快照使用首个节点的参数和 NodeId。
    /// </summary>
    protected virtual IReadOnlyDictionary<int, Dictionary<string, System.Text.Json.JsonElement>?> ResolveLeaderLevels(
        WfModel model)
    {
        var levels = new LeaderLevels();
        foreach (var node in WfModelIndex.Build(model).Nodes)
        {
            var assignee = node.Props?.Assignee;
            if (assignee is null ||
                !string.Equals(assignee.Provider, ApproverProviderKeys.MultiLeader, StringComparison.Ordinal))
                continue;

            var level = Math.Max(1, ApproverParamReader.GetInt(assignee.Params, "level", 1));
            if (levels.TryAdd(level, assignee.Params))
                levels.NodeIds.Add(level, node.Id);
        }

        return levels;
    }

    /// <summary>
    /// 发起时按每个 distinct level 分别算快照;模型无 multiLeader 节点则返回 <c>null</c>(不存)。
    /// 每次保留节点真实参数并覆盖归一化后的 level;<c>LeaderChainByLevel = null</c> 避免自引用,
    /// provider 自然走实时上溯。各级结果原样存(启用过滤后,运行期不再二次过滤)。
    /// </summary>
    protected virtual async Task<IReadOnlyDictionary<int, IReadOnlyList<long>>?> SnapshotLeaderChainsAsync(
        long starterUserId,
        long? starterOrgId,
        IReadOnlyDictionary<int, Dictionary<string, System.Text.Json.JsonElement>?> leaderLevels,
        CancellationToken cancellationToken)
    {
        if (leaderLevels.Count == 0)
            return null;

        var snapshot = leaderLevels as LeaderLevels;
        var chains = new Dictionary<int, IReadOnlyList<long>>();
        foreach (var (level, nodeParams) in leaderLevels.OrderBy(pair => pair.Key))
        {
            var levelParams = nodeParams is null
                ? new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal)
                : new Dictionary<string, System.Text.Json.JsonElement>(nodeParams, StringComparer.Ordinal);
            levelParams["level"] = System.Text.Json.JsonSerializer.SerializeToElement(level);

            chains[level] = await approverResolver.ResolveAsync(
                ApproverProviderKeys.MultiLeader,
                new ApproverResolveContext
                {
                    InstanceId = snapshot?.Instance?.Id,
                    BusinessKey = snapshot?.Instance?.BusinessKey,
                    VariablesJson = snapshot?.Instance?.VariablesJson,
                    NodeId = snapshot?.NodeIds.GetValueOrDefault(level),
                    InitiatorUserId = starterUserId,
                    InitiatorOrgId = starterOrgId,
                    Params = levelParams,
                    LeaderChainByLevel = null,
                },
                cancellationToken);
        }

        return chains;
    }

    /// <summary>
    /// 重提:仅发起人、仅退回后无活跃待办的 Running 实例可重提 → 重算 multiLeader 快照 → token/实例回到
    /// start → 入队 EnterNode(start),从头重走一遍(连已批过的节点也重新审)。复用同一实例行,不新建实例。
    /// </summary>
    protected virtual async Task<WfExecutionContext> BeginResubmitAsync(
        ISqlSugarClient db,
        ResubmitInstanceCmd cmd,
        CancellationToken cancellationToken)
    {
        var instance = await db.Queryable<WfInstance>()
            .ClearFilter<IOrgScoped>()
            .Where(i => i.Id == cmd.InstanceId)
            .FirstAsync();
        if (instance is null)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.InstanceNotFound);
        if (instance.Status != WfInstanceStatus.Running)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.InstanceStatusConflict);
        if (instance.StarterUserId != cmd.CallerUserId)
        {
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.ResubmitNotAllowed,
                new Dictionary<string, object?> { ["reason"] = "notStarter" });
        }

        var activeTokens = await db.Queryable<WfToken>()
            .Where(t => t.InstanceId == instance.Id && t.Status == WfTokenStatus.Active)
            .ToListAsync();
        if (activeTokens.Count != 1 || activeTokens[0].ParentTokenId is not null || activeTokens[0].ForkId is not null)
        {
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.ResubmitNotAllowed,
                new Dictionary<string, object?> { ["reason"] = "parallelForkActive" });
        }
        var token = activeTokens[0];

        if (await db.Queryable<WfTask>().AnyAsync(t => t.TokenId == token.Id))
        {
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.ResubmitNotAllowed,
                new Dictionary<string, object?> { ["reason"] = "hasActiveTask" });
        }

        var version = await db.Queryable<WfDefinitionVersion>()
            .Where(v => v.Id == instance.DefinitionVersionId)
            .FirstAsync();
        if (version is null)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.DefinitionVersionNotFound);

        var model = WfModelJson.Deserialize(version.ModelJson)
                    ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.ModelInvalid);
        if (!model.AllowDirectResubmit)
            throw WorkflowErrorCode.ModelActionDisabled(WorkflowErrorCode.ResubmitNotAllowed);

        var variablesJson = await WfFormRuntime.ApplyAsync(
            db,
            enabled: HasBuiltinForm(model),
            schema: model.FormSchema,
            currentJson: instance.VariablesJson,
            submittedJson: cmd.VariablesJson,
            permissions: null,
            cancellationToken: cancellationToken,
            actorUserId: cmd.CallerUserId,
            allowAnyFileOwner: cmd.AllowAnyFileOwner);

        var binding = new WfFormBindContext
        {
            InstanceId = instance.Id,
            DefinitionId = version.DefinitionId,
            DefinitionVersionId = instance.DefinitionVersionId,
            ActorUserId = cmd.CallerUserId,
            Comment = cmd.Comment,
            NodeId = model.Root.Id,
            BusinessKey = instance.BusinessKey,
            VariablesJson = variablesJson,
            Status = WfInstanceStatus.Running,
            StarterUserId = instance.StarterUserId,
        };
        await _formBinders.ValidateOnStartAsync(binding, cancellationToken);

        if (cmd.VariablesJson is not null)
            instance.VariablesJson = variablesJson;
        if (cmd.SelectedUserIdsByNode is not null)
        {
            instance.SelectedUserIdsJson = System.Text.Json.JsonSerializer.Serialize(
                cmd.SelectedUserIdsByNode, WfModelJson.Options);
        }

        long? starterOrgId = null;
        var starter = await db.Queryable<TenonAdmin.Services.SysUser>()
            .Where(u => u.Id == instance.StarterUserId)
            .FirstAsync();
        if (starter is not null)
            starterOrgId = starter.OrgId;

        var leaderChainByLevel = await SnapshotLeaderChainsAsync(
            instance.StarterUserId, starterOrgId, LeaderLevelsFor(model, instance), cancellationToken);
        instance.LeaderChainJson = leaderChainByLevel is null
            ? null
            : System.Text.Json.JsonSerializer.Serialize(leaderChainByLevel, WfModelJson.Options);

        // ctx 有意构造在两条 UPDATE **之前**:重提此前全程无 CAS 锚点(两处 Updateable(entity) 都是无条件,
        // 上面的「无活跃任务」校验只是读),双击重提会让两个事务都通过校验、都 Plan(EnterNodeOp(root)) →
        // 同一节点两套 wf_task/actor + 两条 InstanceResubmitted + 两次通知,批掉一个还会留孤儿。
        // 锚点落在 token 而不是实例:重提不改实例状态(Running → Running),没有可锚的状态变化;而 token
        // 的 NodeId 归零**就是**这次重提的状态推进,锚在它上面既是真锚点也符合 §4.1 的原文形状。
        var agenda = new WfAgenda();
        var ctx = new WfExecutionContext
        {
            Db = db,
            Agenda = agenda,
            ApproverResolver = approverResolver,
            Delegation = delegation,
            FormBinder = _formBinders,
            Options = options,
            TimeProvider = timeProvider,
            ConditionEvaluator = conditionEvaluator,
            Notifier = notifier,
            RequestId = cmd.RequestId,
            ActorType = WfHistoryActorType.Human,
            ActorUserId = cmd.CallerUserId,
            OperationComment = cmd.Comment,
            IdGenerator = idGenerator,
            Instance = instance,
            Token = token,
            Model = model,
            DefinitionVersion = version,
            SelectedUserIdsByNode = cmd.SelectedUserIdsByNode
                                    ?? DeserializeSelectedUsers(instance.SelectedUserIdsJson),
            StarterOrgId = starterOrgId,
            LeaderChainByLevel = leaderChainByLevel,
        };

        // 重提会复用同一 token 并从 start 生成新的 NodeVisitId。旧 visit 上可能仍有 Pending/
        // RetryScheduled/Running 的自动 execution：若不在同一事务里先使其失效，事务外已返回的
        // handler 会带着仍有效的 execution fence 回写，并按旧节点推进新 visit 的 token。
        // 写锁顺序刻意与完成路径一致：execution → token。完成 tx2 先 fence-CAS execution，随后
        // EnterNodeOp 才领取 token；若这里反过来先拿 token 再等 execution，两个事务会形成死锁环。
        // token CAS 仍是重提并发胜负的唯一锚点：CAS 输掉时整个事务会回滚下面的 invalidation。
        await InvalidateActiveNodeExecutionsForResubmitAsync(
            db,
            instance.Id,
            token.Id,
            timeProvider.GetUtcNow().UtcDateTime,
            cancellationToken);

        // 本事务的 token 级 CAS。输的那一边抛 48004(reason=tokenVersionConflict)→ 整事务回滚，
        // 包括上面先拿到的 execution 行锁与 invalidation，故不会留下半取消状态。
        await ctx.ClaimTokenAsync(WfTokenStatus.Active, cancellationToken);

        await db.Updateable(instance)
            .UpdateColumns(i => new { i.VariablesJson, i.LeaderChainJson, i.SelectedUserIdsJson, i.UpdateTime, i.UpdateUserId })
            .ExecuteCommandAsync();

        token.NodeId = model.Root.Id;
        await db.Updateable(token)
            .UpdateColumns(t => new { t.NodeId, t.UpdateTime, t.UpdateUserId })
            .ExecuteCommandAsync();

        await ctx.AppendHistoryAsync(
            WfHistoryEventType.InstanceResubmitted,
            model.Root.Id,
            new { starterUserId = cmd.CallerUserId },
            cancellationToken);

        await _formBinders.OnInstanceResubmittingAsync(binding, cancellationToken);
        agenda.Plan(new EnterNodeOp(model.Root));
        return ctx;
    }

}
