using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Services;

/// <summary>
/// <see cref="IJobService"/> 默认实现(scheduling-ledger §8)。每步 <c>virtual</c>,消费者可单步覆写。
/// </summary>
public class JobService(
    IRepository<SysJob> jobs,
    ISqlSugarClient db,
    JobExecutor executor,
    IEnumerable<IAdminJob> handlers,
    AdminJobsOptions options,
    IEventBus events,
    TimeProvider time,
    ICurrentUser? currentUser = null) : IJobService
{
    /// <summary>
    /// 属性包里的密钥占位符。HTTP 任务的 headers 常含 <c>Authorization</c>,而任务<b>读</b>权限严格弱于任务编辑权——
    /// 列表接口整行下发就等于把凭据发给所有能看任务的人。故读出时把 headers 的值换成本占位符;
    /// 保存时值仍是占位符即视为"不改",从库里取回原值(前端因此无需特殊处理)。
    /// </summary>
    public const string SecretMask = "********";

    /// <inheritdoc />
    public virtual async Task<PagedList<SysJob>> PageAsync(JobPageInput input)
    {
        var page = await jobs.AsQueryable()
            .WhereIF(!string.IsNullOrEmpty(input.Name), j => j.Name.Contains(input.Name!))
            .WhereIF(input.Status is not null, j => j.Status == input.Status!.Value)
            .WhereIF(input.HandlerKind is not null, j => j.HandlerKind == input.HandlerKind!.Value)
            .OrderBy(j => j.Id, OrderByType.Desc)
            .ToPagedListAsync(input.Current, input.Size);
        foreach (var row in page.Items) row.PropsJson = MaskSecrets(row.PropsJson);
        return page;
    }

    /// <summary>把属性包里 headers 的各值换成占位符(其余键原样;非法 JSON 原样返回)。</summary>
    protected virtual string? MaskSecrets(string? propsJson)
    {
        if (string.IsNullOrWhiteSpace(propsJson)) return propsJson;
        Dictionary<string, string?>? props;
        try { props = JsonSerializer.Deserialize<Dictionary<string, string?>>(propsJson!); }
        catch (JsonException) { return propsJson; }
        if (props is null || !props.TryGetValue("headers", out var headers) || string.IsNullOrWhiteSpace(headers)) return propsJson;
        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string?>>(headers!);
            if (parsed is null) return propsJson;
            props["headers"] = JsonSerializer.Serialize(parsed.ToDictionary(kv => kv.Key, _ => SecretMask));
        }
        catch (JsonException) { props["headers"] = SecretMask; }
        return JsonSerializer.Serialize(props);
    }

    /// <inheritdoc />
    public virtual async Task<long> AddAsync(JobInput input)
    {
        // 查重纳入软删行:唯一索引覆盖已软删行,漏检会撞库唯一约束抛原生 500(Dict 同款教训)
        AdminException.ThrowIf(
            await jobs.AsQueryable().ClearFilter<ISoftDelete>().AnyAsync(j => j.Code == input.Code),
            ErrorCode.JobCodeExists);

        var entity = new SysJob { Code = input.Code };
        ApplyInput(entity, input, null);
        entity.Status = JobStatus.Ready;
        entity.NextRunTime = JobTrigger.ComputeNext(entity, Now);
        if (entity.NextRunTime is null) entity.Status = JobStatus.Completed;
        await jobs.InsertAsync(entity);
        await events.PublishAsync(new JobChangedEvent(entity.Id));
        return entity.Id;
    }

    /// <inheritdoc />
    public virtual async Task UpdateAsync(long id, JobInput input)
    {
        var entity = await GetAsync(id);
        if (entity.IsSystem)
            RejectSystemPayloadChange(entity, input);
        var originalNext = entity.NextRunTime;
        ApplyInput(entity, input, entity.PropsJson);   // Code 不动:创建后不可变
        entity.UpdateTime = Now;

        // 用整实体 Update + IgnoreColumns 写配置列,不碰运行态(NextRunTime/LastRunTime/计数器/Status/Code/IsSystem)。
        // 不能整行盲写:会把读取瞬间之后由领取 CAS 推进的 NextRunTime 写回旧值——同一 occurrence 会被领第二次(双发),
        // 顺带覆盖计数器与连败数、搅乱 Panic 判阈。
        // 也不用 SetColumns(j => new SysJob { ... }):表达式树在 PostgreSQL 上对可空 DateTime/枚举的参数化
        // 偶发生成非法 SQL 或运行时炸(CI postgres 腿 Job 更新返回非 JSON),IgnoreColumns 与 Dict/User 等同款成法。
        await db.Updateable(entity)
            .IgnoreColumns(j => new
            {
                j.Code,
                j.IsSystem,
                j.Status,
                j.NextRunTime,
                j.LastRunTime,
                j.NumberOfRuns,
                j.NumberOfErrors,
                j.ConsecutiveErrors,
                j.CreateTime,
                j.CreateUserId,
                j.IsDelete,
            })
            .ExecuteCommandAsync();

        // 触发配置变了才重算下次时刻,且带 CAS:若这期间调度器已经领取推进过,让它的值胜出
        // (新配置在下一次推进时自然生效,不必回头改这一格)。
        if (entity.Status == JobStatus.Ready)
        {
            var next = JobTrigger.ComputeNext(entity, Now);
            // 可空比较拆成两条,避免三元写进表达式树后在 PG 上渲染异常
            if (originalNext is null)
            {
                await db.Updateable<SysJob>()
                    .SetColumns(j => j.NextRunTime == next)
                    .Where(j => j.Id == id && j.Status == JobStatus.Ready && j.NextRunTime == null)
                    .ExecuteCommandAsync();
            }
            else
            {
                var expected = originalNext.Value;
                await db.Updateable<SysJob>()
                    .SetColumns(j => j.NextRunTime == next)
                    .Where(j => j.Id == id && j.Status == JobStatus.Ready && j.NextRunTime == expected)
                    .ExecuteCommandAsync();
            }
            if (next is null)
                await db.Updateable<SysJob>()
                    .SetColumns(j => j.Status == JobStatus.Completed)
                    .Where(j => j.Id == id && j.Status == JobStatus.Ready && j.NextRunTime == null)
                    .ExecuteCommandAsync();
        }
        await events.PublishAsync(new JobChangedEvent(id));
    }

    /// <inheritdoc />
    public virtual async Task DeleteAsync(long id)
    {
        var entity = await GetAsync(id);
        AdminException.ThrowIf(entity.IsSystem, ErrorCode.JobProtected);
        await jobs.DeleteAsync(id);
        await events.PublishAsync(new JobChangedEvent(id));
    }

    /// <inheritdoc />
    public virtual async Task DeleteBatchAsync(IReadOnlyCollection<long> ids)
    {
        if (ids.Count == 0) return;
        AdminException.ThrowIf(
            await jobs.AsQueryable().AnyAsync(j => ids.Contains(j.Id) && j.IsSystem),
            ErrorCode.JobProtected);
        foreach (var id in ids) await jobs.DeleteAsync(id);
        await events.PublishAsync(new JobChangedEvent(0));   // 0 = 批量变更,订阅侧只用它当"脏"信号
    }

    /// <inheritdoc />
    public virtual async Task SetEnabledAsync(long id, bool enabled)
    {
        var entity = await GetAsync(id);
        var now = Now;
        var uid = currentUser?.UserId;
        // 定向按列更新:不走 jobs.UpdateAsync(entity) 整行盲写,避免覆盖读取瞬间之后由调度器推进的
        // NumberOfRuns / NumberOfErrors / LastRunTime 或并发修改的载荷配置。
        if (enabled)
        {
            var next = JobTrigger.ComputeNext(entity, now);
            // 一次性任务跑完/过了生效窗口 → 没有未来时刻可恢复,响亮拒绝而不是留个假 Ready
            AdminException.ThrowIf(next is null, ErrorCode.JobStatusConflict);
            var ready = JobStatus.Ready;
            var update = db.Updateable<SysJob>()
                .SetColumns(j => j.Status == ready)
                .SetColumns(j => j.NextRunTime == next)
                .SetColumns(j => j.ConsecutiveErrors == 0)
                .SetColumns(j => j.UpdateTime == now);
            if (uid is { } userId) update = update.SetColumns(j => j.UpdateUserId == userId);
            await update.Where(j => j.Id == id).ExecuteCommandAsync();
        }
        else
        {
            var paused = JobStatus.Paused;
            DateTime? clearNext = null;   // 异常态不留下次时刻(§2.2)
            var update = db.Updateable<SysJob>()
                .SetColumns(j => j.Status == paused)
                .SetColumns(j => j.NextRunTime == clearNext)
                .SetColumns(j => j.UpdateTime == now);
            if (uid is { } userId) update = update.SetColumns(j => j.UpdateUserId == userId);
            await update.Where(j => j.Id == id).ExecuteCommandAsync();
        }
        await events.PublishAsync(new JobChangedEvent(id));
    }

    /// <inheritdoc />
    public virtual async Task RunOnceAsync(long id)
    {
        var entity = await GetAsync(id);
        // 跨节点:库里未闭合行仍须查(别的副本在跑);本机 SerialSkip/容量由 TryFire 原子完成,避免并发 /run 竞态
        if (entity.ConcurrencyMode == JobConcurrencyMode.SerialSkip)
            AdminException.ThrowIf(
                await db.Queryable<SysJobLog>().AnyAsync(l => l.JobId == id && l.EndTime == null),
                ErrorCode.JobAlreadyRunning);
        // 本机执行、不动 NextRunTime:调度节奏不受手动触发干扰(§8 端点 7)
        var result = executor.TryFireAndTrack(entity, Now, JobFireMode.Manual, out _);
        AdminException.ThrowIf(result == JobFireResult.AlreadyRunning, ErrorCode.JobAlreadyRunning);
        AdminException.ThrowIf(result is JobFireResult.LimitReached or JobFireResult.Draining, ErrorCode.JobRunLimitReached);
    }

    /// <inheritdoc />
    public virtual CronPreviewOutput PreviewCron(CronPreviewInput input)
    {
        CronExpression cron;
        try
        {
            cron = CronExpression.Parse(input.Cron);
        }
        catch (FormatException ex)
        {
            throw new AdminException(ErrorCode.JobCronInvalid, new Dictionary<string, object?> { ["reason"] = ex.Message }, ex.Message);
        }
        var count = Math.Clamp(input.Count, 1, 20);
        var from = input.From ?? Now;
        return new CronPreviewOutput
        {
            Normalized = cron.Expression,
            Occurrences = cron.GetNextOccurrences(from, count),
            // 秒段为 * = 每秒一发:不硬拦(故意写的算深思熟虑),但前端要给告警(§13-7)
            EverySecondWarning = cron.Expression.Split(' ')[0] == "*",
        };
    }

    /// <inheritdoc />
    public virtual IReadOnlyList<string> ListHandlers() =>
        handlers.Select(h => h.Name)
            .Where(name => name != typeof(HttpAdminJob).FullName && name != typeof(SqlAdminJob).FullName)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <inheritdoc />
    public virtual async Task<JobDashboardOutput> GetDashboardAsync()
    {
        var now = Now;
        var today = now.Date;
        var since = today.AddDays(-13);
        var aliveSince = now.AddSeconds(-options.LeaseSeconds * 2);

        var trend = await QueryTrendAsync(since, today);
        var allJobs = await jobs.AsQueryable().Select(j => new { j.Id, j.Name, j.Status, j.NextRunTime }).ToListAsync();
        var nodes = await db.Queryable<SysJobNode>().OrderBy(n => n.NodeName).ToListAsync();
        var leader = await db.Queryable<SysJobLock>().Where(l => l.Id == SysJobLock.SingletonId).FirstAsync();
        var todayPoint = trend.Count > 0 ? trend[^1] : new JobTrendPoint(today.ToString("yyyy-MM-dd"), 0, 0);

        return new JobDashboardOutput
        {
            TodaySuccess = todayPoint.Success,
            TodayFailed = todayPoint.Failed,
            Running = await db.Queryable<SysJobLog>().Where(l => l.EndTime == null).CountAsync(),
            TotalJobs = allJobs.Count,
            StatusCounts = Enum.GetValues<JobStatus>().ToDictionary(s => s.ToString(), s => allJobs.Count(j => j.Status == s)),
            Trend = trend,
            Upcoming = allJobs.Where(j => j.NextRunTime is not null && j.Status == JobStatus.Ready)
                .OrderBy(j => j.NextRunTime)
                .Take(10)
                .Select(j => new JobUpcomingItem(j.Id, j.Name, j.NextRunTime!.Value))
                .ToList(),
            Nodes = nodes.Select(n =>
                {
                    var isOnline = n.LastHeartbeat > aliveSince;
                    var isLeader = isOnline && leader is not null && leader.OwnerNodeName == n.NodeName && leader.LeaseUntil >= now;
                    return new JobNodeItem(n.NodeName, n.HostName, isLeader, n.LastHeartbeat, n.WorkerId, n.Pid, isOnline);
                })
                .ToList(),
        };
    }

    /// <summary>
    /// 近 14 日成败趋势聚合:走标准 ANSI SQL <c>SUM(CASE WHEN ...)</c> 单行条件计数,
    /// 四库(SQLite/MySQL/SqlServer/PostgreSQL)零日期函数方言差,且全程命中覆盖索引 <c>idx_sys_job_log_start_status</c>,
    /// 避免在高频任务场景下把数十万行日志拉回进程内存做多遍枚举。
    /// </summary>
    protected virtual async Task<IReadOnlyList<JobTrendPoint>> QueryTrendAsync(DateTime since, DateTime today)
    {
        var sqlBuilder = db.Queryable<SysJobLog>().SqlBuilder;
        var table = sqlBuilder.GetTranslationTableName(db.EntityMaintenance.GetEntityInfo<SysJobLog>().DbTableName);
        var startCol = sqlBuilder.GetTranslationColumnName(nameof(SysJobLog.StartTime));
        var statusCol = sqlBuilder.GetTranslationColumnName(nameof(SysJobLog.RunStatus));

        var parameters = new List<SugarParameter>(30)
        {
            new("@since", since),
            new("@until", today.AddDays(1)),
        };
        var projections = new List<string>(28);
        for (var i = 0; i < 14; i++)
        {
            var startParam = $"@s{i:D2}";
            var endParam = $"@e{i:D2}";
            var dayStart = since.AddDays(i);
            parameters.Add(new SugarParameter(startParam, dayStart));
            parameters.Add(new SugarParameter(endParam, dayStart.AddDays(1)));
            projections.Add($"SUM(CASE WHEN {startCol} >= {startParam} AND {startCol} < {endParam} AND {statusCol} = {(int)JobRunStatus.Success} THEN 1 ELSE 0 END) AS S{i:D2}");
            projections.Add($"SUM(CASE WHEN {startCol} >= {startParam} AND {startCol} < {endParam} AND {statusCol} IN ({(int)JobRunStatus.Failed}, {(int)JobRunStatus.Timeout}) THEN 1 ELSE 0 END) AS F{i:D2}");
        }

        var sql = $"SELECT {string.Join(", ", projections)} FROM {table} WHERE {startCol} >= @since AND {startCol} < @until AND {statusCol} IN ({(int)JobRunStatus.Success}, {(int)JobRunStatus.Failed}, {(int)JobRunStatus.Timeout})";
        var dt = await db.Ado.GetDataTableAsync(sql, parameters);
        var row = dt.Rows.Count > 0 ? dt.Rows[0] : null;
        static int ReadInt(System.Data.DataRow? r, int col) => r is null || r[col] is DBNull or null ? 0 : Convert.ToInt32(r[col]);

        var trend = new List<JobTrendPoint>(14);
        for (var i = 0; i < 14; i++)
        {
            trend.Add(new JobTrendPoint(
                since.AddDays(i).ToString("yyyy-MM-dd"),
                ReadInt(row, i * 2),
                ReadInt(row, i * 2 + 1)));
        }
        return trend;
    }

    /// <summary>取任务,不存在抛 <see cref="ErrorCode.JobNotFound"/>。</summary>
    protected virtual async Task<SysJob> GetAsync(long id)
    {
        var entity = await jobs.GetByIdAsync(id);
        AdminException.ThrowIf(entity is null, ErrorCode.JobNotFound);
        return entity!;
    }

    /// <summary>
    /// 系统任务载荷锁:HandlerKind / HandlerName / Properties 三字段与库中值不一致时拒绝(47014)。
    /// 允许改触发配置(cron / 间隔 / 窗口)和运维参数(名称 / 备注 / 告警 / 超时 / 重试)。
    /// </summary>
    protected virtual void RejectSystemPayloadChange(SysJob entity, JobInput input)
    {
        if (input.HandlerKind != entity.HandlerKind)
            throw new AdminException(ErrorCode.JobProtected);

        var resolvedName = ResolveHandlerName(input);
        if (!string.Equals(resolvedName, entity.HandlerName, StringComparison.Ordinal))
            throw new AdminException(ErrorCode.JobProtected);

        var serializedProps = ValidateAndSerializeProps(input, entity.PropsJson);
        if (!string.Equals(serializedProps, entity.PropsJson, StringComparison.Ordinal))
            throw new AdminException(ErrorCode.JobProtected);
    }

    /// <summary>入参落到实体:载荷归一 + 触发配置校验 + 属性包序列化(<paramref name="storedProps"/> 供占位符回填)。</summary>
    protected virtual void ApplyInput(SysJob entity, JobInput input, string? storedProps)
    {
        entity.Name = input.Name;
        entity.HandlerKind = input.HandlerKind;
        entity.HandlerName = ResolveHandlerName(input);
        entity.PropsJson = ValidateAndSerializeProps(input, storedProps);
        entity.TriggerKind = input.TriggerKind;
        entity.MisfireStrategy = input.MisfireStrategy;
        entity.ConcurrencyMode = input.ConcurrencyMode;
        entity.LogMode = Enum.IsDefined(input.LogMode) ? input.LogMode : JobLogMode.Always;
        entity.TimeoutSeconds = Math.Max(0, input.TimeoutSeconds);
        entity.RetryCount = Math.Max(0, input.RetryCount);
        entity.RetryIntervalSeconds = Math.Max(0, input.RetryIntervalSeconds);
        entity.FailAlertThreshold = Math.Max(0, input.FailAlertThreshold);
        entity.AlertByNotice = input.AlertByNotice;
        entity.AlertEmails = input.AlertEmails;
        entity.Remark = input.Remark;
        entity.StartTime = input.StartTime is { } s ? JobTime.Truncate(s) : null;
        entity.EndTime = input.EndTime is { } e ? JobTime.Truncate(e) : null;
        ApplyTrigger(entity, input);
    }

    /// <summary>触发配置校验与归一(cron 47003 / 其余 47004)。</summary>
    protected virtual void ApplyTrigger(SysJob entity, JobInput input)
    {
        entity.CronExpression = null;
        entity.IntervalSeconds = null;
        entity.OneShotTime = null;
        switch (input.TriggerKind)
        {
            case JobTriggerKind.Cron:
                AdminException.ThrowIf(string.IsNullOrWhiteSpace(input.CronExpression), ErrorCode.JobTriggerInvalid);
                try
                {
                    entity.CronExpression = CronExpression.Normalize(input.CronExpression!);
                }
                catch (FormatException ex)
                {
                    throw new AdminException(ErrorCode.JobCronInvalid, new Dictionary<string, object?> { ["reason"] = ex.Message }, ex.Message);
                }
                break;
            case JobTriggerKind.Interval:
                // 下限 5 秒:2s 任务 ≈ 4.3 万行/天,日志表会爆(§13-7)
                AdminException.ThrowIf(input.IntervalSeconds is not >= 5, ErrorCode.JobTriggerInvalid);
                entity.IntervalSeconds = input.IntervalSeconds;
                break;
            case JobTriggerKind.OneShot:
                AdminException.ThrowIf(input.OneShotTime is not { } at || at <= Now, ErrorCode.JobTriggerInvalid);
                entity.OneShotTime = JobTime.Truncate(input.OneShotTime!.Value);
                break;
            default:
                throw new AdminException(ErrorCode.JobTriggerInvalid);
        }
        AdminException.ThrowIf(entity.StartTime is { } start && entity.EndTime is { } end && end <= start, ErrorCode.JobTriggerInvalid);
    }

    /// <summary>HTTP/SQL 的处理器名由服务端固定(消费者填什么都不算数);编译类必须在已注册清单里。</summary>
    protected virtual string ResolveHandlerName(JobInput input) => input.HandlerKind switch
    {
        JobHandlerKind.Http => typeof(HttpAdminJob).FullName!,
        JobHandlerKind.Sql => typeof(SqlAdminJob).FullName!,
        _ => ValidateCompiledHandler(input.HandlerName),
    };

    private string ValidateCompiledHandler(string handlerName)
    {
        AdminException.ThrowIf(string.IsNullOrWhiteSpace(handlerName), ErrorCode.JobHandlerNotFound);
        // 内置的 HTTP/SQL 处理器只能经对应的 HandlerKind 选;先拦冒充再查清单,保持 47011 错误码契约不变。
        AdminException.ThrowIf(
            handlerName == typeof(HttpAdminJob).FullName || handlerName == typeof(SqlAdminJob).FullName,
            ErrorCode.JobPropsInvalid,
            new Dictionary<string, object?> { ["key"] = "handlerName" });
        AdminException.ThrowIf(
            !ListHandlers().Contains(handlerName, StringComparer.Ordinal),
            ErrorCode.JobHandlerNotFound,
            new Dictionary<string, object?> { ["handlerName"] = handlerName });
        return handlerName;
    }

    /// <summary>
    /// 属性包校验与序列化:HTTP 查 url 并过围栏(47009)+ 逐条校验请求头(拦 CRLF 走私),
    /// SQL 查 sql 并过总闸(47008)。<paramref name="storedProps"/> 非空时,值为掩码的 header 从库里取回原值。
    /// </summary>
    protected virtual string? ValidateAndSerializeProps(JobInput input, string? storedProps)
    {
        var props = new Dictionary<string, string?>(input.Properties ?? new Dictionary<string, string?>());
        switch (input.HandlerKind)
        {
            case JobHandlerKind.Http:
                var url = Prop(props, "url");
                AdminException.ThrowIf(string.IsNullOrWhiteSpace(url), ErrorCode.JobPropsInvalid, new Dictionary<string, object?> { ["key"] = "url" });
                JobHttpFence.ValidateUrl(url!, options.Http);
                var headers = Prop(props, "headers");
                if (!string.IsNullOrWhiteSpace(headers))
                {
                    Dictionary<string, string?>? parsed;
                    try { parsed = JsonSerializer.Deserialize<Dictionary<string, string?>>(headers!); }
                    catch (JsonException)
                    {
                        throw new AdminException(ErrorCode.JobPropsInvalid, new Dictionary<string, object?> { ["key"] = "headers" });
                    }
                    if (parsed is not null)
                    {
                        var previous = ReadStoredHeaders(storedProps);
                        foreach (var key in parsed.Keys.ToList())
                        {
                            // 值仍是掩码 = 前端没改这条,取回库里的原值(掩码本身不能被当成密钥存回去)
                            if (parsed[key] == SecretMask && previous.TryGetValue(key, out var original))
                                parsed[key] = original;
                            JobHttpFence.ValidateHeader(key, parsed[key]);
                        }
                        props["headers"] = JsonSerializer.Serialize(parsed);
                    }
                }
                break;
            case JobHandlerKind.Sql:
                AdminException.ThrowIf(string.IsNullOrWhiteSpace(Prop(props, "sql")), ErrorCode.JobPropsInvalid, new Dictionary<string, object?> { ["key"] = "sql" });
                // 总闸关着时:禁止新建 SQL 任务、禁止改 sql 文本;仍允许改 cron/备注等非载荷字段。
                // 执行侧 SqlAdminJob 继续拒跑(存量 Ready 会记 Failed)。storedProps 空 = 新增路径。
                if (!options.Sql.Enabled)
                {
                    var previousSql = ReadStoredProp(storedProps, "sql");
                    var nextSql = Prop(props, "sql");
                    AdminException.ThrowIf(
                        storedProps is null || !string.Equals(nextSql, previousSql, StringComparison.Ordinal),
                        ErrorCode.JobSqlDisabled);
                }
                break;
        }
        return props.Count == 0 ? null : JsonSerializer.Serialize(props);
    }

    private static Dictionary<string, string?> ReadStoredHeaders(string? storedProps)
    {
        if (string.IsNullOrWhiteSpace(storedProps)) return [];
        try
        {
            var props = JsonSerializer.Deserialize<Dictionary<string, string?>>(storedProps!);
            if (props is null || !props.TryGetValue("headers", out var headers) || string.IsNullOrWhiteSpace(headers)) return [];
            return JsonSerializer.Deserialize<Dictionary<string, string?>>(headers!) ?? [];
        }
        catch (JsonException) { return []; }
    }

    /// <summary>从已存 PropsJson 取单个键;非法 JSON / 缺键 → null。</summary>
    private static string? ReadStoredProp(string? storedProps, string key)
    {
        if (string.IsNullOrWhiteSpace(storedProps)) return null;
        try
        {
            var props = JsonSerializer.Deserialize<Dictionary<string, string?>>(storedProps!);
            return props is not null && props.TryGetValue(key, out var v) ? v : null;
        }
        catch (JsonException) { return null; }
    }

    private static string? Prop(IReadOnlyDictionary<string, string?> props, string key) =>
        props.TryGetValue(key, out var v) ? v : null;

    private DateTime Now => JobTime.Truncate(time.GetLocalNow().DateTime);
}

/// <summary><see cref="IJobLogService"/> 默认实现。</summary>
public class JobLogService(ISqlSugarClient db, JobExecutor executor, TimeProvider time) : IJobLogService
{
    /// <inheritdoc />
    public virtual async Task<PagedList<SysJobLog>> PageAsync(JobLogPageInput input) =>
        await db.Queryable<SysJobLog>()
            .WhereIF(input.JobId is not null, l => l.JobId == input.JobId!.Value)
            .WhereIF(input.RunStatus is not null, l => l.RunStatus == input.RunStatus!.Value)
            .WhereIF(input.StartFrom is not null, l => l.StartTime >= input.StartFrom!.Value)
            .WhereIF(input.StartTo is not null, l => l.StartTime <= input.StartTo!.Value)
            .WhereIF(input.FireInstanceId is not null, l => l.FireInstanceId == input.FireInstanceId!.Value)
            .OrderBy(l => l.Id, OrderByType.Desc)
            .ToPagedListAsync(input.Current, input.Size);

    /// <inheritdoc />
    public virtual async Task KillAsync(long logId)
    {
        var row = await db.Queryable<SysJobLog>().Where(l => l.Id == logId).FirstAsync();
        AdminException.ThrowIf(row is null, ErrorCode.JobLogNotFound);
        AdminException.ThrowIf(row!.EndTime is not null, ErrorCode.JobRunNotAlive);
        await db.Updateable<SysJobLog>()
            .SetColumns(l => new SysJobLog { KillRequested = true })
            .Where(l => l.Id == logId)
            .ExecuteCommandAsync();
        executor.TryCancelLocal(logId);   // 同节点即刻;异节点靠对方 KillPollSeconds 轮询这行旗标
    }

    /// <inheritdoc />
    public virtual async Task<int> ClearAsync(JobLogClearInput input)
    {
        var cutoff = input.BeforeDays is { } days && days > 0
            ? JobTime.Truncate(time.GetLocalNow().DateTime).AddDays(-days)
            : (DateTime?)null;
        return await db.Deleteable<SysJobLog>()
            .Where(l => l.EndTime != null)   // 运行中的记录一律保留:删了就再也不知道它在跑
            .WhereIF(cutoff is not null, l => l.CreateTime < cutoff!.Value)
            .WhereIF(input.JobId is not null, l => l.JobId == input.JobId!.Value)
            .ExecuteCommandAsync();
    }
}
