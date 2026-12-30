using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.Integration;
using TenonAdmin.Observability.OpenTelemetry;
using TenonAdmin.Samples.MockPartner;
using TenonAdmin.Services;
using TenonAdmin.Workflow;

namespace TenonAdmin.Tests;

/// <summary>
/// <see cref="TenonDiagnostics"/> 原生埋点与 <see cref="OpenTelemetrySetup"/> 卫星包测试：
/// 覆盖零配置关闭态、选项 fail-fast 校验、OTLP 端点规整、SQL 慢查询/错误不泄露参数、
/// 定时任务/工作流/集成出站链路与指标导出，以及资源与自定义 Source/Meter 扩展。
/// </summary>
public class ObservabilityTests
{
    [Fact]
    public void 未开启或缺失配置节时_保持空操作不注册Provider()
    {
        var emptyConfig = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTenonAdminOpenTelemetry(emptyConfig);

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(TracerProvider));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(MeterProvider));

        var disabledConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TenonAdmin:Observability:Enabled"] = "false",
                ["TenonAdmin:Observability:OtlpEndpoint"] = "not-a-uri",
            })
            .Build();
        services.AddTenonAdminOpenTelemetry(disabledConfig);

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(TracerProvider));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(MeterProvider));
    }

    [Theory]
    [InlineData("", "Grpc", 1.0, "")]
    [InlineData("svc", "UnknownProto", 1.0, "")]
    [InlineData("svc", "Grpc", -0.1, "")]
    [InlineData("svc", "Grpc", 1.1, "")]
    [InlineData("svc", "Grpc", double.NaN, "")]
    [InlineData("svc", "Grpc", 1.0, "ftp://127.0.0.1:4317")]
    [InlineData("svc", "Grpc", 1.0, "/relative-path")]
    public void 非法配置在装配阶段_FailFast抛出InvalidOperationException(
        string serviceName, string protocol, double samplingRatio, string endpoint)
    {
        var services = new ServiceCollection();
        Assert.Throws<InvalidOperationException>(() =>
            services.AddTenonAdminOpenTelemetry(o =>
            {
                o.ServiceName = serviceName;
                o.OtlpProtocol = protocol;
                o.TraceSamplingRatio = samplingRatio;
                o.OtlpEndpoint = string.IsNullOrEmpty(endpoint) ? null : endpoint;
            }));
    }

    [Fact]
    public void ResolveOtlpEndpoint_Grpc原样返回且HttpProtobuf按需拼接信号后缀不重复()
    {
        var grpc = new OpenTelemetryOptions
        {
            OtlpProtocol = "Grpc",
            OtlpEndpoint = "http://127.0.0.1:4317",
        };
        Assert.Equal("http://127.0.0.1:4317/", grpc.ResolveOtlpEndpoint("v1/traces")!.ToString());

        var httpBase = new OpenTelemetryOptions
        {
            OtlpProtocol = "HttpProtobuf",
            OtlpEndpoint = "http://127.0.0.1:4318",
        };
        Assert.Equal("http://127.0.0.1:4318/v1/traces", httpBase.ResolveOtlpEndpoint("v1/traces")!.ToString());
        Assert.Equal("http://127.0.0.1:4318/v1/metrics", httpBase.ResolveOtlpEndpoint("v1/metrics")!.ToString());

        var httpExplicit = new OpenTelemetryOptions
        {
            OtlpProtocol = "HttpProtobuf",
            OtlpEndpoint = "https://otel.example.com/ingest/v1/traces",
        };
        Assert.Equal("https://otel.example.com/ingest/v1/traces", httpExplicit.ResolveOtlpEndpoint("v1/traces")!.ToString());
        Assert.Equal("https://otel.example.com/ingest/v1/metrics", httpExplicit.ResolveOtlpEndpoint("v1/metrics")!.ToString());

        var httpMetricsExplicit = new OpenTelemetryOptions
        {
            OtlpProtocol = "HttpProtobuf",
            OtlpEndpoint = "https://otel.example.com/v1/metrics",
        };
        Assert.Equal("https://otel.example.com/v1/traces", httpMetricsExplicit.ResolveOtlpEndpoint("v1/traces")!.ToString());
        Assert.Equal("https://otel.example.com/v1/metrics", httpMetricsExplicit.ResolveOtlpEndpoint("v1/metrics")!.ToString());
    }

    [Theory]
    [InlineData("SELECT * FROM sys_user", "SELECT")]
    [InlineData("  -- comment\r\n /* block */ insert into sys_user values (1)", "INSERT")]
    [InlineData("/* only comment */", "OTHER")]
    [InlineData("SHOW TABLES", "OTHER")]
    [InlineData(null, "OTHER")]
    public void ParseSqlOperation_提取低基数关键字并归并未知语句(string? sql, string expected)
    {
        Assert.Equal(expected, TenonDiagnostics.ParseSqlOperation(sql));
    }

    [Fact]
    public void 真实SqlSugar执行_导出查询耗时与慢SQL与错误Span且不导出SqlStatement或参数明文()
    {
        var activities = new InMemoryTelemetryCollection<Activity>();
        var metrics = new InMemoryTelemetryCollection<Metric>();
        const string secretProbe = "SuperSecretSqlParam998877";
        const string uniqueDupSecret = "SecretDupEmail9988@example.com";
        var uniqueComment = $"otel_sql_probe_{Guid.NewGuid():N}";

        using var factory = new AdminAppFactory
        {
            Settings = new Dictionary<string, string?>
            {
                ["TenonAdmin:Database:SlowSqlMillis"] = "1",
            },
            Overrides = services =>
            {
                services.AddTenonAdminOpenTelemetry(
                    o =>
                    {
                        o.ServiceName = "tenon-test-sql";
                        o.EnableAspNetCoreInstrumentation = false;
                        o.EnableHttpClientInstrumentation = false;
                        o.EnableRuntimeInstrumentation = false;
                    },
                    tracing => tracing.AddInMemoryExporter(activities),
                    metering => metering.AddInMemoryExporter(metrics));
            },
        };

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var tracerProvider = factory.Services.GetRequiredService<TracerProvider>();
        var meterProvider = factory.Services.GetRequiredService<MeterProvider>();

        var originalOnExecuting = db.CurrentConnectionConfig.AopEvents.OnLogExecuting;
        db.Aop.OnLogExecuting = (sql, pars) =>
        {
            originalOnExecuting?.Invoke(sql, pars);
            if (sql.Contains(uniqueComment, StringComparison.Ordinal))
                Thread.Sleep(25);
        };

        var expectedDbSystem = db.CurrentConnectionConfig.DbType.ToString().ToLowerInvariant();
        ActivityTraceId probeTraceId;
        using (var parent = TenonDiagnostics.ActivitySource.StartActivity("otel-sql-test"))
        {
            Assert.NotNull(parent);
            probeTraceId = parent!.TraceId;

            // 1. 正常查询但触发慢 SQL 阈值（含字面量与参数，均不得导出到 Span）
            db.Ado.GetInt($"SELECT COUNT(1) AS {uniqueComment} FROM sys_user WHERE Account = @acc",
                new SugarParameter("@acc", secretProbe));

            // 2. 失败 SQL（含字面量与参数，均不得导出到 Span）
            Assert.ThrowsAny<Exception>(() =>
                db.Ado.ExecuteCommand($"SELECT 1 FROM missing_{uniqueComment} WHERE Account = @acc",
                    new SugarParameter("@acc", secretProbe)));
        }

        ActivityTraceId driverErrTraceId;
        using (var mockParent = TenonDiagnostics.ActivitySource.StartActivity("otel-sql-driver-err-test"))
        {
            Assert.NotNull(mockParent);
            driverErrTraceId = mockParent!.TraceId;

            // 3. 模拟唯一键冲突类驱动异常与非参数化 SQL（与真实连接 TraceId 隔离，避免 MySQL 矩阵腿冲突）
            TenonDiagnostics.RecordSqlError(
                "tenonadmin",
                "mysql",
                $"INSERT INTO tbl_{uniqueComment}_dup(Email) VALUES ('{uniqueDupSecret}')",
                new InvalidOperationException($"Duplicate entry '{uniqueDupSecret}' for key 'uk_email'"));
        }

        tracerProvider.ForceFlush();
        meterProvider.ForceFlush();

        var traceSpans = activities.Where(a => a.TraceId == probeTraceId).ToList();

        var slowSpan = Assert.Single(traceSpans, a => a.OperationName == "tenon.db.slow_query");
        Assert.Equal(expectedDbSystem, slowSpan.GetTagItem("db.system")?.ToString());
        Assert.Equal("SELECT", slowSpan.GetTagItem("db.operation")?.ToString());
        Assert.Null(slowSpan.GetTagItem("db.statement"));

        var dbErrorSpan = Assert.Single(traceSpans, a =>
            a.OperationName == "tenon.db.error" &&
            a.GetTagItem("db.system")?.ToString() == expectedDbSystem);
        Assert.Equal(ActivityStatusCode.Error, dbErrorSpan.Status);
        Assert.Equal("SELECT", dbErrorSpan.GetTagItem("db.operation")?.ToString());
        Assert.Null(dbErrorSpan.GetTagItem("db.statement"));
        Assert.NotNull(dbErrorSpan.GetTagItem("error.type"));

        var driverErrSpans = activities.Where(a => a.TraceId == driverErrTraceId).ToList();
        var mysqlErrorSpan = Assert.Single(driverErrSpans, a => a.OperationName == "tenon.db.error");
        Assert.Equal(nameof(InvalidOperationException), mysqlErrorSpan.StatusDescription);
        Assert.Equal("mysql", mysqlErrorSpan.GetTagItem("db.system")?.ToString());
        Assert.Equal("INSERT", mysqlErrorSpan.GetTagItem("db.operation")?.ToString());
        Assert.Null(mysqlErrorSpan.GetTagItem("db.statement"));

        Assert.All(traceSpans.Concat(driverErrSpans), span =>
        {
            Assert.Null(span.GetTagItem("db.statement"));
            Assert.DoesNotContain(secretProbe, span.StatusDescription ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain(uniqueDupSecret, span.StatusDescription ?? string.Empty, StringComparison.Ordinal);
            foreach (var tag in span.TagObjects)
            {
                var value = tag.Value?.ToString() ?? string.Empty;
                Assert.DoesNotContain(secretProbe, value, StringComparison.Ordinal);
                Assert.DoesNotContain(uniqueDupSecret, value, StringComparison.Ordinal);
            }
        });

        Assert.Contains(metrics, m => m.Name == "tenon.db.query.duration");
        Assert.Contains(metrics, m => m.Name == "tenon.db.slow_queries");
        Assert.Contains(metrics, m => m.Name == "tenon.db.errors");
    }

    [Fact]
    public async Task 定时任务执行_导出JobActivity与耗时结果指标()
    {
        var activities = new InMemoryTelemetryCollection<Activity>();
        var metrics = new InMemoryTelemetryCollection<Metric>();
        var jobCode = $"otel-job-{Guid.NewGuid():N}";
        var dbFile = Path.Combine(Path.GetTempPath(), $"tenon-{jobCode}.db");
        var clock = new MutableTime(new DateTimeOffset(2026, 12, 8, 5, 0, 0, TimeSpan.Zero));

        try
        {
            await using var host = new JobEngineHost(jobCode, dbFile, "otel-node", clock, configure: services =>
            {
                services.TryAddEnumerable(ServiceDescriptor.Scoped<IAdminJob, ProbeSuccessJob>());
                services.AddTenonAdminOpenTelemetry(
                    o =>
                    {
                        o.ServiceName = "tenon-test-job";
                        o.EnableAspNetCoreInstrumentation = false;
                        o.EnableHttpClientInstrumentation = false;
                        o.EnableRuntimeInstrumentation = false;
                    },
                    tracing => tracing.AddInMemoryExporter(activities),
                    metering => metering.AddInMemoryExporter(metrics));
            });
            host.InitTables();
            var tracerProvider = host.Sp.GetRequiredService<TracerProvider>();
            var meterProvider = host.Sp.GetRequiredService<MeterProvider>();

            var job = await host.InsertJobAsync(typeof(ProbeSuccessJob).FullName!, j => j.Code = jobCode);
            await host.Executor.FireAndTrack(job, host.Now, JobFireMode.Manual);

            tracerProvider.ForceFlush();
            meterProvider.ForceFlush();

            var jobSpan = Assert.Single(activities, a =>
                a.OperationName == "tenon.job.execute" &&
                Equals(a.GetTagItem("job.code")?.ToString(), jobCode));
            Assert.Equal("Success", jobSpan.GetTagItem("job.outcome")?.ToString());
            Assert.Equal("Manual", jobSpan.GetTagItem("job.fire_mode")?.ToString());

            var execMetric = Assert.Single(metrics, m => m.Name == "tenon.job.executions");
            Assert.True(HasMetricTag(execMetric, "job.code", jobCode));
            Assert.Contains(metrics, m => m.Name == "tenon.job.duration");
        }
        finally
        {
            try { File.Delete(dbFile); } catch { /* 清理临时 SQLite 库 */ }
        }
    }

    [Fact]
    public async Task 工作流与集成出站埋点_导出Activity与Metrics()
    {
        var activities = new InMemoryTelemetryCollection<Activity>();
        var metrics = new InMemoryTelemetryCollection<Metric>();
        var targetName = $"otel-target-{Guid.NewGuid():N}";
        var cmdName = $"ProbeCmd_{Guid.NewGuid():N}";
        var nodeType = $"probe.node.{Guid.NewGuid():N}";

        await using var partner = new MockPartnerServerHost();
        await partner.StartAsync();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTenonAdminOpenTelemetry(
            o =>
            {
                o.ServiceName = "tenon-test-integration";
                o.DeploymentEnvironment = "test";
                o.EnableAspNetCoreInstrumentation = false;
                o.EnableHttpClientInstrumentation = false;
                o.EnableRuntimeInstrumentation = false;
            },
            tracing => tracing.AddInMemoryExporter(activities),
            metering => metering.AddInMemoryExporter(metrics));

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"TenonAdmin:Integration:Outbound:Targets:{targetName}:BaseUrl"] = partner.BaseUrl,
                [$"TenonAdmin:Integration:Outbound:Targets:{targetName}:TrustedCidrs:0"] = "127.0.0.1/32",
                [$"TenonAdmin:Integration:Outbound:Targets:{targetName}:Auth:Type"] = "Bearer",
                [$"TenonAdmin:Integration:Outbound:Targets:{targetName}:Secret"] = MockPartnerServerHost.Token,
            })
            .Build();
        services.AddTenonAdminIntegration(config);
        services.AddSingleton<IOutboundLogService, NoopOutboundLogService>();

        await using var sp = services.BuildServiceProvider();
        var tracerProvider = sp.GetRequiredService<TracerProvider>();
        var meterProvider = sp.GetRequiredService<MeterProvider>();
        var invoker = sp.GetRequiredService<IOutboundHttpInvoker>();
        var response = await invoker.SendAsync(new OutboundRequest
        {
            Target = targetName,
            Operation = "Ping",
            Method = HttpMethod.Get,
            Path = "partners/acme",
        });
        Assert.Equal(OutboundOutcome.Succeeded, response.Outcome);

        // HTTP 202 Accepted 属于正常异步受理，Span 不得被标记为 Error
        var acceptedResp = await invoker.SendAsync(new OutboundRequest
        {
            Target = targetName,
            Operation = "AcceptedAsync",
            Method = HttpMethod.Get,
            Path = "status/202",
        });
        Assert.Equal(OutboundOutcome.Accepted, acceptedResp.Outcome);

        // 同时验证工作流命令与节点仪表盘埋点导出
        using (var wfCmd = TenonDiagnostics.StartWorkflowCommandActivity(cmdName))
        {
            TenonDiagnostics.RecordWorkflowCommand(cmdName, 12.5, succeeded: true, wfCmd);
        }
        using (var wfNode = TenonDiagnostics.StartWorkflowNodeActivity(nodeType, "node_1"))
        {
            TenonDiagnostics.RecordWorkflowNode(nodeType, "Succeeded", 8.2, wfNode);
        }

        sp.GetRequiredService<TracerProvider>().ForceFlush();
        sp.GetRequiredService<MeterProvider>().ForceFlush();

        var okSpan = Assert.Single(activities, a =>
            a.OperationName == "tenon.integration.outbound" &&
            Equals(a.GetTagItem("integration.target")?.ToString(), targetName) &&
            Equals(a.GetTagItem("integration.outcome")?.ToString(), "Succeeded"));
        Assert.Equal(200, Convert.ToInt32(okSpan.GetTagItem("http.status_code")));
        Assert.NotEqual(ActivityStatusCode.Error, okSpan.Status);

        var acceptedSpan = Assert.Single(activities, a =>
            a.OperationName == "tenon.integration.outbound" &&
            Equals(a.GetTagItem("integration.target")?.ToString(), targetName) &&
            Equals(a.GetTagItem("integration.outcome")?.ToString(), "Accepted"));
        Assert.Equal(202, Convert.ToInt32(acceptedSpan.GetTagItem("http.status_code")));
        Assert.NotEqual(ActivityStatusCode.Error, acceptedSpan.Status);

        Assert.Single(activities, a =>
            a.OperationName == "tenon.workflow.command" &&
            Equals(a.GetTagItem("workflow.command")?.ToString(), cmdName));
        Assert.Single(activities, a =>
            a.OperationName == "tenon.workflow.node" &&
            Equals(a.GetTagItem("workflow.node_type")?.ToString(), nodeType));

        Assert.True(HasMetricTag(Assert.Single(metrics, m => m.Name == "tenon.integration.outbound.calls"), "integration.target", targetName));
        Assert.True(HasMetricTag(Assert.Single(metrics, m => m.Name == "tenon.workflow.commands"), "workflow.command", cmdName));
        Assert.True(HasMetricTag(Assert.Single(metrics, m => m.Name == "tenon.workflow.node.executions"), "workflow.node_type", nodeType));
    }

    [Fact]
    public async Task 自定义Source_Meter_ResourceEnricher与ExcludePaths均可生效()
    {
        var customSourceName = $"Tenon.Custom.{Guid.NewGuid():N}";
        var customMeterName = $"Tenon.CustomMeter.{Guid.NewGuid():N}";
        using var customSource = new ActivitySource(customSourceName);
        using var customMeter = new Meter(customMeterName);
        var customCounter = customMeter.CreateCounter<long>("custom.probe.count");

        var activities = new InMemoryTelemetryCollection<Activity>();
        var metrics = new InMemoryTelemetryCollection<Metric>();
        TracerProvider? capturedTracer = null;

        await using var factory = new AdminAppFactory
        {
            Overrides = services =>
            {
                services.TryAddEnumerable(ServiceDescriptor.Singleton<IOpenTelemetryResourceEnricher, TestResourceEnricher>());
                services.AddTenonAdminOpenTelemetry(
                    o =>
                    {
                        o.ServiceName = "tenon-custom-host";
                        o.DeploymentEnvironment = "staging";
                        o.AdditionalSources.Add(customSourceName);
                        o.AdditionalMeters.Add(customMeterName);
                        o.EnableHttpClientInstrumentation = false;
                        o.EnableRuntimeInstrumentation = false;
                    },
                    tracing => tracing.AddInMemoryExporter(activities),
                    metering => metering.AddInMemoryExporter(metrics));
            },
        };

        var client = factory.CreateClient();
        capturedTracer = factory.Services.GetRequiredService<TracerProvider>();
        var meterProvider = factory.Services.GetRequiredService<MeterProvider>();

        using (var a = customSource.StartActivity("custom-op"))
        {
            Assert.NotNull(a);
        }
        customCounter.Add(1);

        var health = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        capturedTracer.ForceFlush();
        meterProvider.ForceFlush();

        Assert.Single(activities, a => a.OperationName == "custom-op");
        Assert.DoesNotContain(activities, a =>
            (a.GetTagItem("url.path")?.ToString()?.Equals("/health", StringComparison.OrdinalIgnoreCase) ?? false));
        Assert.Contains(metrics, m => m.Name == "custom.probe.count");

        // 核对 ResourceEnricher 与 DeploymentEnvironment 已写入 TracerProvider Resource
        var resource = capturedTracer.GetResource();
        var attrs = resource.Attributes.ToDictionary(kv => kv.Key, kv => kv.Value);
        Assert.Equal("tenon-custom-host", attrs["service.name"]);
        Assert.Equal("staging", attrs["deployment.environment"]);
        Assert.Equal("cn-east-1", attrs["cloud.region"]);
    }

    [Fact]
    public async Task InMemoryTelemetryCollection_并发写入与遍历不抛集合修改异常()
    {
        var collection = new InMemoryTelemetryCollection<int>();
        var writer = Task.Run(() =>
        {
            for (var i = 0; i < 10_000; i++)
                collection.Add(i);
        });

        for (var round = 0; round < 200; round++)
        {
            _ = collection.Count(x => x >= 0);
        }

        await writer;
        Assert.Equal(10_000, collection.Count);
    }

    private static bool HasMetricTag(Metric metric, string key, string expectedValue)
    {
        foreach (ref readonly var point in metric.GetMetricPoints())
        {
            foreach (var tag in point.Tags)
            {
                if (tag.Key == key && Equals(tag.Value?.ToString(), expectedValue))
                    return true;
            }
        }
        return false;
    }

    private sealed class ProbeSuccessJob : IAdminJob
    {
        public Task ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken)
        {
            context.Log?.Invoke("probe ok");
            return Task.CompletedTask;
        }
    }

    private sealed class NoopOutboundLogService : IOutboundLogService
    {
        public Task RecordAsync(OutboundLogEntry entry, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<PagedList<OutboundLogView>> PageAsync(OutboundLogPageInput input, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PagedList<OutboundLogView>
            {
                Current = input.Current,
                Size = input.Size,
                Total = 0,
                Items = [],
            });
        public Task<int> PurgeBeforeAsync(DateTime cutoffUtc, CancellationToken cancellationToken = default) => Task.FromResult(0);
    }

    private sealed class TestResourceEnricher : IOpenTelemetryResourceEnricher
    {
        public void Enrich(IDictionary<string, object> attributes) => attributes["cloud.region"] = "cn-east-1";
    }

    private sealed class MockPartnerServerHost : IAsyncDisposable
    {
        public const string Token = "partner-secret";
        private WebApplication? _app;
        public string BaseUrl { get; private set; } = "";

        public async Task StartAsync()
        {
            _app = MockPartnerServer.Build(options: new MockPartnerOptions { Token = Token }, url: "http://127.0.0.1:0");
            await _app.StartAsync();
            var address = _app.Urls.First();
            BaseUrl = address.TrimEnd('/') + "/api/";
        }

        public async ValueTask DisposeAsync()
        {
            if (_app is not null)
                await _app.DisposeAsync();
        }
    }
}
