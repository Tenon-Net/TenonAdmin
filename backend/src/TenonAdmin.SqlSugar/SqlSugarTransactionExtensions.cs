using System.Data;
using System.Runtime.ExceptionServices;
using SqlSugar;

namespace TenonAdmin.SqlSugar;

/// <summary>
/// <see cref="SqlSugarTransactionExtensions.TryExecuteInTransactionAsync"/> 的事务执行结果。
/// </summary>
/// <param name="IsSuccess">数据库操作（及提交后回调，如有）是否整体成功。</param>
/// <param name="Committed">本层是否成功执行并物理提交了事务（参与外层既有事务或开启/提交前失败时为 <c>false</c>）。</param>
/// <param name="RolledBack">是否由当前层显式触发且成功完成了事务回滚（参与外层既有事务时恒为 <c>false</c>）。</param>
/// <param name="Exception">失败时捕获到的异常（提交后回调失败时与 <paramref name="AfterCommitException"/> 相同）。</param>
/// <param name="AfterCommitException">数据库事务物理提交成功后、执行提交后回调期间发生的异常；未到提交阶段或回调全成功时为 <c>null</c>。</param>
public readonly record struct TransactionAttemptResult(
    bool IsSuccess,
    bool Committed,
    bool RolledBack,
    Exception? Exception,
    Exception? AfterCommitException = null);

/// <summary>
/// SqlSugar 嵌套安全事务扩展方法。
/// <para>
/// SqlSugar 原生 <c>Ado.UseTranAsync</c> 在外层已开启事务时仍会在内层成功时无条件调用
/// <c>CommitTranAsync()</c>（失败时调用 <c>RollbackTranAsync()</c>），导致外层事务被提前提交或破坏。
/// 本扩展按 <c>db.Ado.Transaction is null</c> 判定事务所有权：
/// 若当前不存在活动事务，则由本层开启并负责提交/回滚；
/// 若外层已存在活动事务，则直接参与既有事务并原样传播异常，由最外层统一提交或回滚。
/// </para>
/// </summary>
public static class SqlSugarTransactionExtensions
{
    private static readonly AsyncLocal<TransactionScopeState?> CurrentScope = new();
    private static readonly AsyncLocal<bool> BestEffortAfterCommit = new();

    private readonly record struct AfterCommitEntry(Func<Task> Action, bool BestEffort);

    private sealed class TransactionScopeState(IDbTransaction transaction, TransactionScopeState? parent)
    {
        public IDbTransaction Transaction { get; } = transaction;
        public TransactionScopeState? Parent { get; } = parent;
        public List<AfterCommitEntry>? AfterCommitActions { get; set; }
        public bool RollbackOnly { get; set; }
        public Exception? RollbackReason { get; set; }
    }

    /// <summary>
    /// 在数据库事务中执行无返回值委托；若当前已存在活动事务则直接加入外层事务。
    /// </summary>
    /// <param name="db">SqlSugar 客户端</param>
    /// <param name="action">事务内执行的操作</param>
    /// <param name="isolationLevel">可选隔离级别（仅当由本层开启新事务时生效；若外层已有事务且调用方对隔离级别有硬约束，须在入口自行校验外层事务隔离级别）</param>
    public static Task ExecuteInTransactionAsync(
        this ISqlSugarClient db,
        Func<Task> action,
        IsolationLevel? isolationLevel = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(action);

        return ExecuteInTransactionAsync(
            db,
            async () =>
            {
                await action();
                return true;
            },
            isolationLevel);
    }

    /// <summary>
    /// 在数据库事务中执行有返回值委托；若当前已存在活动事务则直接加入外层事务。
    /// </summary>
    /// <typeparam name="T">返回值类型</typeparam>
    /// <param name="db">SqlSugar 客户端</param>
    /// <param name="action">事务内执行的操作</param>
    /// <param name="isolationLevel">可选隔离级别（仅当由本层开启新事务时生效；若外层已有事务且调用方对隔离级别有硬约束，须在入口自行校验外层事务隔离级别）</param>
    public static async Task<T> ExecuteInTransactionAsync<T>(
        this ISqlSugarClient db,
        Func<Task<T>> action,
        IsolationLevel? isolationLevel = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(action);

        var (_, result) = await ExecuteCoreAsync(db, action, isolationLevel, rethrowOnError: true);
        return result;
    }

    /// <summary>
    /// 尝试在数据库事务中执行委托并返回执行与回滚状态；
    /// 仅当本层开启并成功回滚物理事务时 <see cref="TransactionAttemptResult.RolledBack"/> 才为 <c>true</c>。
    /// </summary>
    /// <param name="db">SqlSugar 客户端</param>
    /// <param name="action">事务内执行的操作</param>
    /// <param name="isolationLevel">可选隔离级别（仅当由本层开启新事务时生效）</param>
    public static async Task<TransactionAttemptResult> TryExecuteInTransactionAsync(
        this ISqlSugarClient db,
        Func<Task> action,
        IsolationLevel? isolationLevel = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(action);

        var (outcome, _) = await ExecuteCoreAsync(
            db,
            async () =>
            {
                await action();
                return true;
            },
            isolationLevel,
            rethrowOnError: false);
        return outcome;
    }

    /// <summary>
    /// 在当前调用作用域内将通过 <see cref="RunAfterCommitAsync"/> 注册的提交后回调标记为“尽力执行（不阻断返回已提交结果）”。
    /// 适用于数据库事务物理提交后必须向调用方交付返回值（如管理员重置生成的随机明文口令）或单端并发收敛旧会话缓存清理的场景，
    /// 无论独立事务还是嵌套在外层 <see cref="ExecuteInTransactionAsync"/> 中均保持一致语义。
    /// </summary>
    public static async Task RunWithBestEffortAfterCommitAsync(this ISqlSugarClient db, Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(action);

        var previous = BestEffortAfterCommit.Value;
        BestEffortAfterCommit.Value = true;
        try
        {
            await action();
        }
        finally
        {
            BestEffortAfterCommit.Value = previous;
        }
    }

    /// <summary>
    /// 注册事务提交后副作用回调（如缓存失效/清理、实时通知、告警发布）；
    /// 若当前处于 <see cref="ExecuteInTransactionAsync"/> 事务作用域内，则延后至最外层物理事务成功提交后按序独立执行
    /// （单项异常不会阻断后续回调，回滚时不执行）；若当前无活跃作用域事务则立即逐项独立执行。
    /// </summary>
    /// <param name="db">SqlSugar 客户端</param>
    /// <param name="actions">提交后依次独立执行的回调集合</param>
    public static Task RunAfterCommitAsync(this ISqlSugarClient db, params Func<Task>[] actions)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(actions);
        if (actions.Length == 0)
            return Task.CompletedTask;

        for (var i = 0; i < actions.Length; i++)
            ArgumentNullException.ThrowIfNull(actions[i], nameof(actions));

        var bestEffort = BestEffortAfterCommit.Value;
        var entries = new AfterCommitEntry[actions.Length];
        for (var i = 0; i < actions.Length; i++)
            entries[i] = new AfterCommitEntry(actions[i], bestEffort);

        if (db.Ado.Transaction is { } tx)
        {
            for (var node = CurrentScope.Value; node is not null; node = node.Parent)
            {
                if (ReferenceEquals(node.Transaction, tx))
                {
                    node.AfterCommitActions ??= [];
                    node.AfterCommitActions.AddRange(entries);
                    return Task.CompletedTask;
                }
            }

            db.EnsureAfterCommitSupported();
        }

        return RunActionsIndependentlyAsync(entries);
    }

    /// <summary>判定当前数据库连接是否处于由 <see cref="ExecuteInTransactionAsync"/> 或 <see cref="TryExecuteInTransactionAsync"/> 托管的活动事务作用域内。</summary>
    public static bool HasTrackedTransaction(this ISqlSugarClient db)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (db.Ado.Transaction is not { } tx)
            return false;

        for (var node = CurrentScope.Value; node is not null; node = node.Parent)
        {
            if (ReferenceEquals(node.Transaction, tx))
                return true;
        }
        return false;
    }

    /// <summary>
    /// 在执行会注册提交后副作用的写操作前校验：若存在未受 <see cref="ExecuteInTransactionAsync"/> 托管的原生外层事务，
    /// 立即 fail-closed 抛 <see cref="InvalidOperationException"/>，防止写入落库后注册阶段才失败并被调用方误提交导致缓存/通知丢失。
    /// </summary>
    public static void EnsureAfterCommitSupported(this ISqlSugarClient db)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (db.Ado.Transaction is not null && !db.HasTrackedTransaction())
        {
            throw new InvalidOperationException(
                "当前存在未由 ExecuteInTransactionAsync 托管的活动数据库事务，无法安全延迟提交后回调；" +
                "请改用 db.ExecuteInTransactionAsync(...) 开启外层事务，以避免回滚前误触发或提交时遗漏缓存失效、会话下线或外部告警。");
        }
    }

    private static void MarkRollbackOnly(IDbTransaction tx, Exception reason)
    {
        for (var node = CurrentScope.Value; node is not null; node = node.Parent)
        {
            if (ReferenceEquals(node.Transaction, tx))
            {
                node.RollbackOnly = true;
                node.RollbackReason ??= reason;
                break;
            }
        }
    }

    private static async Task<(TransactionAttemptResult Outcome, T Result)> ExecuteCoreAsync<T>(
        ISqlSugarClient db,
        Func<Task<T>> action,
        IsolationLevel? isolationLevel,
        bool rethrowOnError)
    {
        // 外层已开启物理事务：直接参与既有事务，禁止内层提前提交或回滚；一旦内层失败，将受托管的外层事务标记为必须回滚。
        if (db.Ado.Transaction is not null)
        {
            try
            {
                var nestedResult = await action();
                return (new TransactionAttemptResult(true, Committed: false, RolledBack: false, Exception: null), nestedResult);
            }
            catch (Exception ex)
            {
                MarkRollbackOnly(db.Ado.Transaction, ex);
                if (rethrowOnError)
                    throw;
                return (new TransactionAttemptResult(false, Committed: false, RolledBack: false, Exception: ex), default!);
            }
        }

        try
        {
            if (isolationLevel is { } level)
                await db.Ado.BeginTranAsync(level);
            else
                await db.Ado.BeginTranAsync();
        }
        catch (Exception ex) when (!rethrowOnError)
        {
            return (new TransactionAttemptResult(false, Committed: false, RolledBack: false, Exception: ex), default!);
        }

        var tx = db.Ado.Transaction;
        var previous = CurrentScope.Value;
        var state = tx is not null ? new TransactionScopeState(tx, previous) : null;
        CurrentScope.Value = state;

        T result;
        var committed = false;
        try
        {
            result = await action();
            if (state is { RollbackOnly: true })
            {
                throw new InvalidOperationException(
                    "内层嵌套事务已失败，外层事务已标记为必须回滚，禁止继续提交部分写入结果。",
                    state.RollbackReason);
            }

            await db.Ado.CommitTranAsync();
            committed = true;
        }
        catch (Exception ex)
        {
            var rolledBack = false;
            try
            {
                if (db.Ado.Transaction is not null)
                {
                    await db.Ado.RollbackTranAsync();
                    rolledBack = true;
                }
            }
            catch
            {
                // 避免回滚异常掩盖原始业务/驱动异常
            }

            if (rethrowOnError)
                throw;

            return (new TransactionAttemptResult(false, Committed: false, RolledBack: rolledBack, Exception: ex), default!);
        }
        finally
        {
            CurrentScope.Value = previous;
        }

        if (committed && state?.AfterCommitActions is { Count: > 0 } actions)
        {
            if (rethrowOnError)
            {
                await RunActionsIndependentlyAsync(actions);
            }
            else
            {
                try
                {
                    await RunActionsIndependentlyAsync(actions);
                }
                catch (Exception afterEx)
                {
                    return (
                        new TransactionAttemptResult(
                            IsSuccess: false,
                            Committed: true,
                            RolledBack: false,
                            Exception: afterEx,
                            AfterCommitException: afterEx),
                        result);
                }
            }
        }

        return (new TransactionAttemptResult(true, Committed: true, RolledBack: false, Exception: null), result);
    }

    private static async Task RunActionsIndependentlyAsync(IReadOnlyList<AfterCommitEntry> actions)
    {
        List<Exception>? failures = null;
        foreach (var entry in actions)
        {
            try
            {
                await entry.Action();
            }
            catch when (entry.BestEffort)
            {
                // 尽力回调：数据库事务已提交，单项非关键清理失败不得掩盖或阻断主流程结果
            }
            catch (Exception ex)
            {
                failures ??= [];
                failures.Add(ex);
            }
        }

        if (failures is { Count: 1 })
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures is { Count: > 1 })
            throw new AggregateException("事务提交后有多个回调执行失败。", failures);
    }
}
