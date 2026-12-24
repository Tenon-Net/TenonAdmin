using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Workflow;

public partial class WorkflowEngine
{
    /// <summary>完成待办:加载运行态 → 入队 CompleteTaskOp。</summary>
    protected virtual async Task<WfExecutionContext> BeginCompleteAsync(
        ISqlSugarClient db,
        CompleteTaskCmd cmd,
        CancellationToken cancellationToken)
    {
        var state = await LoadTaskBeginStateAsync(
            db,
            cmd.TaskId,
            new TaskBeginOptions(
                WorkflowErrorCode.InstanceStatusConflict,
                WorkflowErrorCode.TokenNotFound,
                LoadStarterOrgId: true),
            cancellationToken);
        var ctx = CreateTaskExecutionContext(db, cmd.RequestId, cmd.UserId, state);
        ctx.Agenda.Plan(new CompleteTaskOp(state.Task, cmd.UserId, cmd.Action, cmd.Comment, cmd.VariablesJson, cmd.AllowAnyFileOwner));
        return ctx;
    }

    private static bool HasBuiltinForm(WfModel model) =>
        model.FormSchema is not null && string.IsNullOrWhiteSpace(model.FormComponent);

    private static readonly TaskBeginOptions ReassignmentBeginOptions = new(
        WorkflowErrorCode.InstanceStatusConflict,
        WorkflowErrorCode.TokenNotFound);

    private static readonly TaskBeginOptions SignBeginOptions = new(
        WorkflowErrorCode.SignNotAllowed,
        WorkflowErrorCode.SignNotAllowed,
        InstanceStatusReason: "instanceNotRunning",
        TokenStatusReason: "tokenNotActive",
        LoadStarterOrgId: true);

    private static readonly TaskBeginOptions TakeBackBeginOptions = new(
        WorkflowErrorCode.TakeBackNotAllowed,
        WorkflowErrorCode.TakeBackNotAllowed,
        InstanceStatusReason: "instanceNotRunning",
        TokenStatusReason: "tokenNotActive",
        MissingTaskActorsImplyConflict: true,
        RequireLinearToken: true,
        LoadStarterOrgId: true);

    /// <summary>转办:加载运行态 → 入队 TransferTaskOp(不推进 token)。</summary>
    protected virtual async Task<WfExecutionContext> BeginTransferAsync(
        ISqlSugarClient db,
        TransferTaskCmd cmd,
        CancellationToken cancellationToken)
    {
        var state = await LoadTaskBeginStateAsync(
            db, cmd.TaskId, ReassignmentBeginOptions, cancellationToken);
        if (!state.Model.AllowTransfer)
            throw WorkflowErrorCode.ModelActionDisabled(WorkflowErrorCode.TransferNotAllowed);
        var ctx = CreateTaskExecutionContext(db, cmd.RequestId, cmd.UserId, state);
        ctx.Agenda.Plan(new TransferTaskOp(state.Task, cmd.UserId, cmd.ToUserId, cmd.Comment));
        return ctx;
    }

    /// <summary>
    /// 委托(一次性):加载运行态 → 入队 DelegateTaskOp(不推进 token)。准入与转办逐字同款——
    /// 待办是否还在、实例是否 Running、token 是否活跃;「只有当前 Pending 办理人有权委托」由
    /// <see cref="DelegateTaskOp"/> 的 actor CAS 认领兜住(认领不到即 <c>TaskConflict</c>)。
    /// 有意不与 <see cref="BeginTransferAsync"/> 合并成一个泛型方法:<c>BeginXxxAsync</c> 是消费者
    /// 覆写单个动词准入逻辑的入口,合并会让「只想改委托的准入」变成「必须连转办一起复制」。
    /// </summary>
    protected virtual async Task<WfExecutionContext> BeginDelegateAsync(
        ISqlSugarClient db,
        DelegateTaskCmd cmd,
        CancellationToken cancellationToken)
    {
        var state = await LoadTaskBeginStateAsync(
            db, cmd.TaskId, ReassignmentBeginOptions, cancellationToken);
        if (!state.Model.AllowDelegate)
            throw WorkflowErrorCode.ModelActionDisabled(WorkflowErrorCode.DelegateNotAllowed);
        var ctx = CreateTaskExecutionContext(db, cmd.RequestId, cmd.UserId, state);
        ctx.Agenda.Plan(new DelegateTaskOp(state.Task, cmd.UserId, cmd.ToUserId, cmd.Comment));
        return ctx;
    }

    /// <summary>加签/减签:加载运行态，在同一事务中只改变当前任务的办理人集合。</summary>
    protected virtual async Task<WfExecutionContext> BeginSignAsync(
        ISqlSugarClient db,
        SignTaskCmd cmd,
        bool add,
        CancellationToken cancellationToken)
    {
        var state = await LoadTaskBeginStateAsync(db, cmd.TaskId, SignBeginOptions, cancellationToken);
        var ctx = CreateTaskExecutionContext(db, cmd.RequestId, cmd.UserId, state);

        if (add)
            ctx.Agenda.Plan(new AddSignTaskOp(state.Task, cmd.UserId, cmd.TargetUserId, cmd.Comment));
        else
            ctx.Agenda.Plan(new RemoveSignTaskOp(state.Task, cmd.UserId, cmd.TargetUserId, cmd.Comment));
        return ctx;
    }

    /// <summary>拿回:加载运行态,目标由 TakeBackTaskOp 从本人最近审批历史解析。</summary>
    protected virtual async Task<WfExecutionContext> BeginTakeBackAsync(
        ISqlSugarClient db,
        TakeBackTaskCmd cmd,
        CancellationToken cancellationToken)
    {
        var state = await LoadTaskBeginStateAsync(db, cmd.TaskId, TakeBackBeginOptions, cancellationToken);
        var ctx = CreateTaskExecutionContext(db, cmd.RequestId, cmd.UserId, state);
        ctx.Agenda.Plan(new TakeBackTaskOp(state.Task, cmd.UserId, cmd.Comment));
        return ctx;
    }

    private async Task<TaskBeginState> LoadTaskBeginStateAsync(
        ISqlSugarClient db,
        long taskId,
        TaskBeginOptions beginOptions,
        CancellationToken cancellationToken)
    {
        var task = await db.Queryable<WfTask>().Where(item => item.Id == taskId).FirstAsync(cancellationToken);
        if (task is null)
        {
            var completed = (beginOptions.MissingTaskActorsImplyConflict
                             && await db.Queryable<WfTaskActor>()
                                 .AnyAsync(item => item.TaskId == taskId, cancellationToken))
                            || await db.Queryable<WfHisTask>()
                                .AnyAsync(item => item.TaskId == taskId, cancellationToken);
            throw WorkflowErrorCode.Exception(
                completed ? WorkflowErrorCode.TaskConflict : WorkflowErrorCode.TaskNotFound);
        }

        var instance = await db.Queryable<WfInstance>()
            .ClearFilter<IOrgScoped>()
            .Where(item => item.Id == task.InstanceId)
            .FirstAsync(cancellationToken);
        if (instance is null)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.InstanceNotFound);
        if (instance.Status != WfInstanceStatus.Running)
            throw BeginStateException(beginOptions.InstanceStatusErrorCode, beginOptions.InstanceStatusReason);

        var token = await db.Queryable<WfToken>()
            .Where(item => item.Id == task.TokenId && item.Status == WfTokenStatus.Active)
            .FirstAsync(cancellationToken);
        if (token is null)
            throw BeginStateException(beginOptions.TokenStatusErrorCode, beginOptions.TokenStatusReason);
        if (beginOptions.RequireLinearToken && (token.ParentTokenId is not null || token.ForkId is not null))
            throw BeginStateException(beginOptions.TokenStatusErrorCode, "parallelToken");

        var version = await db.Queryable<WfDefinitionVersion>()
            .Where(item => item.Id == instance.DefinitionVersionId)
            .FirstAsync(cancellationToken);
        if (version is null)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.DefinitionVersionNotFound);
        var model = WfModelJson.Deserialize(version.ModelJson)
                    ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.ModelInvalid);

        long? starterOrgId = null;
        if (beginOptions.LoadStarterOrgId)
        {
            var starter = await db.Queryable<TenonAdmin.Services.SysUser>()
                .Where(user => user.Id == instance.StarterUserId)
                .FirstAsync(cancellationToken);
            starterOrgId = starter?.OrgId;
        }

        return new TaskBeginState(task, instance, token, version, model, starterOrgId);
    }

    private WfExecutionContext CreateTaskExecutionContext(
        ISqlSugarClient db,
        string? requestId,
        long? actorUserId,
        TaskBeginState state,
        WfHistoryActorType actorType = WfHistoryActorType.Human) => new()
    {
        Db = db,
        Agenda = new WfAgenda(),
        ApproverResolver = approverResolver,
        Delegation = delegation,
        FormBinder = _formBinders,
        Options = options,
        TimeProvider = timeProvider,
        ConditionEvaluator = conditionEvaluator,
        Notifier = notifier,
        RequestId = requestId,
        ActorType = actorType,
        ActorUserId = actorUserId,
        IdGenerator = idGenerator,
        Instance = state.Instance,
        Token = state.Token,
        Model = state.Model,
        DefinitionVersion = state.DefinitionVersion,
        SelectedUserIdsByNode = DeserializeSelectedUsers(state.Instance.SelectedUserIdsJson),
        StarterOrgId = state.StarterOrgId,
        LeaderChainByLevel = DeserializeLeaderChainsByLevel(state.Instance.LeaderChainJson),
    };

    private static AdminException BeginStateException(int code, string? reason) =>
        WorkflowErrorCode.Exception(
            code,
            reason is null ? null : new Dictionary<string, object?> { ["reason"] = reason });

    private sealed record TaskBeginOptions(
        int InstanceStatusErrorCode,
        int TokenStatusErrorCode,
        string? InstanceStatusReason = null,
        string? TokenStatusReason = null,
        bool MissingTaskActorsImplyConflict = false,
        bool RequireLinearToken = false,
        bool LoadStarterOrgId = false);

    private sealed record TaskBeginState(
        WfTask Task,
        WfInstance Instance,
        WfToken Token,
        WfDefinitionVersion DefinitionVersion,
        WfModel Model,
        long? StarterOrgId);

    /// <summary>撤销:仅发起人、仅无人已批的 Running 实例 → 入队 CancelInstanceOp。</summary>
    protected virtual async Task<WfExecutionContext> BeginCancelAsync(
        ISqlSugarClient db, CancelInstanceCmd cmd, CancellationToken cancellationToken)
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
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.CancelNotAllowed,
                new Dictionary<string, object?> { ["reason"] = "notStarter" });
        }

        if (await db.Queryable<WfHisTask>()
                .AnyAsync(h => h.InstanceId == instance.Id && h.Action == WfTaskAction.Approve, cancellationToken))
        {
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.CancelNotAllowed,
                new Dictionary<string, object?> { ["reason"] = "alreadyApproved" });
        }

        var version = await db.Queryable<WfDefinitionVersion>()
            .Where(v => v.Id == instance.DefinitionVersionId)
            .FirstAsync(cancellationToken);
        if (version is null)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.DefinitionVersionNotFound);

        var model = WfModelJson.Deserialize(version.ModelJson)
                    ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.ModelInvalid);
        if (!model.AllowCancel)
            throw WorkflowErrorCode.ModelActionDisabled(WorkflowErrorCode.CancelNotAllowed);

        // 版本必须在「无人同意」复查之前拍下来,并且一直用到 token CAS。
        // 中间如果重读,读提交会看到并发同意提交后的新版本,WHERE version=@new 仍然命中。
        var observedTokens = await db.Queryable<WfToken>()
            .Where(t => t.InstanceId == instance.Id
                        && (t.Status == WfTokenStatus.Active || t.Status == WfTokenStatus.WaitingJoin))
            .ToListAsync(cancellationToken);
        if (await db.Queryable<WfHisTask>()
                .AnyAsync(h => h.InstanceId == instance.Id && h.Action == WfTaskAction.Approve, cancellationToken))
        {
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.CancelNotAllowed,
                new Dictionary<string, object?> { ["reason"] = "alreadyApproved" });
        }

        var token = observedTokens.FirstOrDefault(t => t.Status == WfTokenStatus.Active);
        if (token is null)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.TokenNotFound);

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
            CancelTokenSnapshot = observedTokens,
            Model = model,
            DefinitionVersion = version,
            SelectedUserIdsByNode = DeserializeSelectedUsers(instance.SelectedUserIdsJson),
            LeaderChainByLevel = DeserializeLeaderChainsByLevel(instance.LeaderChainJson),
        };

        agenda.Plan(new CancelInstanceOp());
        return ctx;
    }

    /// <summary>管理员强制转办:加载运行中实例的一个活跃 token,入队补建或改派。</summary>
    protected virtual async Task<WfExecutionContext> BeginAdminForceTransferAsync(
        ISqlSugarClient db, AdminForceTransferCmd cmd, CancellationToken cancellationToken)
    {
        var ctx = await LoadAdminContextAsync(
            db, cmd.InstanceId, cmd.AdminUserId, cmd.RequestId, cmd.NodeId,
            requireUniqueToken: true, cancellationToken);
        ctx.Agenda.Plan(new AdminForceTransferOp(cmd.ToUserId, cmd.Reason));
        return ctx;
    }

    /// <summary>管理员终止:加载运行中实例,入队终止操作。多个活跃 token 一并收掉。</summary>
    protected virtual async Task<WfExecutionContext> BeginAdminTerminateAsync(
        ISqlSugarClient db, AdminTerminateCmd cmd, CancellationToken cancellationToken)
    {
        var ctx = await LoadAdminContextAsync(
            db, cmd.InstanceId, cmd.AdminUserId, cmd.RequestId, nodeId: null,
            requireUniqueToken: false, cancellationToken);
        ctx.Agenda.Plan(new AdminTerminateOp(cmd.Reason));
        return ctx;
    }

    /// <summary>管理员跳过阻断节点:只针对一个活跃 token。</summary>
    protected virtual async Task<WfExecutionContext> BeginAdminSkipAsync(
        ISqlSugarClient db, AdminSkipNodeCmd cmd, CancellationToken cancellationToken)
    {
        var ctx = await LoadAdminContextAsync(
            db, cmd.InstanceId, cmd.AdminUserId, cmd.RequestId, cmd.NodeId,
            requireUniqueToken: true, cancellationToken);
        ctx.Agenda.Plan(new AdminSkipNodeOp(cmd.Reason));
        return ctx;
    }

    /// <summary>管理员强制退回:加载运行中实例,整实例收口并回退到目标节点(缺省起点)等待发起人重提。</summary>
    protected virtual async Task<WfExecutionContext> BeginAdminForceReturnAsync(
        ISqlSugarClient db, AdminForceReturnCmd cmd, CancellationToken cancellationToken)
    {
        var ctx = await LoadAdminContextAsync(
            db, cmd.InstanceId, cmd.AdminUserId, cmd.RequestId, nodeId: null,
            requireUniqueToken: false, cancellationToken);
        ctx.Agenda.Plan(new AdminForceReturnOp(cmd.TargetNodeId, cmd.Reason));
        return ctx;
    }

    /// <summary>
    /// 加载管理员干预要用的运行态。机构数据范围与监控列表一致,不跨机构清过滤器。
    /// <paramref name="requireUniqueToken"/> 为真时:传了节点就找那个活跃 token,否则必须恰好一个。
    /// </summary>
    protected virtual async Task<WfExecutionContext> LoadAdminContextAsync(
        ISqlSugarClient db,
        long instanceId,
        long adminUserId,
        string? requestId,
        string? nodeId,
        bool requireUniqueToken,
        CancellationToken cancellationToken)
    {
        var instance = await db.Queryable<WfInstance>()
            .Where(i => i.Id == instanceId)
            .FirstAsync(cancellationToken);
        if (instance is null)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.InstanceNotFound);
        if (instance.Status != WfInstanceStatus.Running)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.InstanceStatusConflict);

        var version = await db.Queryable<WfDefinitionVersion>()
            .Where(v => v.Id == instance.DefinitionVersionId)
            .FirstAsync(cancellationToken);
        if (version is null)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.DefinitionVersionNotFound);

        var model = WfModelJson.Deserialize(version.ModelJson)
                    ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.ModelInvalid);

        var observedTokens = await db.Queryable<WfToken>()
            .Where(t => t.InstanceId == instance.Id
                        && (t.Status == WfTokenStatus.Active || t.Status == WfTokenStatus.WaitingJoin))
            .ToListAsync(cancellationToken);
        var active = observedTokens.Where(t => t.Status == WfTokenStatus.Active).ToList();
        if (active.Count == 0)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.TokenNotFound);

        var named = string.IsNullOrWhiteSpace(nodeId) ? null : nodeId.Trim();
        WfToken token;
        if (named is not null)
        {
            token = active.FirstOrDefault(t => t.NodeId == named)
                    ?? throw WorkflowErrorCode.Exception(
                        WorkflowErrorCode.AdminInterventionNotAllowed,
                        new Dictionary<string, object?> { ["reason"] = "nodeNotActive", ["nodeId"] = named });
        }
        else if (!requireUniqueToken)
        {
            token = active[0];
        }
        else if (active.Count == 1)
        {
            token = active[0];
        }
        else
        {
            throw WorkflowErrorCode.Exception(
                WorkflowErrorCode.AdminInterventionNotAllowed,
                new Dictionary<string, object?> { ["reason"] = "ambiguousNode" });
        }

        var starter = await db.Queryable<TenonAdmin.Services.SysUser>()
            .Where(u => u.Id == instance.StarterUserId)
            .FirstAsync(cancellationToken);

        return new WfExecutionContext
        {
            Db = db,
            Agenda = new WfAgenda(),
            ApproverResolver = approverResolver,
            Delegation = delegation,
            FormBinder = _formBinders,
            Options = options,
            TimeProvider = timeProvider,
            ConditionEvaluator = conditionEvaluator,
            Notifier = notifier,
            RequestId = requestId,
            ActorType = WfHistoryActorType.Human,
            ActorUserId = adminUserId,
            IdGenerator = idGenerator,
            Instance = instance,
            Token = token,
            CancelTokenSnapshot = observedTokens,
            Model = model,
            DefinitionVersion = version,
            SelectedUserIdsByNode = DeserializeSelectedUsers(instance.SelectedUserIdsJson),
            StarterOrgId = starter?.OrgId,
            LeaderChainByLevel = DeserializeLeaderChainsByLevel(instance.LeaderChainJson),
        };
    }

    /// <summary>退回:加载运行态 → 入队 ReturnTaskOp(关闭当前待办、token 回退,Agenda 留空等重提)。</summary>
    protected virtual async Task<WfExecutionContext> BeginReturnAsync(
        ISqlSugarClient db,
        ReturnTaskCmd cmd,
        CancellationToken cancellationToken)
    {
        var state = await LoadTaskBeginStateAsync(
            db,
            cmd.TaskId,
            new TaskBeginOptions(
                WorkflowErrorCode.InstanceStatusConflict,
                WorkflowErrorCode.TokenNotFound),
            cancellationToken);
        if (!state.Model.AllowReturn)
            throw WorkflowErrorCode.ModelActionDisabled(WorkflowErrorCode.ReturnNotAllowed);

        var ctx = CreateTaskExecutionContext(db, cmd.RequestId, cmd.UserId, state);
        ctx.Agenda.Plan(new ReturnTaskOp(state.Task, cmd.UserId, cmd.TargetNodeId, cmd.Comment));
        return ctx;
    }

    /// <summary>
    /// 超时触发:准入(同转办)→ 按 §14.1 领取到期待办 → 解析当前 Pending 办理人 → 写
    /// <see cref="WfHistoryEventType.TimeoutFired"/> → 按签核模式入队等价的人工动作 Op。
    /// <para><b>身份只能是当前 Pending 办理人。</b><see cref="CompleteTaskOp"/> 的 actor 认领是
    /// <c>WHERE TaskId=@id AND UserId=@caller AND Status=Pending</c> 且影响行数必须为 1,传系统账号
    /// 必然认领不到;要换身份就得松掉人工路径的「仅本人可办」这条承重校验。所以
    /// <c>wf_his_task.Action</c> 记的是**原生动词**(<c>Approve</c>/<c>Reject</c>/<c>Transfer</c>),
    /// 真相由同事务的 <c>TimeoutFired</c> 事件与 <see cref="TimeoutFireCmd.Comment"/> 说明。</para>
    /// <para><b>刻意不给超时造新的 <see cref="WfTaskAction"/> 值。</b>新值会同时静默破坏两处语义:
    /// <see cref="BeginCancelAsync"/> 的撤销准入只认 <see cref="WfTaskAction.Approve"/>(超时自动通过过的
    /// 实例会变成还能撤销),<c>EnterNodeOp.ResolveAdjacentApprovedUserIdsAsync</c> 的基线白名单只认
    /// <c>Approve|Reject|Return</c>(超时自动通过的节点不进去重基线)。而枚举值一旦发版落进消费者库
    /// 就不可回退。要区分人/机器动作的正确补法是将来加一个可空列。</para>
    /// </summary>
    protected virtual async Task<WfExecutionContext> BeginTimeoutAsync(
        ISqlSugarClient db,
        TimeoutFireCmd cmd,
        CancellationToken cancellationToken)
    {
        if (cmd.Action == WfTimeoutAction.Remind)
        {
            // 提醒不改任何状态,故不进引擎(也不做版本 CAS,否则办理人会为了一条提醒收到 48007)。
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.OperationFailed,
                new Dictionary<string, object?> { ["action"] = cmd.Action.ToString() });
        }

        var state = await LoadTaskBeginStateAsync(
            db,
            cmd.TaskId,
            new TaskBeginOptions(
                WorkflowErrorCode.InstanceStatusConflict,
                WorkflowErrorCode.TokenNotFound,
                LoadStarterOrgId: true),
            cancellationToken);
        // 超时是系统扫出来的,没有"用户这一次点击"的身份 —— null 是语义,不是遗漏。
        var ctx = CreateTaskExecutionContext(db, null, null, state, WfHistoryActorType.Timeout);

        await ClaimDueTaskAsync(ctx, state.Task, cmd.ExpectedVersion, cancellationToken);

        var pending = await ResolvePendingActorsAsync(ctx, state.Task, cancellationToken);
        if (pending.Count == 0)
        {
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.TaskConflict,
                new Dictionary<string, object?> { ["taskId"] = state.Task.Id });
        }

        await PlanTimeoutOpsAsync(ctx, state.Task, cmd, pending, cancellationToken);
        return ctx;
    }

    /// <summary>
    /// 领取一件到期待办(设计规划 §14.1):<c>taskId + Version + DueTime &lt;= now</c> 条件更新,
    /// 影响行数 ≠ 1 表示人工动作(或另一个执行者)已经胜出 → <see cref="WorkflowErrorCode.TaskConflict"/>。
    /// <para><b>领取后必须把新 <see cref="WfTask.Version"/> 写回内存实例</b>:随后入队的
    /// <see cref="CompleteTaskOp"/> / <see cref="ReassignTaskOpBase"/> 各自还要做一次任务级 CAS,
    /// 不写回它们就会对着旧版本号抛一个**假的** <c>TaskConflict</c>。一个事务里 <c>Version</c> 前进两次
    /// 是正常的。</para>
    /// </summary>
    protected virtual async Task ClaimDueTaskAsync(
        WfExecutionContext ctx,
        WfTask task,
        int expectedVersion,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = ctx.TimeProvider.GetLocalNow().DateTime;
        var claimed = await ctx.Db.Updateable<WfTask>()
            .SetColumns(t => new WfTask { Version = expectedVersion + 1 })
            .Where(t => t.Id == task.Id && t.Version == expectedVersion
                        && t.DueTime != null && t.DueTime <= now)
            .ExecuteCommandAsync();
        if (claimed != 1)
        {
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.TaskConflict,
                new Dictionary<string, object?> { ["taskId"] = task.Id });
        }
        task.Version = expectedVersion + 1;
    }

    /// <summary>
    /// 本待办当前的 Pending 审批人,按 <c>Sort</c>、<c>Id</c> 升序(顺序会签里只会有一位)。
    /// </summary>
    protected virtual async Task<IReadOnlyList<long>> ResolvePendingActorsAsync(
        WfExecutionContext ctx,
        WfTask task,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await ctx.Db.Queryable<WfTaskActor>()
            .Where(a => a.TaskId == task.Id && a.Status == WfActorStatus.Pending
                        && a.ActorType == WfActorType.Approver)
            .OrderBy(a => a.Sort, OrderByType.Asc)
            .OrderBy(a => a.Id, OrderByType.Asc)
            .Select(a => a.UserId)
            .ToListAsync();
    }

    /// <summary>
    /// 写 <see cref="WfHistoryEventType.TimeoutFired"/>,再按签核模式入队等价的人工动作 Op。
    /// <para><b>只有会签(<see cref="WfSignMode.All"/>)的自动通过才对每个 Pending 各入队一个</b>,
    /// 其余一律恰好一个,这不是简化而是必须:</para>
    /// <list type="bullet">
    /// <item><see cref="WfSignMode.Any"/>——<c>CompleteTaskOp.TryPassAsync</c> 的或签分支直接通过,
    /// 第一个 Op 就把 <c>wf_task</c>/<c>wf_task_actor</c> **物理删除**;若对多个 Pending 各入队一个,
    /// 第二个 Op 的任务级 CAS 影响行数为 0 → <c>TaskConflict</c> → **整个事务回滚**,现象是
    /// 「超时什么都没干」,极难从日志看出原因。</item>
    /// <item><see cref="WfSignMode.All"/>——会签分支看「还有没有 Pending」,只批一个不会通过,节点原地
    /// 不动、下次扫描再来,超时对会签节点等于失效。多个 Op 串在同一 Agenda 里安全:它们改的是**同一个**
    /// <see cref="WfTask"/> 实例,后一个的 CAS 因此对得上。</item>
    /// <item><see cref="WfSignMode.Sequential"/>——只有一位 Pending(其余 <c>Waiting</c>)。批掉他会晋级
    /// 下一位,任务行仍在、<c>DueTime</c> 仍是过去 → 下一拍继续自动通过下一位,逐轮级联直到节点通过。
    /// 这是可接受且可解释的行为(「这个节点整体超时了」),不是缺陷。</item>
    /// <item>自动拒绝一律恰好一个——一票否决,<c>CompleteTaskOp</c> 的拒绝分支自带
    /// <c>skipRemaining</c>。</item>
    /// </list>
    /// <para><b>⚠ 语义空白(已知,未定案):会签(<see cref="WfSignMode.All"/>)下的超时自动转办只改派
    /// <c>actors[0]</c>,却把整行的 <c>DueTime</c> 清掉</b> —— 剩下的 Pending 办理人从此不受任何超时约束。
    /// 「转办」这个动作本身是任务级的(一次只换一个人),而 <c>DueTime</c> 是任务级的(一行只有一个),
    /// 两者在会签上对不齐;清 <c>DueTime</c> 又是不清就无限重触发的必需品(见下面 Transfer 分支的注释)。
    /// 三种可能的定案(改派全部 Pending / 只清到最后一位办理完 / 会签节点禁用 <c>Transfer</c>)都不是本轮
    /// 能顺手定的产品判断,已记 <c>## Findings</c> 挂 Task 10 补用例与定案。</para>
    /// </summary>
    protected virtual async Task PlanTimeoutOpsAsync(
        WfExecutionContext ctx,
        WfTask task,
        TimeoutFireCmd cmd,
        IReadOnlyList<long> pendingUserIds,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var actForAll = cmd.Action == WfTimeoutAction.AutoPass && task.SignMode == WfSignMode.All;
        var actors = actForAll ? pendingUserIds : pendingUserIds.Take(1).ToList();

        await ctx.AppendHistoryAsync(
            WfHistoryEventType.TimeoutFired,
            task.NodeId,
            new
            {
                taskId = task.Id,
                action = cmd.Action.ToString(),
                actedAsUserIds = actors,
                dueTime = task.DueTime,
                transferUserId = cmd.TransferUserId,
            },
            cancellationToken);

        switch (cmd.Action)
        {
            case WfTimeoutAction.AutoPass:
                foreach (var userId in actors)
                    ctx.Agenda.Plan(new CompleteTaskOp(task, userId, WfTaskAction.Approve, cmd.Comment));
                return;

            case WfTimeoutAction.AutoReject:
                ctx.Agenda.Plan(new CompleteTaskOp(task, actors[0], WfTaskAction.Reject, cmd.Comment));
                return;

            case WfTimeoutAction.Transfer:
                // 转办不删待办、不推进 token,DueTime 还留在过去 → 下一拍再扫到 → 目标已是 actor →
                // alreadyActor 抛 48010 → 每拍失败一次直到有人办掉。必须在**本事务**里清掉它
                // (放到 Job 里事后补,崩在中间就回到无限重触发)。
                await ClearDueTimeAsync(ctx, task, cancellationToken);
                ctx.Agenda.Plan(new TransferTaskOp(
                    task, actors[0], cmd.TransferUserId ?? 0, cmd.Comment));
                return;

            default:
                throw WorkflowErrorCode.Exception(WorkflowErrorCode.OperationFailed,
                    new Dictionary<string, object?> { ["action"] = cmd.Action.ToString() });
        }
    }

    /// <summary>
    /// 清掉 <see cref="WfTask.DueTime"/>(一次性升级:超时转办之后没有第二个升级目标)。
    /// 只在超时转办这条路上用——自动通过/拒绝会关掉或推进待办,顺序会签的级联是有意保留的。
    /// </summary>
    protected virtual async Task ClearDueTimeAsync(
        WfExecutionContext ctx,
        WfTask task,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await ctx.Db.Updateable<WfTask>()
            .SetColumns(t => new WfTask { DueTime = null })
            .Where(t => t.Id == task.Id)
            .ExecuteCommandAsync();
        task.DueTime = null;
    }

}
