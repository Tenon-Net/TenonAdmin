# Health Checks and Operations Monitoring

Once a service is live, orchestrators need to know whether each instance is alive and ready, and administrators need quick ways to inspect runtime resources, diagnose 500 errors, and flush stale cache entries. TenonAdmin ships anonymous health check probes alongside role-protected endpoints for server monitoring, exception logs, and cache flushing.

## Quick Troubleshooting Guide

| Scenario | Endpoint or feature | How to diagnose |
| --- | --- | --- |
| Container orchestrator or load balancer probing instance status | `/health`, `/health/ready` | Use the liveness probe for process responsiveness and the readiness probe for database and cache connectivity |
| Pages feel broadly slow and resources may be strained | Server monitor | Take a one-shot CPU, memory, and disk snapshot; leave long-term trends to an external monitoring system |
| An API endpoint returns 500 | Exception logs | Copy the record's `TraceId` and search application logs to reconstruct the full request timeline |
| UI still shows stale data after a manual database edit | Cache flushing | Flush the matching cache category; if stale data persists, inspect the database and application logs |

These built-in operational endpoints provide first-line diagnostic evidence and are not meant to replace dedicated observability stacks such as Prometheus, Grafana, or ELK.

## Health Check Probes

`MapTenonAdmin()` automatically maps two anonymous health check endpoints that require no bearer token and can be wired directly into Kubernetes, Docker Compose, or a reverse proxy:

| Endpoint | Purpose | Checks performed | Unhealthy status |
| --- | --- | --- | --- |
| `GET /health` | Liveness probe | Confirms the process responds to HTTP without checking external dependencies | No response or non-200 |
| `GET /health/ready` | Readiness probe | Runs dependency checks tagged `ready`, including `db` and `cache` | Returns `503` if any dependency fails |

The readiness probe executes two live dependency checks:

- **`db` (`DatabaseHealthCheck`)**: Executes a lightweight `select 1` query against the primary database; returns `Unhealthy` on connection error or timeout.
- **`cache` (`CacheHealthCheck`)**: Writes and reads back the probe key `health:ready:probe` (5-second TTL) through the active `ICacheProvider` to verify cache read/write connectivity; when backed by Redis, this directly checks Redis availability.

Quick CLI verification:

```bash
curl -i http://localhost:5100/health
curl -i http://localhost:5100/health/ready
```

Both endpoints return `200 OK` with `Healthy` under normal operation. For probe configuration in production environments, see [Docker Deployment](/guide/deployment/docker) and [Traditional Deployment](/guide/deployment/traditional).

## Server Runtime Monitoring

`GET /api/v1/sys/monitor/server` (controller `MonitorController`, module `Monitor`, protected by `[RolePermission]`) returns a live snapshot of the current process and host, including CPU usage, memory consumption, disk space, and .NET runtime details. All metrics are read directly from the runtime environment—nothing is persisted to the database and no historical time series is kept.

```csharp
public class MonitorService(TimeProvider time, ILogger<MonitorService> logger) : IMonitorService
{
    protected virtual TimeSpan CpuSampleWindow => TimeSpan.FromMilliseconds(500);

    public virtual async Task<ServerInfoOutput> GetServerInfoAsync(CancellationToken cancellationToken = default)
    {
        // Read host, memory, and disk info, then take a single process CPU sample
        // ProcessCpuPercent = await SampleCpuPercentAsync(proc, cancellationToken)
    }
}
```

CPU usage is not a static counter handed over by the OS; it is calculated by sampling `Process.TotalProcessorTime` before and after `CpuSampleWindow` (500 ms by default), dividing the delta by the elapsed window and logical core count to produce a 0–100 percentage.

For that reason, the frontend monitor page (`views/system/monitor` in both the Vue and React templates) provides only a manual refresh button with no automatic polling, avoiding continuous sampling overhead. If CPU or memory looks abnormally high, check your deployment's application logs to pinpoint slow requests or hot endpoints; for continuous metrics curves and threshold alerts, connect an external monitoring stack.

## Exception Logs

Exception logs are stored in `sys_exception_log` and share `SysLogController` (module `Log`) with operation logs and login logs, exposing two endpoints:

- `GET /api/v1/sys/log/exception/page`: Queries exception logs in reverse chronological order with pagination.
- `DELETE /api/v1/sys/log/exception`: Clears all exception logs (a physical, irreversible delete; the clear action itself is recorded in the operation log).

Unlike operation logs written explicitly by business code, exception logs are captured automatically by the global `ExceptionLogFilter` whenever an unhandled exception occurs:

```csharp
internal sealed class ExceptionLogFilter(ILogService logService) : IAsyncExceptionFilter
{
    public async Task OnExceptionAsync(ExceptionContext context)
    {
        if (context.Exception is AdminException) return; // Business exceptions are not written to the exception log table

        await logService.RecordExceptionAsync(new ExceptionLogEntry { /* method, path, TraceId, exception type, message, stack trace */ });
        // ExceptionHandled is intentionally left false so the framework still returns 500 normally
    }
}
```

Key behaviors to keep in mind when working with exception logs:

- **Expected business exceptions are skipped**: Deliberately thrown `AdminException` instances represent normal business branches (already carrying an explicit `ErrorCode` in the response) and are excluded so they do not drown out genuine crashes.
- **Original error handling is preserved**: The filter does not set `ExceptionHandled`, so requests still follow standard 500 error handling. Persisting the log record is itself fault-tolerant and never masks the original exception if the write fails.
- **Length truncation and sensitive-data protection**: Messages are truncated to 2000 characters and stack traces to 8000 characters. **Request and response bodies are never recorded**, preventing plaintext passwords, tokens, or other secrets from landing in the database.
- **Correlation with application logs**: Every record stores `TraceId` (matching `HttpContext.TraceIdentifier`). Searching that ID in your application logs reconstructs the complete request context before and after the failure.

## Cache Flushing

`CacheController` (route prefix `/api/v1/sys/cache`, module `Cache`) provides four targeted flush endpoints, all protected by `[RolePermission]` and audited via `[OperationLog]`:

| Endpoint | Effect | Return value |
| --- | --- | --- |
| `POST /api/v1/sys/cache/flush-auth` | Clears permission and data-scope caches for all users | Number of users cleared |
| `POST /api/v1/sys/cache/flush-dict` | Clears all dictionary item caches | Number of dictionary types cleared |
| `POST /api/v1/sys/cache/flush-config` | Clears all system configuration caches | Number of config keys cleared |
| `POST /api/v1/sys/cache/rebuild-portal` | Increments the menu cache version so all users' portal menu and module caches become invalid immediately | New incremented version number |

Here is how portal cache invalidation bumps the version counter:

```csharp
public virtual Task<long> RebuildPortalAsync(CancellationToken cancellationToken = default) =>
    // Increment the menu cache version; older keys are no longer read and expire naturally by TTL
    cache.IncrementAsync(CacheKeys.PortalGeneration, cancellationToken: cancellationToken);
```

Normal changes made through the admin UI or built-in services invalidate their caches automatically. These endpoints are intended for forced refreshes after manual database edits or during troubleshooting. If the UI still displays stale data after flushing the relevant cache, the cause is usually outside the cache—check the database and application logs next.

The cache module supports flushing only and deliberately omits key-listing or value-reading endpoints for two reasons:

- The default in-memory cache (`IMemoryCache`) does not support safely enumerating all keys.
- Cache keys can embed sensitive identifiers such as phone numbers or IP addresses, and cache values can contain plaintext verification codes or one-time tokens; exposing read endpoints would introduce security risks (see [Security Hardening](/backend/security-hardening)).

## OpenTelemetry Observability & Group-Bot Alerting

When you need long-term metric history, distributed tracing across services, or instant chat notifications when scheduled jobs enter `Panic` or outbound deliveries fail, install the lightweight `TenonAdmin.Observability.OpenTelemetry` and `TenonAdmin.Alerting.Webhook` extension packages.

### OpenTelemetry Tracing & Metrics

`TenonAdmin.Core` provides a built-in pure-BCL `TenonDiagnostics` instrumentation surface (with `ActivitySource` and `Meter` both named `"TenonAdmin"`) requiring zero third-party dependencies. It emits spans and metrics for SqlSugar slow/error SQL queries, `JobExecutor` runs, workflow execution, and integration outbound HTTP calls using only low-cardinality tags and exception type names—raw SQL text and parameter values are never exported.

After installing `TenonAdmin.Observability.OpenTelemetry`, register it in `Program.cs` before `AddTenonAdmin()`:

```csharp
builder.Services.AddTenonAdminOpenTelemetry(builder.Configuration);
builder.Services.AddTenonAdmin(builder.Configuration);
```

Settings live under `TenonAdmin:Observability`, where `Enabled` defaults to `false` (leaving zero-config hosts untouched):

```jsonc
{
  "TenonAdmin": {
    "Observability": {
      "Enabled": true,
      "ServiceName": "TenonApp",
      "OtlpEndpoint": "http://127.0.0.1:4317",
      "OtlpProtocol": "Grpc",
      "TraceSamplingRatio": 1.0,
      "ConsoleExporter": false,
      "ExcludePaths": ["/health", "/health/ready"]
    }
  }
}
```

`ExcludePaths` filters health probe traffic by default, and you can append application sources/meters or resource attributes through `AdditionalSources`, `AdditionalMeters`, and `IOpenTelemetryResourceEnricher`.

### Group-Bot Webhook Alerting

`TenonAdmin.Core` dispatches operational alerts through the `IAlertSink` collection extension point (`TryAddEnumerable`): scheduled jobs entering `Panic` on consecutive failures (even when no alert email addresses are configured) and integration delivery attention alerts (bridged via `AlertSinkDeliveryBridge`) are sent to every registered `IAlertSink`.

Install the pure-BCL `TenonAdmin.Alerting.Webhook` package and register it before `AddTenonAdmin()` to push alerts to WeCom, DingTalk (HMAC-SHA256 URL signing), or Feishu (HMAC-SHA256 signature verification) group bots:

```csharp
builder.Services.AddTenonAdminWebhookAlerting(builder.Configuration);
builder.Services.AddTenonAdmin(builder.Configuration);
```

Configuration lives under `TenonAdmin:Alerting:Webhook` (`Enabled` defaults to `false`) with per-channel `MinSeverity` and `Categories` filters (exact match or `job.*` prefix), optional `KeywordPrefix` and `@` mentions, and UTF-8 2048-byte safe truncation for WeCom. The named Webhook `HttpClient` suppresses default URL logging and HTTP telemetry export so bot secrets and hook tokens never leak.

## Disabling Ops Modules as Needed

Server monitoring, cache flushing, and log management are independent auxiliary modules. If you prefer not to expose some of them in production, disable them by name under `TenonAdmin:Api:DisabledModules`:

```json
{
  "TenonAdmin": {
    "Api": {
      "DisabledModules": ["Monitor", "Cache"]
    }
  }
}
```

The `/health` and `/health/ready` probes are mapped independently and remain unaffected by `DisabledModules`.

::: tip No built-in field-level change log (DiffLog)
The kernel provides request-level operation logs and row-level audit fields, not automatic before-and-after snapshots of every column. If compliance requires field-level change tracking, hook into SqlSugar's `Aop.OnDiffLogEvent` and define the audited entities, fields, and retention policy for your application.
:::
