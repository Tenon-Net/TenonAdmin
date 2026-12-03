using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TenonAdmin.Core;
using TenonAdmin.Services;

namespace TenonAdmin.Tests;

/// <summary>
/// 执行器(scheduling-ledger §5.4):重试共享 FireInstanceId、超时/取消不重试、47005 失败行、
/// 连败 Panic 且告警只发跨阈那一次、OneShot 成功即完结、本机 kill。
/// </summary>
public class JobExecutorTests : IAsyncLifetime
{
    private readonly string _id = $"jobexec-{Guid.NewGuid():N}";
    private readonly string _dbFile;
    private readonly MutableTime _clock = new(new DateTimeOffset(2026, 7, 26, 0, 0, 0, TimeSpan.Zero));
    private readonly JobEngineHost _host;
    private readonly CapturingEmailSender _email = new();

    public JobExecutorTests()
    {
        _dbFile = Path.Combine(Path.GetTempPath(), $"tenon-{_id}.db");
        _host = new JobEngineHost(_id, _dbFile, "node-a", _clock, configure: services =>
        {
            services.AddSingleton<IEmailSender>(_email);   // 前置注册压过内核默认(六件套姿势)
            services.TryAddEnumerable(ServiceDescriptor.Scoped<IAdminJob, FlakyJob>());
            services.TryAddEnumerable(ServiceDescriptor.Scoped<IAdminJob, SlowJob>());
            services.TryAddEnumerable(ServiceDescriptor.Scoped<IAdminJob, AlwaysFailJob>());
            services.TryAddEnumerable(ServiceDescriptor.Scoped<IAdminJob, OkJob>());
            services.TryAddEnumerable(ServiceDescriptor.Scoped<IAdminJob, IdleToggleJob>());
        });
        _host.InitTables();
        FlakyJob.RemainingFailures = 2;
        IdleToggleJob.NextIsIdle = true;
    }

    private sealed class CapturingEmailSender : IEmailSender
    {
        public readonly List<string> Sent = [];
        public Task SendAsync(string to, string subject, string htmlBody, CancellationToken cancellationToken = default)
        {
            lock (Sent) Sent.Add(to);
            return Task.CompletedTask;
        }
    }

    private sealed class OkJob : IAdminJob
    {
        public Task ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FlakyJob : IAdminJob
    {
        public static int RemainingFailures = 2;   // 类内测试串行(xUnit 同类不并行),静态计数安全
        public Task ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken)
        {
            if (Interlocked.Decrement(ref RemainingFailures) >= 0)
                throw new InvalidOperationException($"故意失败(第 {context.RetryIndex} 次尝试)");
            return Task.CompletedTask;
        }
    }

    private sealed class SlowJob : IAdminJob
    {
        public Task ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken)
            => Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
    }

    private sealed class AlwaysFailJob : IAdminJob
    {
        public Task ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken)
            => throw new InvalidOperationException("永远失败");
    }

    private sealed class IdleToggleJob : IAdminJob
    {
        public static bool NextIsIdle = true;
        public Task ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken)
        {
            if (NextIsIdle) context.MarkIdle();
            else context.Log?.Invoke("dispatched 1 item");
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Retries_share_fire_instance_and_success_resets_consecutive_errors()
    {
        FlakyJob.RemainingFailures = 2;
        var job = await _host.InsertJobAsync(typeof(FlakyJob).FullName!, j =>
        {
            j.RetryCount = 2;
            j.RetryIntervalSeconds = 0;
            j.ConsecutiveErrors = 5;   // 成功必须清零
        });
        await _host.Executor.FireAndTrack(job, _host.Now, JobFireMode.Schedule);

        var logs = await _host.ReadLogsAsync(job.Id);
        Assert.Equal(3, logs.Count);
        Assert.Single(logs.Select(l => l.FireInstanceId).Distinct());
        Assert.Equal([0, 1, 2], logs.Select(l => l.RetryIndex).ToArray());
        Assert.Equal([JobRunStatus.Failed, JobRunStatus.Failed, JobRunStatus.Success], logs.Select(l => l.RunStatus).ToArray());
        Assert.All(logs, l => Assert.NotNull(l.EndTime));
        Assert.Equal(0, (await _host.ReadJobAsync(job.Id)).ConsecutiveErrors);
    }

    [Fact]
    public async Task Timeout_closes_as_timeout_and_does_not_retry()
    {
        var job = await _host.InsertJobAsync(typeof(SlowJob).FullName!, j =>
        {
            j.TimeoutSeconds = 1;
            j.RetryCount = 3;   // 取消不重试:仍应只有一行
        });
        await _host.Executor.FireAndTrack(job, _host.Now, JobFireMode.Schedule);

        var log = Assert.Single(await _host.ReadLogsAsync(job.Id));
        Assert.Equal(JobRunStatus.Timeout, log.RunStatus);
        var row = await _host.ReadJobAsync(job.Id);
        Assert.Equal(1, row.NumberOfErrors);   // 超时计失败
        Assert.Equal(1, row.ConsecutiveErrors);
    }

    [Fact]
    public async Task Unregistered_handler_fails_loudly_without_retry()
    {
        var job = await _host.InsertJobAsync("No.Such.Handler", j => j.RetryCount = 2);
        await _host.Executor.FireAndTrack(job, _host.Now, JobFireMode.Schedule);

        var log = Assert.Single(await _host.ReadLogsAsync(job.Id));
        Assert.Equal(JobRunStatus.Failed, log.RunStatus);
        Assert.Contains("47005", log.ErrorText);
        Assert.Contains("No.Such.Handler", log.ErrorText);
    }

    [Fact]
    public async Task Panic_fires_alert_exactly_once_at_threshold()
    {
        var job = await _host.InsertJobAsync(typeof(AlwaysFailJob).FullName!, j =>
        {
            j.FailAlertThreshold = 2;
            j.AlertByNotice = true;
            j.AlertEmails = "ops@test.local";
        });

        await _host.Executor.FireAndTrack(job, _host.Now, JobFireMode.Schedule);
        var afterFirst = await _host.ReadJobAsync(job.Id);
        Assert.Equal(JobStatus.Ready, afterFirst.Status);
        Assert.Equal(1, afterFirst.ConsecutiveErrors);
        Assert.Empty(_email.Sent);

        await _host.Executor.FireAndTrack(job, _host.Now, JobFireMode.Schedule);
        var afterSecond = await _host.ReadJobAsync(job.Id);
        Assert.Equal(JobStatus.Panic, afterSecond.Status);
        Assert.Null(afterSecond.NextRunTime);
        Assert.Equal(["ops@test.local"], _email.Sent);
        var notices = await _host.Db.Queryable<SysNotice>().ToListAsync();
        var notice = Assert.Single(notices);
        Assert.Contains(job.Name, notice.Title);
        // 定向超管,不广播
        Assert.Equal(ReceiverType.User, notice.ReceiverType);

        // 第三次失败:已是 Panic,Ready→Panic 的 CAS 不再成功 → 不重复告警
        await _host.Executor.FireAndTrack(job, _host.Now, JobFireMode.Schedule);
        Assert.Single(_email.Sent);
        Assert.Single(await _host.Db.Queryable<SysNotice>().ToListAsync());
    }

    [Fact]
    public async Task One_shot_success_marks_job_completed()
    {
        var job = await _host.InsertJobAsync(typeof(OkJob).FullName!, j =>
        {
            j.TriggerKind = JobTriggerKind.OneShot;
            j.IntervalSeconds = null;
            j.OneShotTime = _host.Now;
        });
        await _host.Executor.FireAndTrack(job, _host.Now, JobFireMode.Schedule);
        Assert.Equal(JobStatus.Completed, (await _host.ReadJobAsync(job.Id)).Status);
    }

    [Fact]
    public async Task Local_kill_cancels_run_without_counting_failure()
    {
        var job = await _host.InsertJobAsync(typeof(SlowJob).FullName!);
        var fire = _host.Executor.FireAndTrack(job, _host.Now, JobFireMode.Manual);
        await CancelLocalWhenRegisteredAsync(job.Id);
        await fire;

        var closed = Assert.Single(await _host.ReadLogsAsync(job.Id));
        Assert.Equal(JobRunStatus.Cancelled, closed.RunStatus);
        var row = await _host.ReadJobAsync(job.Id);
        Assert.Equal(0, row.NumberOfErrors);      // 取消不计失败
        Assert.Equal(1, row.NumberOfRuns);        // Manual 触发在收尾处补计数
    }

    [Fact]
    public async Task TryFire_serial_skip_rejects_concurrent_manual_fires_atomically()
    {
        // 可阻塞的 SerialSkip handler:并发 TryFire 只应有一条 Started,其余 AlreadyRunning
        var job = await _host.InsertJobAsync(typeof(SlowJob).FullName!, j =>
        {
            j.ConcurrencyMode = JobConcurrencyMode.SerialSkip;
            j.TimeoutSeconds = 30;
        });

        var results = new JobFireResult[8];
        var tasks = new Task?[8];
        Parallel.For(0, 8, i =>
        {
            results[i] = _host.Executor.TryFireAndTrack(job, _host.Now, JobFireMode.Manual, out tasks[i]);
        });

        Assert.Equal(1, results.Count(r => r == JobFireResult.Started));
        Assert.Equal(7, results.Count(r => r == JobFireResult.AlreadyRunning));
        Assert.Equal(1, _host.Executor.InFlightCount);

        var started = tasks.Single(t => t is not null && t != Task.CompletedTask)!;
        await CancelLocalWhenRegisteredAsync(job.Id);
        await started;
    }

    [Fact]
    public async Task TryFire_never_exceeds_max_concurrent_runs()
    {
        // 多个不同任务并行;容量 2 时并发 Started 数永远 ≤ 2
        var previous = _host.Jobs.MaxConcurrentRuns;
        _host.Jobs.MaxConcurrentRuns = 2;
        try
        {
            var jobs = new List<SysJob>();
            for (var i = 0; i < 6; i++)
                jobs.Add(await _host.InsertJobAsync(typeof(SlowJob).FullName!, j =>
                {
                    j.ConcurrencyMode = JobConcurrencyMode.Parallel;
                    j.TimeoutSeconds = 30;
                }));

            var results = new JobFireResult[6];
            var fires = new Task?[6];
            Parallel.For(0, 6, i =>
            {
                results[i] = _host.Executor.TryFireAndTrack(jobs[i], _host.Now, JobFireMode.Manual, out fires[i]);
            });

            Assert.Equal(2, results.Count(r => r == JobFireResult.Started));
            Assert.Equal(4, results.Count(r => r == JobFireResult.LimitReached));
            Assert.True(_host.Executor.InFlightCount <= 2);

            // 收尾:取消已启动的,避免 Dispose 时挂起
            for (var i = 0; i < jobs.Count; i++)
            {
                if (results[i] != JobFireResult.Started) continue;
                await CancelLocalWhenRegisteredAsync(jobs[i].Id);
            }
            await Task.WhenAll(fires.Where(t => t is not null).Cast<Task>());
        }
        finally
        {
            _host.Jobs.MaxConcurrentRuns = previous;
        }
    }

    private async Task CancelLocalWhenRegisteredAsync(long jobId)
    {
        var cancelled = false;
        await _host.WaitForLogsAsync(jobId, logs =>
        {
            var open = logs.FirstOrDefault(l => l.EndTime is null);
            return open is not null && (cancelled = _host.Executor.TryCancelLocal(open.Id));
        });
        Assert.True(cancelled);
    }

    [Fact]
    public async Task Reserved_slot_blocks_manual_fire_and_claim_failure_releases_it()
    {
        var previous = _host.Jobs.MaxConcurrentRuns;
        _host.Jobs.MaxConcurrentRuns = 1;
        try
        {
            var job = await _host.InsertJobAsync(typeof(SlowJob).FullName!, j => j.ConcurrencyMode = JobConcurrencyMode.Parallel);

            Assert.Equal(JobFireResult.Started, _host.Executor.TryReserveFire(out var reservation));
            Assert.Equal(1, _host.Executor.InFlightCount);
            Task<JobFireResult> competing;
            using (ExecutionContext.SuppressFlow())
            {
                competing = Task.Run(() =>
                    _host.Executor.TryFireAndTrack(job, _host.Now, JobFireMode.Manual, out _));
            }
            Assert.Equal(JobFireResult.LimitReached, await competing);

            reservation!.Dispose();
            Assert.Equal(0, _host.Executor.InFlightCount);
        }
        finally
        {
            _host.Jobs.MaxConcurrentRuns = previous;
        }
    }

    [Fact]
    public async Task Drain_waits_for_reserved_fire_and_allows_it_to_start()
    {
        var job = await _host.InsertJobAsync(typeof(OkJob).FullName!);
        Assert.Equal(JobFireResult.Started, _host.Executor.TryReserveFire(out var reservation));

        var drain = _host.Executor.DrainAsync(CancellationToken.None);
        Assert.False(drain.IsCompleted);
        Assert.Equal(
            JobFireResult.Started,
            _host.Executor.TryFireAndTrack(job, _host.Now, JobFireMode.Schedule, out var fire));

        await fire!;
        await drain;
        reservation!.Dispose();
        Assert.Equal(0, _host.Executor.InFlightCount);
    }

    [Fact]
    public async Task Skip_when_idle_drops_empty_schedule_log_but_keeps_busy_and_manual_runs()
    {
        var job = await _host.InsertJobAsync(typeof(IdleToggleJob).FullName!, j => j.LogMode = JobLogMode.SkipWhenIdle);

        // 1) 调度触发且空拍 → 临时 Running 行在收尾时移除,不刷执行记录表
        IdleToggleJob.NextIsIdle = true;
        await _host.Executor.FireAndTrack(job, _host.Now, JobFireMode.Schedule);
        Assert.Empty(await _host.ReadLogsAsync(job.Id));

        // 2) 调度触发且实际有产出 → 保留 Success 记录
        IdleToggleJob.NextIsIdle = false;
        await _host.Executor.FireAndTrack(job, _host.Now, JobFireMode.Schedule);
        var busyLogs = await _host.ReadLogsAsync(job.Id);
        var busyLog = Assert.Single(busyLogs);
        Assert.Equal(JobRunStatus.Success, busyLog.RunStatus);
        Assert.Contains("dispatched 1 item", busyLog.MessageText);

        // 3) 手动「执行一次」即使空拍也一律留痕,保证管理员点按钮能看到反馈
        IdleToggleJob.NextIsIdle = true;
        await _host.Executor.FireAndTrack(job, _host.Now, JobFireMode.Manual);
        var afterManual = await _host.ReadLogsAsync(job.Id);
        Assert.Equal(2, afterManual.Count);
        Assert.Contains(afterManual, l => l.FireMode == JobFireMode.Manual && l.RunStatus == JobRunStatus.Success);
    }

    [Fact]
    public async Task Failure_only_mode_drops_schedule_success_but_keeps_failures_and_manual_runs()
    {
        var okJob = await _host.InsertJobAsync(typeof(OkJob).FullName!, j => j.LogMode = JobLogMode.FailureOnly);
        await _host.Executor.FireAndTrack(okJob, _host.Now, JobFireMode.Schedule);
        Assert.Empty(await _host.ReadLogsAsync(okJob.Id));

        await _host.Executor.FireAndTrack(okJob, _host.Now, JobFireMode.Manual);
        Assert.Single(await _host.ReadLogsAsync(okJob.Id));

        var failJob = await _host.InsertJobAsync(typeof(AlwaysFailJob).FullName!, j => j.LogMode = JobLogMode.FailureOnly);
        await _host.Executor.FireAndTrack(failJob, _host.Now, JobFireMode.Schedule);
        var failLog = Assert.Single(await _host.ReadLogsAsync(failJob.Id));
        Assert.Equal(JobRunStatus.Failed, failLog.RunStatus);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
        TestDb.Cleanup(_id, _dbFile);
    }
}
