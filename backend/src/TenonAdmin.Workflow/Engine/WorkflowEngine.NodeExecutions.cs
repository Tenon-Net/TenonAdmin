using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Workflow;

public partial class WorkflowEngine
{
    /// <summary>
    /// 重提将同一 token 从头遍历前，使其此前 visit 上还活着的自动 execution 失效。
    /// <para>这是 token 级 CAS 之后、重新进入 start 之前的同一工作流事务步骤：不写 attempt/outbox，
    /// 因为这些行的 handler 结果可能尚未知晓；已在事务外运行的旧 handler 随后提交时会因
    /// <c>Status != Running</c> 和新 Fence 双重条件失败，整笔 tx2(含 attempt/outbox/token)回滚。</para>
    /// <para>只改活跃态，既有终态审计与 outbox 保持不动；<c>Cancelled</c> 是「该 token visit 已被
    /// 重提 supersede」的 execution 行终态，而非把外部 <see cref="OperationCanceledException"/> 伪造成
    /// 一条 handler attempt。</para>
    /// </summary>
    protected virtual async Task InvalidateActiveNodeExecutionsForResubmitAsync(
        ISqlSugarClient db,
        long instanceId,
        long tokenId,
        DateTime completedAtUtc,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string? noOwner = null;
        DateTime? noLease = null;
        DateTime? noRetry = null;

        await db.Updateable<WfNodeExecution>()
            .SetColumns(e => new WfNodeExecution
            {
                Status = WfNodeExecutionStatus.Cancelled,
                Fence = e.Fence + 1,
                LeaseOwner = noOwner,
                LeaseExpiresAtUtc = noLease,
                NextRetryAtUtc = noRetry,
                CompletedTimeUtc = completedAtUtc,
            })
            .Where(e => e.InstanceId == instanceId
                        && e.TokenId == tokenId
                        && (e.Status == WfNodeExecutionStatus.Pending
                            || e.Status == WfNodeExecutionStatus.RetryScheduled
                            || e.Status == WfNodeExecutionStatus.Running))
            .ExecuteCommandAsync();
    }

    // ── M3a-1 Task 6:Execution dispatcher 回写(NodeExecutionCompletedCmd) ──────────────────

    /// <summary><see cref="ResolveRetryDelay"/> 无量值可用时的退避基数(秒),按 <c>AttemptCount</c> 指数翻倍。</summary>
    protected const int RetryBaseSeconds = 30;

    /// <summary>
    /// handler 提供的 <see cref="WfNodeExecutionResult.RetryAfter"/> 允许的上限——它来自消费者代码
    /// (trust boundary),必须钳制:<see cref="TimeSpan.Zero"/> 会热循环,过大的值会让
    /// <c>nowUtc + delay</c> 逼近 <see cref="DateTime.MaxValue"/>。
    /// </summary>
    protected static readonly TimeSpan MaxRetryAfter = TimeSpan.FromHours(24);

    /// <summary>
    /// <see cref="BeginNodeExecutionCompletedAsync"/> 的判定结果——<see cref="ResolveExecutionOutcome"/>
    /// 纯函数算出、<see cref="ClaimExecutionWritebackAsync"/> 落库、<see cref="BuildExecutionOutboxPayload(WfNodeExecution,NodeExecutionCompletedCmd,WfNodeExecutionAttempt,WfExecutionOutcome)"/>
    /// 取用。<see cref="IsTerminal"/> 决定是否入队 outbox(§4.6:只在 execution 进终态时入队)。
    /// </summary>
    protected readonly record struct WfExecutionOutcome(
        WfNodeExecutionStatus Status,
        DateTime? NextRetryAtUtc,
        DateTime? CompletedTimeUtc,
        int? ErrorCode,
        string? Summary,
        bool IsTerminal);

    /// <summary>
    /// <see cref="NodeExecutionCompletedCmd"/> 的回写:载入 execution/instance/token/version/model(只读)→
    /// <see cref="ResolveExecutionOutcome"/> 算出判定 → <see cref="ClaimExecutionWritebackAsync"/>(本 Task
    /// 全仓唯一一处 <c>Updateable&lt;WfNodeExecution&gt;</c>,fence CAS,**必须在 attempt 写入之前**——顺序颠倒
    /// 会让老 owner 用被新 worker 推高过的 <c>AttemptCount</c> 插 attempt,撞 <c>uk_wf_node_exec_attempt_no</c>,
    /// 症状伪装成唯一键 bug 而非 fence 过期)→ <see cref="WfNodeExecutionAttemptStore.AppendAsync"/> →
    /// 终态才入队 outbox → 按结果 <c>Plan</c> 对应 Op,交给 <see cref="ExecuteAsync"/> 的
    /// <see cref="RunAgendaAsync"/> 在**同一事务**里跑完。
    /// <para>本方法不写任何 <c>wf_history</c> 事件(语义契约 D7):自动节点的生命周期不写自己的历史,
    /// <c>Succeeded</c> 路径的 <c>NodeLeave</c>/<c>NodeEnter</c> 由 <see cref="TakeTransitionOp"/>/
    /// <see cref="EnterNodeOp"/> 产出,<c>ManualFallback</c> 路径的 <c>TaskCreated</c> 由
    /// <see cref="EnterNodeOp.CreateTaskAsync"/> 产出,失败/重试路径的审计事实源是
    /// <c>wf_node_execution_attempt</c>。</para>
    /// </summary>
    protected virtual async Task<WfExecutionContext> BeginNodeExecutionCompletedAsync(
        ISqlSugarClient db,
        NodeExecutionCompletedCmd cmd,
        CancellationToken cancellationToken)
    {
        var execution = await db.Queryable<WfNodeExecution>()
            .Where(e => e.Id == cmd.ExecutionId)
            .FirstAsync();
        if (execution is null)
        {
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.OperationFailed,
                new Dictionary<string, object?> { ["reason"] = "executionNotFound", ["executionId"] = cmd.ExecutionId });
        }

        // 后台 worker 没有 IDataScopeContext,IOrgScoped 全局过滤器会让本查询静默返回 0 行
        // (照抄 BeginTimeoutAsync 的姿势,同款理由)。
        var instance = await db.Queryable<WfInstance>()
            .ClearFilter<IOrgScoped>()
            .Where(i => i.Id == execution.InstanceId)
            .FirstAsync();
        if (instance is null)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.InstanceNotFound);

        var token = await db.Queryable<WfToken>()
            .Where(t => t.Id == execution.TokenId)
            .FirstAsync();
        if (token is null)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.TokenNotFound);

        var version = await db.Queryable<WfDefinitionVersion>()
            .Where(v => v.Id == execution.DefinitionVersionId)
            .FirstAsync();
        if (version is null)
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.DefinitionVersionNotFound);

        var model = WfModelJson.Deserialize(version.ModelJson)
                    ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.ModelInvalid);

        var node = WfModelIndex.Build(model).Find(execution.NodeId);
        if (node is null)
        {
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.ModelInvalid,
                new Dictionary<string, object?> { ["reason"] = "executionNodeMissing", ["nodeId"] = execution.NodeId });
        }

        long? starterOrgId = null;
        var starter = await db.Queryable<TenonAdmin.Services.SysUser>()
            .Where(u => u.Id == instance.StarterUserId)
            .FirstAsync();
        if (starter is not null)
            starterOrgId = starter.OrgId;

        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
        // AI 节点的 shadow-only 约束必须在 tx2 入口再次执行，不能相信可替换 handler 的结果类型。
        // 归一化后的结果同时用于 outcome 与 attempt，避免出现 execution 已人工兜底但 attempt 仍记成功的分裂状态。
        var result = NormalizeExecutionResult(execution, cmd.Result);
        var outcome = ResolveExecutionOutcome(execution, instance, token, result, nowUtc);

        // 本事务的第一个写操作,且必须在 AppendAsync 之前(见类注释)。
        await ClaimExecutionWritebackAsync(db, execution, cmd, outcome, cancellationToken);

        var attempt = await WfNodeExecutionAttemptStore.AppendAsync(
            db, execution, result, cmd.StartedAtUtc, cmd.EndedAtUtc, cancellationToken);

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
            // worker 派发的动作没有"用户这一次点击"的身份可言——null 是语义,不是遗漏(同 BeginTimeoutAsync)。
            RequestId = null,
            ActorType = WfHistoryActorType.Worker,
            ActorUserId = null,
            IdGenerator = idGenerator,
            Instance = instance,
            Token = token,
            Model = model,
            DefinitionVersion = version,
            SelectedUserIdsByNode = DeserializeSelectedUsers(instance.SelectedUserIdsJson),
            StarterOrgId = starterOrgId,
            LeaderChainByLevel = DeserializeLeaderChainsByLevel(instance.LeaderChainJson),
        };

        IReadOnlyList<long>? aiFallbackUsers = null;
        if (execution.NodeType == WfNodeType.AiDecision
            && outcome.Status == WfNodeExecutionStatus.ManualFallback)
        {
            aiFallbackUsers = await WfManualFallbackOp.ResolveAssigneesAsync(ctx, node, cancellationToken);
        }

        AiDecisionOutcome? aiDecision = null;
        if (execution.NodeType == WfNodeType.AiDecision)
        {
            aiDecision = result.AiDecision
                ?? throw WorkflowErrorCode.Exception(WorkflowErrorCode.OperationFailed,
                    new Dictionary<string, object?> { ["reason"] = "aiDecisionOutcomeMissing" });
            if (aiFallbackUsers is { Count: 0 })
                aiDecision = aiDecision.WithFallbackReason(AiDecisionFallbackReason.AssigneeEmpty);
            await AppendAiDecisionAuditAsync(
                db, execution, attempt, aiDecision, cmd.StartedAtUtc, cmd.EndedAtUtc, cancellationToken);
        }

        // 终态才入队(§4.6):RetryScheduled 不是终态,不入队——MessageKey 天花板是「一个 (execution,type)
        // 一条消息」,一次 execution 最多进一次终态,"终态 ⇒ 恰好一条"是唯一自洽的规则。
        if (outcome.IsTerminal)
        {
            var payload = BuildExecutionOutboxPayload(execution, cmd, attempt, outcome);
            await WfOutboxStore.EnqueueAsync(
                db, execution, WfOutboxStore.MessageTypeNodeExecutionCompleted, payload, nowUtc, cancellationToken);
        }

        switch (outcome.Status)
        {
            case WfNodeExecutionStatus.Succeeded:
                // Succeeded 复用 TakeTransitionOp(token 离开当前节点 → 求汇合 → 进下一节点或完结实例)——
                // 不用 EnterNodeOp(那是"进入",会重新生成 NodeVisitId、重写 NodeEnter 历史)。
                agenda.Plan(new TakeTransitionOp(node));
                break;

            case WfNodeExecutionStatus.ManualFallback:
                agenda.Plan(execution.NodeType == WfNodeType.AiDecision
                    ? new WfManualFallbackOp(node, aiFallbackUsers)
                    : new WfManualFallbackOp(node));
                break;

            case WfNodeExecutionStatus.RetryScheduled:
            case WfNodeExecutionStatus.Failed:
            case WfNodeExecutionStatus.Cancelled:
                // 不再前进——RetryScheduled 等下次领取;Failed/Cancelled 是终态,token 原地停住。
                break;

            default:
                throw WorkflowErrorCode.Exception(WorkflowErrorCode.OperationFailed,
                    new Dictionary<string, object?> { ["status"] = outcome.Status.ToString() });
        }

        return ctx;
    }

    /// <summary>
    /// 在 execution CAS 与 generic attempt 之后追加 AI 审计。这里仅从类型化、已校验的 outcome
    /// 投影字段，绝不读取 handler 原始响应或变量 JSON；调用方仍在同一 tx2 中，任一失败都会回滚整笔写回。
    /// </summary>
    protected virtual async Task AppendAiDecisionAuditAsync(
        ISqlSugarClient db,
        WfNodeExecution execution,
        WfNodeExecutionAttempt attempt,
        AiDecisionOutcome outcome,
        DateTime startedAtUtc,
        DateTime endedAtUtc,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ArgumentNullException.ThrowIfNull(attempt);
        ArgumentNullException.ThrowIfNull(outcome);
        cancellationToken.ThrowIfCancellationRequested();

        var proposal = outcome.Proposal;
        var proposalJson = proposal is null ? null : SerializeAiProposal(proposal);
        bool? schemaValid = outcome.ProviderResultType == AiDecisionProviderResultType.Proposal
            ? proposal is not null
            : null;
        var elapsed = endedAtUtc >= startedAtUtc ? endedAtUtc - startedAtUtc : TimeSpan.Zero;
        var latencyMilliseconds = Math.Clamp((long)elapsed.TotalMilliseconds, 0L, 86_400_000L);

        var row = new WfAiDecision
        {
            ExecutionId = execution.Id,
            AttemptNo = attempt.AttemptNo,
            InstanceId = execution.InstanceId,
            NodeId = execution.NodeId,
            ProviderResultType = outcome.ProviderResultType,
            Provider = outcome.Provider is null ? null : AiDecisionSafeInputProjector.HashAuditValue(outcome.Provider),
            Model = outcome.Model is null ? null : AiDecisionSafeInputProjector.HashAuditValue(outcome.Model),
            InputHash = outcome.InputHash,
            PromptVersion = outcome.PromptVersion is null
                ? null
                : AiDecisionSafeInputProjector.HashAuditValue(outcome.PromptVersion),
            ProposalJson = proposalJson,
            ProposalSchemaVersion = proposal?.SchemaVersion,
            SchemaValid = schemaValid,
            PolicyVersion = AiDecisionSafeInputProjector.HashAuditValue(outcome.PolicyVersion),
            PolicyClassification = outcome.PolicyClassification,
            Recommendation = outcome.Recommendation,
            Confidence = proposal?.Confidence,
            RiskFlagsJson = proposal is null
                ? null
                : System.Text.Json.JsonSerializer.Serialize(
                    proposal.RiskFlags.Select(AiDecisionSafeInputProjector.HashAuditValue), WfModelJson.Options),
            EvidenceRefsJson = proposal is null
                ? null
                : System.Text.Json.JsonSerializer.Serialize(
                    proposal.Evidence.Select(e => new
                    {
                        id = AiDecisionSafeInputProjector.HashAuditValue(e.Id),
                        source = AiDecisionSafeInputProjector.HashAuditValue(e.Source),
                        contentHash = e.ContentHash,
                    }),
                    WfModelJson.Options),
            LatencyMilliseconds = latencyMilliseconds,
            PromptTokens = outcome.PromptTokens,
            CompletionTokens = outcome.CompletionTokens,
            TotalTokens = outcome.TotalTokens,
            FallbackReason = outcome.FallbackReason,
            ShadowMode = true,
        };

        await db.Insertable(row).ExecuteCommandAsync();
    }

    /// <summary>把已验证 proposal 投影成稳定的受限 JSON；不带 rationale 以外的上下文正文。</summary>
    protected virtual string SerializeAiProposal(AiDecisionProposal proposal) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            schemaVersion = proposal.SchemaVersion,
            recommendation = proposal.Recommendation,
            confidence = proposal.Confidence,
            reasonCodes = proposal.ReasonCodes.Select(AiDecisionSafeInputProjector.HashAuditValue),
            rationale = AiDecisionSafeInputProjector.HashAuditValue(proposal.Rationale),
            evidence = proposal.Evidence.Select(e => new
            {
                id = AiDecisionSafeInputProjector.HashAuditValue(e.Id),
                source = AiDecisionSafeInputProjector.HashAuditValue(e.Source),
                contentHash = e.ContentHash,
            }),
            riskFlags = proposal.RiskFlags.Select(AiDecisionSafeInputProjector.HashAuditValue),
        }, WfModelJson.Options);

    /// <summary>
    /// tx2 的 AI shadow-only 防线。只有内置 handler 交出的「带类型化 outcome 的 ManualFallback」可原样通过；
    /// 任何可替换 handler 的成功、重试、失败或未带 outcome 的回退都收敛为不含输出正文和不可信摘要的安全回退。
    /// </summary>
    protected virtual WfNodeExecutionResult NormalizeExecutionResult(
        WfNodeExecution execution,
        WfNodeExecutionResult result)
    {
        ArgumentNullException.ThrowIfNull(execution);
        ArgumentNullException.ThrowIfNull(result);

        if (execution.NodeType != WfNodeType.AiDecision
            || (result.Type == WfNodeExecutionResultType.ManualFallback && result.AiDecision is not null))
        {
            return result;
        }

        return WfNodeExecutionResult.AiManualFallback(
            AiDecisionOutcome.ManualFallback(AiDecisionFallbackReason.ProviderFailure),
            summary: "AI 决策结果无效，已转人工处理。");
    }

    /// <summary>
    /// 将已领取但无法再构造运行上下文的永久坏 execution 隔离为 Failed。
    /// <para>
    /// 这是 <see cref="BeginNodeExecutionCompletedAsync"/> 的窄旁路，不是第二套执行链：仍在引擎的同一
    /// <see cref="IWorkflowEngine.ExecuteAsync"/> 事务中按旧 Fence CAS → attempt → Pending outbox 顺序提交。
    /// 因为 instance/token/version/model 可能正是缺失原因，此处不读取它们、不跑 Agenda、不推进 Token。
    /// </para>
    /// </summary>
    protected virtual async Task<WfEngineResult> QuarantineNodeExecutionAsync(
        ISqlSugarClient db,
        NodeExecutionQuarantinedCmd cmd,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (cmd.Result.Type != WfNodeExecutionResultType.TerminalFailure)
        {
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.OperationFailed,
                new Dictionary<string, object?> { ["reason"] = "quarantineResultMustBeTerminal" });
        }

        var execution = await db.Queryable<WfNodeExecution>()
            .Where(e => e.Id == cmd.ExecutionId)
            .FirstAsync();
        if (execution is null)
        {
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.OperationFailed,
                new Dictionary<string, object?> { ["reason"] = "executionNotFound", ["executionId"] = cmd.ExecutionId });
        }

        var completedAtUtc = timeProvider.GetUtcNow().UtcDateTime;
        var errorCode = cmd.Result.ErrorCode;
        var summary = WfNodeExecutionAttemptStore.Truncate(cmd.Result.Summary);
        string? noOwner = null;
        DateTime? noLease = null;
        DateTime? noRetry = null;
        var handlerType = cmd.HandlerType is { Length: > 256 } h ? h[..256] : cmd.HandlerType;
        var affected = await db.Updateable<WfNodeExecution>()
            .SetColumns(e => new WfNodeExecution
            {
                Status = WfNodeExecutionStatus.Failed,
                NextRetryAtUtc = noRetry,
                LeaseOwner = noOwner,
                LeaseExpiresAtUtc = noLease,
                CompletedTimeUtc = completedAtUtc,
                ErrorCode = errorCode,
                Summary = summary,
                HandlerType = handlerType,
            })
            .Where(e => e.Id == cmd.ExecutionId
                        && e.Fence == cmd.Fence
                        && e.Status == WfNodeExecutionStatus.Running)
            .ExecuteCommandAsync();
        if (affected != 1)
        {
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.InstanceStatusConflict,
                new Dictionary<string, object?>
                {
                    ["reason"] = "executionFenceConflict",
                    ["executionId"] = cmd.ExecutionId,
                    ["fence"] = cmd.Fence,
                });
        }

        var attempt = await WfNodeExecutionAttemptStore.AppendAsync(
            db, execution, cmd.Result, cmd.StartedAtUtc, cmd.EndedAtUtc, cancellationToken);
        var payload = BuildExecutionOutboxPayload(
            execution,
            cmd.Fence,
            attempt,
            new WfExecutionOutcome(
                WfNodeExecutionStatus.Failed,
                null,
                completedAtUtc,
                errorCode,
                summary,
                true));
        await WfOutboxStore.EnqueueAsync(
            db,
            execution,
            WfOutboxStore.MessageTypeNodeExecutionCompleted,
            payload,
            completedAtUtc,
            cancellationToken);

        return new WfEngineResult
        {
            InstanceId = execution.InstanceId,
            // quarantine 的理由可能正是 instance 缺失；worker 不依赖这个返回值。这里不再做
            // 一次无关的回读，避免成功写入 Failed/attempt/outbox 后又因诊断查询瞬时失败而抛出。
            InstanceStatus = WfInstanceStatus.Running,
        };
    }

    /// <summary>
    /// 本 Task 全仓唯一一处 <c>Updateable&lt;WfNodeExecution&gt;</c>:双谓词 CAS
    /// (<c>Fence == fence &amp;&amp; Status == Running</c>)——<c>Fence</c> 挡老 owner 租约过期后醒来回写,
    /// <c>Status == Running</c> 挡同一 fence 的结果被回放两次。影响行数 ≠ 1 → 48004
    /// (<c>reason=executionFenceConflict</c>)→ 整事务回滚,attempt/outbox/token 一行都不落。
    /// <para><c>RetryScheduled</c> 是唯一一次"终态之外的回写":必须同时写非空 <c>NextRetryAtUtc</c> 并把
    /// <c>LeaseOwner</c>/<c>LeaseExpiresAtUtc</c> 置 null——<c>(RetryScheduled, NextRetryAtUtc = null)</c>
    /// 的行按领取谓词永远领不回来(台账 Task 3 review P1-1 已实测)。</para>
    /// <para><c>SetColumns</c> 里所有 <c>DateTime</c> 与要置空的 <c>null</c> 先落局部变量——zh-CN 下 SqlSugar
    /// 会把内联表达式按区域格式化成字面量拼进 SQL,炸出 <c>near "下午"</c>。</para>
    /// </summary>
    protected virtual async Task ClaimExecutionWritebackAsync(
        ISqlSugarClient db,
        WfNodeExecution execution,
        NodeExecutionCompletedCmd cmd,
        WfExecutionOutcome outcome,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var executionId = execution.Id;
        var fence = cmd.Fence;
        var status = outcome.Status;
        // 类型全名由消费者代码提供(泛型 handler 容易越过 256 列宽);SqlServer/PostgreSQL 超长直接抛、
        // MySQL 非严格模式静默截断、SQLite 照单全收——本机永远绿,四库不一致靠这里截断堵上(review P2-4)。
        var handlerType = cmd.HandlerType is { Length: > 256 } h ? h[..256] : cmd.HandlerType;

        int affected;
        if (status == WfNodeExecutionStatus.RetryScheduled)
        {
            var nextRetryAtUtc = outcome.NextRetryAtUtc;
            string? noOwner = null;
            DateTime? noLease = null;
            affected = await db.Updateable<WfNodeExecution>()
                .SetColumns(e => new WfNodeExecution
                {
                    Status = status,
                    NextRetryAtUtc = nextRetryAtUtc,
                    LeaseOwner = noOwner,
                    LeaseExpiresAtUtc = noLease,
                    HandlerType = handlerType,
                })
                .Where(e => e.Id == executionId && e.Fence == fence && e.Status == WfNodeExecutionStatus.Running)
                .ExecuteCommandAsync();
        }
        else
        {
            var completedTimeUtc = outcome.CompletedTimeUtc;
            var errorCode = outcome.ErrorCode;
            var summary = outcome.Summary;
            affected = await db.Updateable<WfNodeExecution>()
                .SetColumns(e => new WfNodeExecution
                {
                    Status = status,
                    CompletedTimeUtc = completedTimeUtc,
                    ErrorCode = errorCode,
                    Summary = summary,
                    HandlerType = handlerType,
                })
                .Where(e => e.Id == executionId && e.Fence == fence && e.Status == WfNodeExecutionStatus.Running)
                .ExecuteCommandAsync();
        }

        if (affected != 1)
        {
            throw WorkflowErrorCode.Exception(WorkflowErrorCode.InstanceStatusConflict,
                new Dictionary<string, object?>
                {
                    ["reason"] = "executionFenceConflict",
                    ["executionId"] = executionId,
                    ["fence"] = fence,
                });
        }
    }

    /// <summary>
    /// 纯函数,按 handler 结果算出落库判定。<b>前置判定优先</b>:实例已非 <see cref="WfInstanceStatus.Running"/>
    /// 或 token 已非 <see cref="WfTokenStatus.Active"/>(外部撤销/终止)→ 无论 handler 说了什么,一律
    /// <see cref="WfNodeExecutionStatus.Cancelled"/>——handler 压根不知道实例已被撤销,这条判定就是 fence/CAS
    /// 之外的第二道"丢弃迟到结果"防线。
    /// <para>重试预算判定:<c>execution.AttemptCount &gt;= Math.Max(execution.MaxAttempts, 1)</c>——
    /// <c>AttemptCount</c> 是领取后读回的值(1 基),<c>MaxAttempts &lt;= 0</c> 按 1 处理(=不重试,按字面
    /// 当"无限"是跑飞的配方)。</para>
    /// </summary>
    protected virtual WfExecutionOutcome ResolveExecutionOutcome(
        WfNodeExecution execution,
        WfInstance instance,
        WfToken token,
        WfNodeExecutionResult result,
        DateTime nowUtc)
    {
        if (instance.Status != WfInstanceStatus.Running
            || token.Status != WfTokenStatus.Active
            || !IsExecutionTokenVisitCurrent(execution, token))
            return new WfExecutionOutcome(WfNodeExecutionStatus.Cancelled, null, nowUtc, null, null, true);

        switch (result.Type)
        {
            case WfNodeExecutionResultType.Succeeded:
                return new WfExecutionOutcome(WfNodeExecutionStatus.Succeeded, null, nowUtc, null, null, true);

            case WfNodeExecutionResultType.RetryableFailure:
                var budgetExhausted = execution.AttemptCount >= Math.Max(execution.MaxAttempts, 1);
                if (budgetExhausted)
                {
                    return new WfExecutionOutcome(
                        WfNodeExecutionStatus.Failed, null, nowUtc,
                        result.ErrorCode, WfNodeExecutionAttemptStore.Truncate(result.Summary), true);
                }

                var delay = ResolveRetryDelay(execution, result);
                return new WfExecutionOutcome(
                    WfNodeExecutionStatus.RetryScheduled, nowUtc + delay, null, null, null, false);

            case WfNodeExecutionResultType.ManualFallback:
                return new WfExecutionOutcome(
                    WfNodeExecutionStatus.ManualFallback, null, nowUtc,
                    result.ErrorCode, WfNodeExecutionAttemptStore.Truncate(result.Summary), true);

            case WfNodeExecutionResultType.TerminalFailure:
                return new WfExecutionOutcome(
                    WfNodeExecutionStatus.Failed, null, nowUtc,
                    result.ErrorCode, WfNodeExecutionAttemptStore.Truncate(result.Summary), true);

            default:
                throw WorkflowErrorCode.Exception(WorkflowErrorCode.OperationFailed,
                    new Dictionary<string, object?> { ["resultType"] = result.Type.ToString() });
        }
    }

    /// <summary>
    /// execution 的结果只属于创建它的 token visit。execution fence 证明的是「当前 owner 仍拥有该
    /// execution 行」；本谓词补上「这个 token 仍在相同节点访问」的业务边界，防止重提或未来的 token
    /// 重定位动作让旧结果推进新 traversal。
    /// </summary>
    protected virtual bool IsExecutionTokenVisitCurrent(WfNodeExecution execution, WfToken token) =>
        token.Id == execution.TokenId
        && token.InstanceId == execution.InstanceId
        && token.NodeId == execution.NodeId
        && token.NodeVisitId == execution.NodeVisitId;

    /// <summary>
    /// 重试退避:<see cref="WfNodeExecutionResult.RetryAfter"/> 在 <c>(0, 24h]</c> 内则用它;否则(含 <c>null</c>、
    /// <c>&lt;= 0</c>、<c>&gt; 24h</c>)按 <c>30s &lt;&lt; min(AttemptCount - 1, 5)</c> 指数退避,封顶约 16 分钟。
    /// <para>上下界钳制是必须实现的、不是优化:<see cref="WfNodeExecutionResult.RetryAfter"/> 由 handler(消费者
    /// 代码)提供,是 trust boundary。<see cref="TimeSpan.Zero"/> → <c>NextRetryAtUtc &lt;= now</c> → 热循环;
    /// 过大的值 → <c>nowUtc + delay</c> 逼近 <see cref="DateTime.MaxValue"/>,四库列写入行为各不相同。</para>
    /// </summary>
    protected virtual TimeSpan ResolveRetryDelay(WfNodeExecution execution, WfNodeExecutionResult result)
    {
        if (result.RetryAfter is { } retryAfter && retryAfter > TimeSpan.Zero && retryAfter <= MaxRetryAfter)
            return retryAfter;

        var shift = Math.Min(execution.AttemptCount - 1, 5);
        return TimeSpan.FromSeconds(RetryBaseSeconds << shift);
    }

    /// <summary>
    /// outbox payload(§4.6 D6):不含 <see cref="WfNodeExecutionResult.OutputJson"/> 正文——handler 输出是
    /// PII/密钥泄漏面最大的一处,outbox 又是要投给进程外消费方的,正文进去等于把脱敏责任推给每个消费者;
    /// 消费方要正文,用 <c>executionKey</c> 回查。走 <see cref="WfModelJson.Options"/>,不另起一份配置——该
    /// 配置带 <c>DefaultIgnoreCondition = WhenWritingNull</c>,故 <c>errorCode</c>/<c>summary</c>/
    /// <c>outputHash</c> 为空时对应键<b>整个不存在</b>而非 <c>null</c>,消费方须按「键缺失 = 无值」解析。
    /// </summary>
    protected virtual string BuildExecutionOutboxPayload(
        WfNodeExecution execution,
        NodeExecutionCompletedCmd cmd,
        WfNodeExecutionAttempt attempt,
        WfExecutionOutcome outcome)
        => BuildExecutionOutboxPayload(execution, cmd.Fence, attempt, outcome);

    protected virtual string BuildExecutionOutboxPayload(
        WfNodeExecution execution,
        long fence,
        WfNodeExecutionAttempt attempt,
        WfExecutionOutcome outcome)
    {
        return System.Text.Json.JsonSerializer.Serialize(
            new
            {
                executionKey = execution.ExecutionKey,
                executionId = execution.Id,
                instanceId = execution.InstanceId,
                tokenId = execution.TokenId,
                nodeVisitId = execution.NodeVisitId,
                nodeId = execution.NodeId,
                nodeType = execution.NodeType,
                definitionVersionId = execution.DefinitionVersionId,
                status = outcome.Status,
                attemptNo = attempt.AttemptNo,
                fence,
                errorCode = outcome.ErrorCode,
                summary = outcome.Summary,
                outputHash = attempt.OutputHash,
                completedAtUtc = outcome.CompletedTimeUtc,
            },
            WfModelJson.Options);
    }
}
