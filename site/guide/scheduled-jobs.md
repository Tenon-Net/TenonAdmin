# Scheduled Jobs

Periodic work—such as daily reports, expired data cleanup, and external endpoint checks—runs through the built-in scheduled jobs module. Calling `AddTenonAdmin()` automatically starts the scheduler inside the API process, supporting compiled code jobs, HTTP callbacks, and SQL scripts, along with a management UI, execution logs, retries, and failure alerts.

## Writing and Registering a Compiled Job

When a job needs database access or business services, implement `IAdminJob`:

```csharp
using TenonAdmin.Core;

public class DailyReportJob(IOrderReportService reports) : IAdminJob
{
    public async Task ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken)
    {
        // Read custom values from the job's configured property bag
        var scope = context.Properties.TryGetValue("scope", out var v) && !string.IsNullOrWhiteSpace(v)
            ? v
            : "all";

        var count = await reports.GenerateDailyAsync(scope, cancellationToken);
        context.Log?.Invoke($"Daily report generated (scope: {scope}, records: {count})");
    }
}
```

Register the handler in `Program.cs` the same way built-in jobs are registered:

```csharp
using Microsoft.Extensions.DependencyInjection.Extensions;
using TenonAdmin.Core;

builder.Services.TryAddEnumerable(ServiceDescriptor.Scoped<IAdminJob, DailyReportJob>());
```

The handler identifier defaults to the full type name (override `IAdminJob.Name` to customize it). Restart the backend, go to **System → Scheduled Jobs** in the admin UI, create a **Compiled** job, and select `DailyReportJob` from the handler dropdown. Run it once manually with **Run Once**, inspect the execution log to verify status and output, and then enable the schedule. If the new handler does not appear in the dropdown, verify that the `TryAddEnumerable` registration ran.

In the job list, check **Status** to confirm whether a job is enabled, then inspect run statistics and execution logs to diagnose results. Click the image to view full size:

[![Job list and execution statistics](/screenshots/scheduled-jobs.png)](/screenshots/scheduled-jobs.png)

## Job Types and Parameter Passing

Alongside compiled `IAdminJob` handlers, you can configure codeless HTTP and SQL jobs directly in the admin UI:

| Job Type | Parameter Source | Typical Use Case |
|---|---|---|
| Compiled (`IAdminJob`) | Job property bag + injected business services | Database reads/writes and reusing domain services |
| HTTP Callback | `url`, `method`, `headers`, `body` in the property bag | Calling other microservices, triggering webhooks, or health sweeps |
| SQL Script | `sql` in the property bag | Periodic archiving or data fixes (**disabled by default**) |

**Reading job parameters (`context.Properties`)**: Each job stores a set of key-value parameters (a property bag), passed to the handler as a read-only dictionary via `context.Properties`. Use it for configurable values such as report scope, target URLs, or batch sizes; continue injecting database contexts and business services through the constructor.

**SQL job safety switch**: SQL jobs are disabled by default. To enable them, explicitly set `TenonAdmin:Jobs:Sql:Enabled` to `true` in `appsettings.json`. When enabled, SQL jobs execute directly under the application's configured database account, so strictly limit who can edit scheduled jobs.

**HTTP job target address restrictions**: Cloud metadata ranges (`169.254.0.0/16`, `fd00:ec2::/32`, `fe80::/10`) are blocked by default, while regular private network services are allowed. To restrict targets further, configure an allowlist in `TenonAdmin:Jobs:Http:AllowedHosts`. The system validates target IPs when saving the job, before starting execution, and again after DNS resolution when establishing the connection, preventing DNS rebinding bypasses.

## Cron Expressions and Execution Frequency

Scheduled jobs use 6-field Cron expressions with seconds first (if you enter 5 fields, the system automatically prepends a seconds field):

```text
sec min hour day month dow
0   30  3    *   *     ?     Daily at 03:30
*/5 *   *    *   *     ?     Every 5 seconds
0   0   0    L   *     ?     Midnight on the last day of the month
0   0   9    ?   *     5L    09:00 on the last Friday of the month
```

Standard wildcards `* , - / ?` are supported. The day field supports `L` (last day of month), `L-3` (three days before end of month), `15W` (nearest weekday to the 15th), and `LW` (last weekday of the month). The day-of-week field supports `5L` (last Friday) and `5#3` (third Friday).

::: tip Day and day-of-week cannot both be specified
Following Quartz rules, you cannot specify concrete values for both "day" and "day-of-week". One side must be `?`, or saving returns error code `47003`.
:::

The admin UI includes a visual Cron editor supporting "every / range / step / specific" modes per field and a live preview of the next five fire times (via `POST /api/v1/sys/job/preview-cron`, accessible to any signed-in user without a separate permission).

**Minimum frequency and log retention**:

- Fixed-interval jobs have a minimum interval of 5 seconds; values below 5 return error code `47004`.
- Although Cron allows `*` in the seconds field, running every second generates roughly 86,000 log entries per day. The preview warns about this, so pick an appropriate interval.
- Execution logs are retained for 30 days by default and can be adjusted via `sys.job.logRetentionDays` in **System → Config Center**. The built-in log cleanup job deletes expired records in batches daily at 03:30; you can view, pause, or reschedule it in the job list.

## Retries, Timeouts, and Alerts

Failure-handling policies can be configured independently for each job:

| Setting | Behavior |
|---|---|
| Retry count / retry interval | Retries automatically within the same trigger; all attempts share a `FireInstanceId` for grouping in logs |
| Timeout (seconds) | Cancels the run via `CancellationToken` on timeout and records a timeout; timed-out or manually cancelled runs do not retry |
| Consecutive failure threshold | Sends an alert when reached and moves the job to a panic-paused state, halting further automatic runs |
| In-app / email alerts | In-app notices go to the job creator and super admins; when job-level email recipients are empty, falls back to `sys.job.alertEmails` in Config Center |

Once a job enters the panic-paused state, an operator must investigate the root cause and re-enable it manually in the UI to resume scheduling, preventing nonstop errors from flooding logs. The alert fires only once when the threshold is crossed.

::: warning Job handlers must use async I/O
Pass `cancellationToken` through every async database and network call, and avoid blocking thread-pool threads with `Thread.Sleep`, `.Result`, or `.Wait()`. `TenonAdmin:Jobs:MaxConcurrentRuns` (default `8`) only caps concurrent runs and cannot prevent thread-pool starvation caused by synchronous blocking.
:::

## Multi-Node Deduplication and Standalone Worker Processes

As your deployment grows, scheduled jobs adapt to three operating modes without changes to business code:

### 1. Automatic Resume After Restart and Misfire Policies

All job configurations and next run times are stored in the database, so restarting the process does not lose schedules. If downtime causes missed triggers, the scheduler applies the job's Misfire policy on startup:

- `Skip` (default): Ignores missed occurrences during downtime and advances straight to the next future trigger time.
- `FireOnceNow`: Catches up immediately with a single run (even if multiple triggers were missed). If your business requires day-by-day backfill, check for missing dates and recompute them in business code.

### 2. Automatic Deduplication Across Multiple Replicas

When multiple API instances share the same database, two mechanisms guarantee that each scheduled occurrence runs only once across the cluster:

1. **Database lease leader election**: Nodes compete for a leader lease via `sys_job_lock`, and only the leader scans for due jobs. If the leader goes silent, a standby takes over within about 40 seconds (30s lease + 10s heartbeat). Multi-node deployments must use MySQL, PostgreSQL, or SQL Server—not SQLite.
2. **Database optimistic-lock claim**: Before triggering a job, the scheduler performs an atomic conditional update on the job row:

```sql
UPDATE sys_job SET NextRunTime = @next
WHERE Id = @id AND NextRunTime = @expected AND Status = 1
```

Only the node whose update affects 1 row executes the job. Even if a former leader recovers from a long stall or network hiccup and scans again, the new leader has already advanced `NextRunTime`, so the condition fails and no duplicate trigger occurs.

Keep in mind that the scheduling layer guarantees "one scheduled slot is not triggered by multiple nodes simultaneously." Retries, manual re-runs, or external timeouts can still invoke business operations more than once, so jobs involving payments, SMS, or external sync should enforce idempotency using business keys.

### 3. Standalone Worker Process Deployment

To keep scheduled jobs running during API upgrades or isolate heavy jobs from web traffic, deploy a separate background Worker process (see `backend/samples/WorkerHost`):

```csharp
using TenonAdmin.Services;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.TryAddEnumerable(ServiceDescriptor.Scoped<IAdminJob, DailyReportJob>());
builder.Services.AddTenonAdminWorker(builder.Configuration);

await builder.Build().RunAsync();
```

When a standalone Worker and API nodes share the same database, check these three settings:

- **Disable scheduling on API nodes**: Set `TenonAdmin:Jobs:SchedulerEnabled` to `false` on API nodes so the Worker handles scheduling exclusively. API nodes can still view logs, edit jobs, and trigger manual runs.
- **Schema ownership and worker ID**: Turn off auto-table creation and data seeding on the Worker so API nodes manage schema. If `TenonAdmin:Id:WorkerId` is not explicitly set, each process automatically claims a conflict-free worker ID through the shared database lease; if set manually, every process must have a unique value.
- **Unified timezone**: The scheduler uses server local time, so keep all API nodes and Worker processes in the same timezone. Remember to set the `TZ` environment variable in container deployments (see [Docker Deployment](/guide/deployment/docker)).

## Common Operations Switches

| Setting | Default | Description |
|---|---|---|
| `TenonAdmin:Jobs:SchedulerEnabled` | `true` | Whether this process participates in leader election and scheduling; `false` keeps management endpoints without running background scheduling |
| `TenonAdmin:Api:DisabledModules` | `[]` | Adding `"Job"` disables job-management HTTP routes (does not stop the background scheduler; also set `SchedulerEnabled` to `false` to disable completely) |
| `TenonAdmin:Jobs:MaxConcurrentRuns` | `8` | Maximum number of concurrent job runs per node |
| `TenonAdmin:Jobs:Http:AllowedHosts` | `null` | Host allowlist for HTTP jobs; when empty, only the cloud metadata blocklist applies |
| `TenonAdmin:Jobs:Sql:Enabled` | `false` | Whether SQL jobs are permitted to run |

In addition, enabling demo mode automatically blocks the **Run Once** action so external visitors cannot use HTTP jobs to send arbitrary requests.
