using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net.Http;

namespace TenonAdmin.Core;

/// <summary>
/// TenonAdmin 内置轻量可观测性仪表盘（仅依赖 .NET BCL <see cref="ActivitySource"/> 与 <see cref="Meter"/>，
/// 不引入任何第三方运行时依赖）。未挂接 OpenTelemetry 等采集器时保持零开销 / 空操作。
/// </summary>
public static class TenonDiagnostics
{
    /// <summary>TenonAdmin 分布式追踪 <see cref="ActivitySource"/> 名称。</summary>
    public const string ActivitySourceName = "TenonAdmin";

    /// <summary>TenonAdmin 运行指标 <see cref="Meter"/> 名称。</summary>
    public const string MeterName = "TenonAdmin";

    /// <summary>内核及卫星模块共用的链路追踪源。</summary>
    public static readonly ActivitySource ActivitySource = new(ActivitySourceName);

    /// <summary>内核及卫星模块共用的指标度量器。</summary>
    public static readonly Meter Meter = new(MeterName);

    /// <summary>
    /// 请求级遥测抑制键：标记包含路径凭据（例如群机器人 Webhook 地址）的出站请求，供 HTTP 追踪采集器跳过记录 <c>url.full</c>。
    /// </summary>
    public static readonly HttpRequestOptionsKey<bool> SuppressHttpClientTelemetryOptionKey = new("TenonAdmin.Telemetry.SuppressHttpClient");

    private static readonly Histogram<double> DbQueryDuration = Meter.CreateHistogram<double>(
        "tenon.db.query.duration",
        unit: "ms",
        description: "SqlSugar 数据库查询与命令执行耗时");

    private static readonly Counter<long> DbSlowQueries = Meter.CreateCounter<long>(
        "tenon.db.slow_queries",
        unit: "{query}",
        description: "超过慢 SQL 阈值的数据库语句计数");

    private static readonly Counter<long> DbErrors = Meter.CreateCounter<long>(
        "tenon.db.errors",
        unit: "{error}",
        description: "数据库执行异常计数");

    private static readonly Histogram<double> JobDuration = Meter.CreateHistogram<double>(
        "tenon.job.duration",
        unit: "ms",
        description: "后台定时任务单次尝试执行耗时");

    private static readonly Counter<long> JobExecutions = Meter.CreateCounter<long>(
        "tenon.job.executions",
        unit: "{execution}",
        description: "后台定时任务尝试结果计数");

    private static readonly Histogram<double> WorkflowCommandDuration = Meter.CreateHistogram<double>(
        "tenon.workflow.command.duration",
        unit: "ms",
        description: "工作流引擎命令单事务执行耗时");

    private static readonly Counter<long> WorkflowCommands = Meter.CreateCounter<long>(
        "tenon.workflow.commands",
        unit: "{command}",
        description: "工作流引擎命令执行计数");

    private static readonly Histogram<double> WorkflowNodeDuration = Meter.CreateHistogram<double>(
        "tenon.workflow.node.duration",
        unit: "ms",
        description: "工作流节点调度执行耗时");

    private static readonly Counter<long> WorkflowNodeExecutions = Meter.CreateCounter<long>(
        "tenon.workflow.node.executions",
        unit: "{execution}",
        description: "工作流节点执行结果计数");

    private static readonly Histogram<double> IntegrationOutboundDuration = Meter.CreateHistogram<double>(
        "tenon.integration.outbound.duration",
        unit: "ms",
        description: "第三方集成出站 HTTP 调用耗时");

    private static readonly Counter<long> IntegrationOutboundCalls = Meter.CreateCounter<long>(
        "tenon.integration.outbound.calls",
        unit: "{call}",
        description: "第三方集成出站 HTTP 调用结果计数");

    private static readonly HashSet<string> KnownSqlOperations = new(StringComparer.Ordinal)
    {
        "SELECT", "INSERT", "UPDATE", "DELETE", "CREATE", "ALTER", "DROP",
        "PRAGMA", "WITH", "REPLACE", "MERGE", "TRUNCATE", "EXEC", "CALL",
    };

    /// <summary>提取低基数 SQL 操作类型（忽略前导空白与注释，未知语句归并为 OTHER）。</summary>
    public static string ParseSqlOperation(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
            return "OTHER";

        var span = sql.AsSpan();
        var i = 0;
        while (i < span.Length)
        {
            while (i < span.Length && char.IsWhiteSpace(span[i]))
                i++;

            if (i + 1 < span.Length && span[i] == '-' && span[i + 1] == '-')
            {
                i += 2;
                while (i < span.Length && span[i] is not ('\r' or '\n'))
                    i++;
                continue;
            }

            if (i + 1 < span.Length && span[i] == '/' && span[i + 1] == '*')
            {
                var closeIdx = span[(i + 2)..].IndexOf("*/");
                if (closeIdx < 0)
                    return "OTHER";
                i += 2 + closeIdx + 2;
                continue;
            }

            break;
        }

        if (i >= span.Length || !char.IsAsciiLetter(span[i]))
            return "OTHER";

        var start = i;
        while (i < span.Length && char.IsAsciiLetter(span[i]))
            i++;

        var keyword = span[start..i].ToString().ToUpperInvariant();
        return KnownSqlOperations.Contains(keyword) ? keyword : "OTHER";
    }

    /// <summary>记录一次 SQL 执行完成指标，并在命中慢 SQL 且存在链路监听器时补记回溯 Span。</summary>
    public static void RecordSqlExecuted(string configId, string dbSystem, string? sql, double elapsedMs, bool isSlow)
    {
        var needSpan = isSlow && ActivitySource.HasListeners();
        var needQueryDuration = DbQueryDuration.Enabled;
        var needSlowCount = isSlow && DbSlowQueries.Enabled;
        if (!needQueryDuration && !needSlowCount && !needSpan)
            return;

        var operation = ParseSqlOperation(sql);
        var durationMs = Math.Max(0, elapsedMs);

        if (needQueryDuration)
        {
            var tags = new TagList
            {
                { "db.config_id", configId },
                { "db.system", dbSystem },
                { "db.operation", operation },
                { "db.slow", isSlow },
                { "db.error", false },
            };
            DbQueryDuration.Record(durationMs, tags);
        }

        if (!isSlow)
            return;

        if (needSlowCount)
        {
            var tags = new TagList
            {
                { "db.config_id", configId },
                { "db.system", dbSystem },
                { "db.operation", operation },
            };
            DbSlowQueries.Add(1, tags);
        }

        if (needSpan)
        {
            using var activity = ActivitySource.StartActivity("tenon.db.slow_query", ActivityKind.Client);
            if (activity is not null)
            {
                var end = DateTime.UtcNow;
                var span = TimeSpan.FromMilliseconds(durationMs);
                activity.SetStartTime(end - span);
                activity.SetTag("db.config_id", configId);
                activity.SetTag("db.system", dbSystem);
                activity.SetTag("db.operation", operation);
                activity.SetTag("db.slow", true);
                activity.SetEndTime(end);
            }
        }
    }

    /// <summary>记录一次 SQL 执行失败指标与错误 Span（不向 Span 导出原始 SQL 文本，仅记录低基数操作类型与异常类型）。</summary>
    public static void RecordSqlError(string configId, string dbSystem, string? sql, Exception? exception)
    {
        var needSpan = ActivitySource.HasListeners();
        var needErrorCount = DbErrors.Enabled;
        var needQueryDuration = DbQueryDuration.Enabled;
        if (!needErrorCount && !needQueryDuration && !needSpan)
            return;

        var operation = ParseSqlOperation(sql);

        if (needErrorCount)
        {
            var tags = new TagList
            {
                { "db.config_id", configId },
                { "db.system", dbSystem },
                { "db.operation", operation },
            };
            DbErrors.Add(1, tags);
        }

        if (needQueryDuration)
        {
            var tags = new TagList
            {
                { "db.config_id", configId },
                { "db.system", dbSystem },
                { "db.operation", operation },
                { "db.slow", false },
                { "db.error", true },
            };
            DbQueryDuration.Record(0, tags);
        }

        if (needSpan)
        {
            using var activity = ActivitySource.StartActivity("tenon.db.error", ActivityKind.Client);
            if (activity is not null)
            {
                activity.SetTag("db.config_id", configId);
                activity.SetTag("db.system", dbSystem);
                activity.SetTag("db.operation", operation);
                if (exception is not null)
                    activity.SetTag("error.type", exception.GetType().FullName);
                // 仅记录异常类型，避免数据库驱动异常原文（如唯一索引冲突中的键值）随 Span 外泄参数值
                activity.SetStatus(ActivityStatusCode.Error, exception?.GetType().Name ?? "SqlError");
            }
        }
    }

    /// <summary>启动定时任务单次尝试 Span。</summary>
    public static Activity? StartJobActivity(string jobCode, string handlerName, string fireMode, int retryIndex)
    {
        var activity = ActivitySource.StartActivity("tenon.job.execute", ActivityKind.Internal);
        if (activity is not null)
        {
            activity.SetTag("job.code", jobCode);
            activity.SetTag("job.handler", handlerName);
            activity.SetTag("job.fire_mode", fireMode);
            activity.SetTag("job.retry_index", retryIndex);
        }
        return activity;
    }

    /// <summary>记录定时任务单次尝试耗时与结果计数。</summary>
    public static void RecordJobExecution(
        string jobCode,
        string handlerName,
        string fireMode,
        string outcome,
        double elapsedMs,
        Activity? activity = null,
        string? errorDescription = null)
    {
        if (activity is not null)
        {
            activity.SetTag("job.outcome", outcome);
            if (!string.Equals(outcome, "Success", StringComparison.Ordinal))
                activity.SetStatus(ActivityStatusCode.Error, errorDescription ?? outcome);
        }

        var needDuration = JobDuration.Enabled;
        var needCount = JobExecutions.Enabled;
        if (!needDuration && !needCount)
            return;

        var tags = new TagList
        {
            { "job.code", jobCode },
            { "job.handler", handlerName },
            { "job.fire_mode", fireMode },
            { "job.outcome", outcome },
        };
        if (needDuration)
            JobDuration.Record(Math.Max(0, elapsedMs), tags);
        if (needCount)
            JobExecutions.Add(1, tags);
    }

    /// <summary>启动工作流命令 Span。</summary>
    public static Activity? StartWorkflowCommandActivity(string commandName)
    {
        var activity = ActivitySource.StartActivity("tenon.workflow.command", ActivityKind.Internal);
        activity?.SetTag("workflow.command", commandName);
        return activity;
    }

    /// <summary>记录工作流命令执行耗时与结果计数。</summary>
    public static void RecordWorkflowCommand(
        string commandName,
        double elapsedMs,
        bool succeeded,
        Activity? activity = null,
        Exception? exception = null)
    {
        var outcome = succeeded ? "Succeeded" : "Failed";
        if (activity is not null)
        {
            activity.SetTag("workflow.outcome", outcome);
            if (!succeeded)
            {
                if (exception is not null)
                    activity.SetTag("error.type", exception.GetType().FullName);
                activity.SetStatus(ActivityStatusCode.Error, exception?.GetType().Name ?? outcome);
            }
        }

        var needDuration = WorkflowCommandDuration.Enabled;
        var needCount = WorkflowCommands.Enabled;
        if (!needDuration && !needCount)
            return;

        var tags = new TagList
        {
            { "workflow.command", commandName },
            { "workflow.outcome", outcome },
        };
        if (needDuration)
            WorkflowCommandDuration.Record(Math.Max(0, elapsedMs), tags);
        if (needCount)
            WorkflowCommands.Add(1, tags);
    }

    /// <summary>启动工作流节点执行 Span。</summary>
    public static Activity? StartWorkflowNodeActivity(string nodeType, string nodeId)
    {
        var activity = ActivitySource.StartActivity("tenon.workflow.node", ActivityKind.Internal);
        if (activity is not null)
        {
            activity.SetTag("workflow.node_type", nodeType);
            activity.SetTag("workflow.node_id", nodeId);
        }
        return activity;
    }

    /// <summary>记录工作流节点执行耗时与结果计数。</summary>
    public static void RecordWorkflowNode(
        string nodeType,
        string outcome,
        double elapsedMs,
        Activity? activity = null,
        Exception? exception = null)
    {
        if (activity is not null)
        {
            activity.SetTag("workflow.outcome", outcome);
            if (exception is not null ||
                outcome.EndsWith("Failure", StringComparison.Ordinal) ||
                outcome is "Failed" or "Exception" or "Quarantined")
            {
                if (exception is not null)
                    activity.SetTag("error.type", exception.GetType().FullName);
                activity.SetStatus(ActivityStatusCode.Error, exception?.GetType().Name ?? outcome);
            }
        }

        var needDuration = WorkflowNodeDuration.Enabled;
        var needCount = WorkflowNodeExecutions.Enabled;
        if (!needDuration && !needCount)
            return;

        var tags = new TagList
        {
            { "workflow.node_type", nodeType },
            { "workflow.outcome", outcome },
        };
        if (needDuration)
            WorkflowNodeDuration.Record(Math.Max(0, elapsedMs), tags);
        if (needCount)
            WorkflowNodeExecutions.Add(1, tags);
    }

    /// <summary>启动第三方集成出站调用 Span。</summary>
    public static Activity? StartIntegrationOutboundActivity(string target, string httpMethod)
    {
        var activity = ActivitySource.StartActivity("tenon.integration.outbound", ActivityKind.Client);
        if (activity is not null)
        {
            activity.SetTag("integration.target", target);
            activity.SetTag("http.method", httpMethod);
        }
        return activity;
    }

    /// <summary>记录第三方集成出站调用耗时与结果计数。</summary>
    public static void RecordIntegrationOutbound(
        string target,
        string httpMethod,
        string outcome,
        int? statusCode,
        double elapsedMs,
        Activity? activity = null,
        string? errorDescription = null)
    {
        if (activity is not null)
        {
            activity.SetTag("integration.outcome", outcome);
            if (statusCode.HasValue)
                activity.SetTag("http.status_code", statusCode.Value);
            // Accepted(如 HTTP 202)属于异步受理正常态，不应被标记为 Error
            if (!string.Equals(outcome, "Succeeded", StringComparison.Ordinal) &&
                !string.Equals(outcome, "Accepted", StringComparison.Ordinal))
            {
                activity.SetStatus(ActivityStatusCode.Error, errorDescription ?? outcome);
            }
        }

        var needDuration = IntegrationOutboundDuration.Enabled;
        var needCount = IntegrationOutboundCalls.Enabled;
        if (!needDuration && !needCount)
            return;

        var tags = new TagList
        {
            { "integration.target", target },
            { "http.method", httpMethod },
            { "integration.outcome", outcome },
            { "http.status_code", statusCode ?? 0 },
        };
        if (needDuration)
            IntegrationOutboundDuration.Record(Math.Max(0, elapsedMs), tags);
        if (needCount)
            IntegrationOutboundCalls.Add(1, tags);
    }
}
