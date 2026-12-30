using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenTelemetry.Trace;
using TenonAdmin.Alerting.Webhook;
using TenonAdmin.Core;
using TenonAdmin.Integration;
using TenonAdmin.Observability.OpenTelemetry;
using TenonAdmin.Services;

namespace TenonAdmin.Tests;

/// <summary>
/// 通用告警契约 <see cref="IAlertSink"/> 与群机器人 Webhook 卫星包（企业微信 / 钉钉 / 飞书）单测与端到端联动测试。
/// 使用假 <see cref="HttpMessageHandler"/> 与 <see cref="JobEngineHost"/> / <see cref="DeliveryAlertPublisher"/>（不触网）。
/// </summary>
public class WebhookAlertingTests
{
    private sealed class SeqHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _steps = new();
        public List<RecordedRequest> Requests { get; } = [];

        public sealed record RecordedRequest(Uri? RequestUri, string? Body);

        public void Enqueue(HttpStatusCode status, string json) =>
            _steps.Enqueue((_, _) => Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            }));

        public void EnqueueThrow(Exception ex) =>
            _steps.Enqueue((_, _) => throw ex);

        public void EnqueueOnCancel() =>
            _steps.Enqueue(async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            });

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new RecordedRequest(request.RequestUri, body));

            if (_steps.Count == 0)
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);

            return await _steps.Dequeue()(request, cancellationToken);
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class AlwaysFailJob : IAdminJob
    {
        public Task ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken)
            => throw new InvalidOperationException("simulated panic error");
    }

    private sealed class CapturingCoreAlertSink(bool fail = false) : IAlertSink
    {
        public List<AlertMessage> Messages { get; } = [];

        public Task SendAsync(AlertMessage message, CancellationToken cancellationToken = default)
        {
            Messages.Add(message);
            if (fail) throw new InvalidOperationException("sink failure");
            return Task.CompletedTask;
        }
    }

    private static AlertMessage SampleAlert(
        string category = "job.panic",
        AlertSeverity severity = AlertSeverity.Critical,
        string title = "定时任务连续失败",
        string body = "执行连续失败 3 次") =>
        new(category, title, body, severity, "billing-sync");

    [Fact]
    public void SignatureHelper_matches_dingtalk_and_feishu_exact_hmac_vectors()
    {
        var now = DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_123_456);

        // 钉钉：timestamp(ms) + "\n" + secret，以 secret 为 HMAC key；支持既有 ? 与无 ? 的 URL 拼接
        var dtSecret = "SEC_test_secret";
        var dtExpectedMac = Convert.ToBase64String(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(dtSecret),
            Encoding.UTF8.GetBytes("1700000123456\nSEC_test_secret")));
        var dtExpectedSign = Uri.EscapeDataString(dtExpectedMac);

        var signedWithQuery = WebhookSignatureHelper.BuildDingTalkSignedUrl(
            "https://oapi.dingtalk.com/robot/send?access_token=abc", dtSecret, now);
        Assert.Equal(
            $"https://oapi.dingtalk.com/robot/send?access_token=abc&timestamp=1700000123456&sign={dtExpectedSign}",
            signedWithQuery);

        var signedWithoutQuery = WebhookSignatureHelper.BuildDingTalkSignedUrl(
            "https://oapi.dingtalk.com/robot/send", dtSecret, now);
        Assert.Equal(
            $"https://oapi.dingtalk.com/robot/send?timestamp=1700000123456&sign={dtExpectedSign}",
            signedWithoutQuery);

        // 飞书：秒级 timestamp + "\n" + secret 作为 HMAC key，对空字节数组计算签名
        var fsSecret = "fs_sign_key";
        var (fsTs, fsSign) = WebhookSignatureHelper.ComputeFeishuSignature(fsSecret, now);
        Assert.Equal("1700000123", fsTs);
        var fsExpected = Convert.ToBase64String(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes("1700000123\nfs_sign_key"),
            ReadOnlySpan<byte>.Empty));
        Assert.Equal(fsExpected, fsSign);
    }

    [Fact]
    public async Task Sink_formats_and_dispatches_wecom_dingtalk_and_feishu_with_utf8_truncation()
    {
        var now = new DateTimeOffset(2026, 12, 8, 6, 0, 0, TimeSpan.Zero);
        var handler = new SeqHandler();
        handler.Enqueue(HttpStatusCode.OK, """{"errcode":0,"errmsg":"ok"}""");
        handler.Enqueue(HttpStatusCode.OK, """{"errcode":0,"errmsg":"ok"}""");
        handler.Enqueue(HttpStatusCode.OK, """{"StatusCode":0,"StatusMessage":"success"}""");

        var longChineseBody = new string('警', 1200); // 1200 汉字 = 3600 UTF-8 bytes
        var options = new WebhookAlertOptions
        {
            Enabled = true,
            MaxContentLength = 2500,
            Channels =
            [
                new WebhookChannelOptions
                {
                    Name = "wecom-ops",
                    Provider = WebhookProvider.WeCom,
                    WebhookUrl = "https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=wc1",
                    AtAll = true,
                    MentionedMobiles = ["13800138000", "13800138000"],
                },
                new WebhookChannelOptions
                {
                    Name = "dt-ops",
                    Provider = WebhookProvider.DingTalk,
                    WebhookUrl = "https://oapi.dingtalk.com/robot/send?access_token=dt1",
                    Secret = "SEC_ding",
                    KeywordPrefix = "[告警]",
                    AtAll = true,
                    MentionedMobiles = ["13900139000"],
                },
                new WebhookChannelOptions
                {
                    Name = "fs-ops",
                    Provider = WebhookProvider.Feishu,
                    WebhookUrl = "https://open.feishu.cn/open-apis/bot/v2/hook/fs1",
                    Secret = "feishu_sec",
                    KeywordPrefix = "[Tenon]",
                },
            ],
        };

        var sink = new WebhookAlertSink(
            options,
            new HttpClient(handler),
            new FixedTimeProvider(now),
            NullLogger<WebhookAlertSink>.Instance);

        await sink.SendAsync(SampleAlert(body: longChineseBody));

        Assert.Equal(3, handler.Requests.Count);

        // 1. WeCom 校验（含 UTF-8 2048 字节截断 + @all + 手机号去重）
        Assert.Equal("https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=wc1", handler.Requests[0].RequestUri!.ToString());
        using (var doc = JsonDocument.Parse(handler.Requests[0].Body!))
        {
            var root = doc.RootElement;
            Assert.Equal("text", root.GetProperty("msgtype").GetString());
            var textObj = root.GetProperty("text");
            var content = textObj.GetProperty("content").GetString()!;
            Assert.True(Encoding.UTF8.GetByteCount(content) <= 2048);
            Assert.EndsWith("...", content, StringComparison.Ordinal);
            Assert.Equal("@all", textObj.GetProperty("mentioned_list")[0].GetString());
            Assert.Single(textObj.GetProperty("mentioned_mobile_list").EnumerateArray());
            Assert.Equal("13800138000", textObj.GetProperty("mentioned_mobile_list")[0].GetString());
        }

        // 2. DingTalk 校验（URL 含 timestamp & sign + 关键词 + at）
        var dtUri = handler.Requests[1].RequestUri!.ToString();
        Assert.Contains($"timestamp={now.ToUnixTimeMilliseconds()}", dtUri, StringComparison.Ordinal);
        Assert.Contains("&sign=", dtUri, StringComparison.Ordinal);
        using (var doc = JsonDocument.Parse(handler.Requests[1].Body!))
        {
            var root = doc.RootElement;
            Assert.Equal("text", root.GetProperty("msgtype").GetString());
            Assert.StartsWith("[告警] [Critical]", root.GetProperty("text").GetProperty("content").GetString(), StringComparison.Ordinal);
            var at = root.GetProperty("at");
            Assert.True(at.GetProperty("isAtAll").GetBoolean());
            Assert.Equal("13900139000", at.GetProperty("atMobiles")[0].GetString());
        }

        // 3. Feishu 校验（支持 StatusCode=0 响应，请求体带 timestamp & sign）
        Assert.Equal("https://open.feishu.cn/open-apis/bot/v2/hook/fs1", handler.Requests[2].RequestUri!.ToString());
        var expectedFs = WebhookSignatureHelper.ComputeFeishuSignature("feishu_sec", now);
        using (var doc = JsonDocument.Parse(handler.Requests[2].Body!))
        {
            var root = doc.RootElement;
            Assert.Equal("text", root.GetProperty("msg_type").GetString());
            Assert.Equal(expectedFs.Timestamp, root.GetProperty("timestamp").GetString());
            Assert.Equal(expectedFs.Sign, root.GetProperty("sign").GetString());
            Assert.StartsWith("[Tenon] [Critical]", root.GetProperty("content").GetProperty("text").GetString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Sink_filters_by_enabled_severity_and_category_patterns()
    {
        var handler = new SeqHandler();
        handler.Enqueue(HttpStatusCode.OK, """{"code":0,"msg":"success"}""");

        var options = new WebhookAlertOptions
        {
            Enabled = true,
            Channels =
            [
                new WebhookChannelOptions
                {
                    Name = "disabled",
                    Enabled = false,
                    Provider = WebhookProvider.WeCom,
                    WebhookUrl = "https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=off",
                },
                new WebhookChannelOptions
                {
                    Name = "critical-only",
                    Provider = WebhookProvider.WeCom,
                    WebhookUrl = "https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=crit",
                    MinSeverity = AlertSeverity.Critical,
                },
                new WebhookChannelOptions
                {
                    Name = "job-prefix",
                    Provider = WebhookProvider.Feishu,
                    WebhookUrl = "https://open.feishu.cn/open-apis/bot/v2/hook/job",
                    MinSeverity = AlertSeverity.Warning,
                    Categories = ["job.*"],
                },
            ],
        };

        var sink = new WebhookAlertSink(
            options,
            new HttpClient(handler),
            TimeProvider.System,
            NullLogger<WebhookAlertSink>.Instance);

        await sink.SendAsync(SampleAlert(category: "job.panic", severity: AlertSeverity.Error));
        await sink.SendAsync(SampleAlert(category: "integration.delivery", severity: AlertSeverity.Error));

        var req = Assert.Single(handler.Requests);
        Assert.Equal("https://open.feishu.cn/open-apis/bot/v2/hook/job", req.RequestUri!.ToString());
    }

    [Fact]
    public async Task Sink_isolates_channel_failures_and_propagates_caller_cancellation()
    {
        var handler = new SeqHandler();
        handler.Enqueue(HttpStatusCode.InternalServerError, """{"errcode":500}""");
        handler.Enqueue(HttpStatusCode.OK, """{"errcode":310000,"errmsg":"sign fail"}""");
        handler.EnqueueThrow(new HttpRequestException("dns failed"));
        handler.Enqueue(HttpStatusCode.OK, """{"code":0}""");

        var options = new WebhookAlertOptions
        {
            Enabled = true,
            Channels =
            [
                new WebhookChannelOptions { Name = "c1", Provider = WebhookProvider.WeCom, WebhookUrl = "https://example.invalid/1" },
                new WebhookChannelOptions { Name = "c2", Provider = WebhookProvider.DingTalk, WebhookUrl = "https://example.invalid/2" },
                new WebhookChannelOptions { Name = "c3", Provider = WebhookProvider.Feishu, WebhookUrl = "https://example.invalid/3" },
                new WebhookChannelOptions { Name = "c4", Provider = WebhookProvider.Feishu, WebhookUrl = "https://example.invalid/4" },
            ],
        };

        var sink = new WebhookAlertSink(options, new HttpClient(handler), TimeProvider.System, NullLogger<WebhookAlertSink>.Instance);
        await sink.SendAsync(SampleAlert());
        Assert.Equal(4, handler.Requests.Count);

        var cancelHandler = new SeqHandler();
        cancelHandler.EnqueueOnCancel();
        var cancelSink = new WebhookAlertSink(
            new WebhookAlertOptions
            {
                Enabled = true,
                Channels = [new WebhookChannelOptions { Provider = WebhookProvider.WeCom, WebhookUrl = "https://example.invalid/cancel" }],
            },
            new HttpClient(cancelHandler),
            TimeProvider.System,
            NullLogger<WebhookAlertSink>.Instance);

        using var cts = new CancellationTokenSource();
        var task = cancelSink.SendAsync(SampleAlert(), cts.Token);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public async Task JobExecutor_panic_reaches_alert_sinks_even_when_no_email_recipients_configured()
    {
        var id = $"job-alert-{Guid.NewGuid():N}";
        var dbFile = Path.Combine(Path.GetTempPath(), $"tenon-{id}.db");
        var clock = new MutableTime(new DateTimeOffset(2026, 12, 8, 7, 0, 0, TimeSpan.Zero));
        var sink1 = new CapturingCoreAlertSink(fail: true);
        var sink2 = new CapturingCoreAlertSink();

        var host = new JobEngineHost(id, dbFile, "node-a", clock, configure: services =>
        {
            services.AddSingleton<IAlertSink>(sink1);
            services.AddSingleton<IAlertSink>(sink2);
            services.TryAddEnumerable(ServiceDescriptor.Scoped<IAdminJob, AlwaysFailJob>());
        });

        try
        {
            host.InitTables();
            var job = await host.InsertJobAsync(typeof(AlwaysFailJob).FullName!, j =>
            {
                j.FailAlertThreshold = 2;
                j.AlertByNotice = false;
                j.AlertEmails = null; // 刻意不配邮件收件人，验证不因缺邮箱而早退短路 IAlertSink
            });

            await host.Executor.FireAndTrack(job, host.Now, JobFireMode.Schedule);
            Assert.Empty(sink2.Messages);

            await host.Executor.FireAndTrack(job, host.Now, JobFireMode.Schedule);
            var afterSecond = await host.ReadJobAsync(job.Id);
            Assert.Equal(JobStatus.Panic, afterSecond.Status);

            Assert.Single(sink1.Messages);
            var msg = Assert.Single(sink2.Messages);
            Assert.Equal("job.panic", msg.Category);
            Assert.Equal(AlertSeverity.Critical, msg.Severity);
            Assert.Equal(job.Code, msg.SourceKey);
            Assert.Contains("simulated panic error", msg.Body, StringComparison.Ordinal);

            // 第 3 次仍为 Panic：不得重复告警
            await host.Executor.FireAndTrack(job, host.Now, JobFireMode.Schedule);
            Assert.Single(sink2.Messages);
        }
        finally
        {
            await host.DisposeAsync();
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }

    [Fact]
    public async Task DeliveryAlertPublisher_bridges_to_IAlertSink_with_fault_isolation()
    {
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 12, 8, 8, 0, 0, TimeSpan.Zero));
        var brokenSink = new CapturingCoreAlertSink(fail: true);
        var goodSink = new CapturingCoreAlertSink();
        var bridge = new AlertSinkDeliveryBridge([brokenSink, goodSink], NullLogger<AlertSinkDeliveryBridge>.Instance);
        var publisher = new DeliveryAlertPublisher([bridge], clock, NullLogger<DeliveryAlertPublisher>.Instance);

        var row = new IntegrationDelivery
        {
            Id = 9001,
            DeliveryKey = "ord-2026-001",
            Adapter = "erp",
            Operation = "order.push",
            Status = DeliveryStatus.Failed,
            NextAttemptAtUtc = clock.GetUtcNow().UtcDateTime,
            DeadlineAtUtc = clock.GetUtcNow().UtcDateTime.AddHours(1),
        };
        var transition = DeliveryTransition.From(row) with
        {
            Status = DeliveryStatus.Exhausted,
            Reason = "max_attempts",
        };

        await publisher.PublishAsync(row, transition);

        Assert.Single(brokenSink.Messages);
        var msg = Assert.Single(goodSink.Messages);
        Assert.Equal("integration.delivery", msg.Category);
        Assert.Equal(AlertSeverity.Error, msg.Severity);
        Assert.Equal("ord-2026-001", msg.SourceKey);
        Assert.Contains("max_attempts", msg.Body, StringComparison.Ordinal);
        Assert.Equal("erp", msg.Metadata!["adapter"]);
    }

    [Fact]
    public void Setup_registers_conditionally_validates_bounds_and_is_idempotent()
    {
        // 1. Enabled=false 时为空操作，不注册 IAlertSink
        var disabledCfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TenonAdmin:Alerting:Webhook:Enabled"] = "false",
                ["TenonAdmin:Alerting:Webhook:Channels:0:WebhookUrl"] = "not-a-valid-url",
            })
            .Build();
        var sDisabled = new ServiceCollection();
        sDisabled.AddTenonAdminWebhookAlerting(disabledCfg);
        using (var sp = sDisabled.BuildServiceProvider())
        {
            Assert.Empty(sp.GetServices<IAlertSink>());
        }

        // 2. Enabled=true 且含非法 URL 或越界超时/长度时拒绝装配
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddTenonAdminWebhookAlerting(o =>
        {
            o.Enabled = true;
            o.TimeoutSeconds = 0;
            o.Channels.Add(new WebhookChannelOptions { WebhookUrl = "https://example.com/hook" });
        }));
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddTenonAdminWebhookAlerting(o =>
        {
            o.Enabled = true;
            o.MaxContentLength = 64;
            o.Channels.Add(new WebhookChannelOptions { WebhookUrl = "https://example.com/hook" });
        }));
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddTenonAdminWebhookAlerting(o =>
        {
            o.Enabled = true;
            o.Channels.Add(new WebhookChannelOptions { WebhookUrl = "javascript:alert(1)" });
        }));

        // 3. Enabled=true 且通道合法时注册单个 WebhookAlertSink（重复调用幂等）
        var enabledCfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TenonAdmin:Alerting:Webhook:Enabled"] = "true",
                ["TenonAdmin:Alerting:Webhook:TimeoutSeconds"] = "8",
                ["TenonAdmin:Alerting:Webhook:Channels:0:Provider"] = "Feishu",
                ["TenonAdmin:Alerting:Webhook:Channels:0:WebhookUrl"] = "https://open.feishu.cn/open-apis/bot/v2/hook/demo",
            })
            .Build();
        var sEnabled = new ServiceCollection();
        sEnabled.AddLogging();
        sEnabled.AddTenonAdminWebhookAlerting(enabledCfg);
        sEnabled.AddTenonAdminWebhookAlerting(enabledCfg);
        using var spEnabled = sEnabled.BuildServiceProvider();
        var registered = Assert.Single(spEnabled.GetServices<IAlertSink>());
        Assert.IsType<WebhookAlertSink>(registered);
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public ILogger CreateLogger(string categoryName) => new SinkLogger(categoryName, Lines);

        public void Dispose() { }

        private sealed class SinkLogger(string category, ConcurrentQueue<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                lines.Enqueue($"[{logLevel}] {category}: {formatter(state, exception)}");
            }
        }
    }

    [Fact]
    public async Task Di_configured_http_client_never_logs_webhook_token_or_secret_urls()
    {
        const string feishuSecretToken = "hook-secret-token-feishu-999";
        const string dingTalkAccessToken = "dt-access-token-888";
        const string dingTalkSignSecret = "SEC_super_secret_777";
        const string weComKey = "wecom-key-666";

        var loggerProvider = new CapturingLoggerProvider();
        var handler = new SeqHandler();
        handler.Enqueue(HttpStatusCode.OK, """{"code":0}""");
        handler.Enqueue(HttpStatusCode.OK, """{"errcode":0}""");
        handler.Enqueue(HttpStatusCode.InternalServerError, """{"errcode":93000}""");

        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(loggerProvider));
        services.AddTenonAdminWebhookAlerting(o =>
        {
            o.Enabled = true;
            o.Channels.Add(new WebhookChannelOptions
            {
                Name = "fs-di",
                Provider = WebhookProvider.Feishu,
                WebhookUrl = $"https://open.feishu.cn/open-apis/bot/v2/hook/{feishuSecretToken}",
            });
            o.Channels.Add(new WebhookChannelOptions
            {
                Name = "dt-di",
                Provider = WebhookProvider.DingTalk,
                WebhookUrl = $"https://oapi.dingtalk.com/robot/send?access_token={dingTalkAccessToken}",
                Secret = dingTalkSignSecret,
            });
            o.Channels.Add(new WebhookChannelOptions
            {
                Name = "wc-di-fail",
                Provider = WebhookProvider.WeCom,
                WebhookUrl = $"https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key={weComKey}",
            });
        });
        services.AddHttpClient(WebhookAlertSink.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => handler);

        await using var sp = services.BuildServiceProvider();
        var sink = sp.GetRequiredService<IAlertSink>();
        await sink.SendAsync(SampleAlert());

        Assert.Equal(3, handler.Requests.Count);
        var allLogs = string.Join("\n", loggerProvider.Lines);
        Assert.DoesNotContain(feishuSecretToken, allLogs, StringComparison.Ordinal);
        Assert.DoesNotContain(dingTalkAccessToken, allLogs, StringComparison.Ordinal);
        Assert.DoesNotContain(dingTalkSignSecret, allLogs, StringComparison.Ordinal);
        Assert.DoesNotContain(weComKey, allLogs, StringComparison.Ordinal);
        Assert.Contains("wc-di-fail", allLogs, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Di_configured_http_client_and_otel_never_export_webhook_secret_in_http_traces()
    {
        const string feishuToken = "SECRET-TRACE-PROBE-999";

        // 占用并立即关闭一个回环临时端口，触发真实连接失败路径（与 Codex 复现场景一致）
        using var sock = new TcpListener(IPAddress.Loopback, 0);
        sock.Start();
        var unusedPort = ((IPEndPoint)sock.LocalEndpoint).Port;
        sock.Stop();

        var webhookUrl = $"http://127.0.0.1:{unusedPort}/open-apis/bot/v2/hook/{feishuToken}";

        // 1. 直接挂载原生 System.Net.Http ActivityListener，验证 DI 默认 SocketsHttpHandler 不发射 HTTP Activity
        var rawHttpActivities = new ConcurrentQueue<Activity>();
        using var rawListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "System.Net.Http",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a =>
            {
                if (a.TagObjects.Any(t => t.Value?.ToString()?.Contains(feishuToken, StringComparison.Ordinal) == true))
                    rawHttpActivities.Enqueue(a);
            },
        };
        ActivitySource.AddActivityListener(rawListener);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTenonAdminWebhookAlerting(o =>
        {
            o.Enabled = true;
            o.TimeoutSeconds = 2;
            o.Channels.Add(new WebhookChannelOptions
            {
                Name = "fs-trace-di",
                Provider = WebhookProvider.Feishu,
                WebhookUrl = webhookUrl,
            });
        });

        await using (var sp = services.BuildServiceProvider())
        {
            var sink = sp.GetRequiredService<IAlertSink>();
            await sink.SendAsync(SampleAlert());
        }

        Assert.Empty(rawHttpActivities);

        // 2. 即使消费方用自定义 HttpClientHandler 覆写 PrimaryHandler 并启用 OpenTelemetry，FilterHttpRequestMessage 仍阻断敏感 span 导出
        var exportedActivities = new InMemoryTelemetryCollection<Activity>();
        var otelServices = new ServiceCollection();
        otelServices.AddLogging();
        otelServices.AddTenonAdminOpenTelemetry(
            o =>
            {
                o.Enabled = true;
                o.EnableAspNetCoreInstrumentation = false;
                o.EnableHttpClientInstrumentation = true;
                o.EnableMetrics = false;
            },
            configureTracing: t => t.AddInMemoryExporter(exportedActivities));
        otelServices.AddTenonAdminWebhookAlerting(o =>
        {
            o.Enabled = true;
            o.TimeoutSeconds = 2;
            o.Channels.Add(new WebhookChannelOptions
            {
                Name = "fs-trace-otel-fallback",
                Provider = WebhookProvider.Feishu,
                WebhookUrl = webhookUrl,
            });
        });
        otelServices.AddHttpClient(WebhookAlertSink.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler());

        await using (var sp = otelServices.BuildServiceProvider())
        {
            var tracerProvider = sp.GetRequiredService<TracerProvider>();
            var sink = sp.GetRequiredService<IAlertSink>();
            await sink.SendAsync(SampleAlert());
            tracerProvider.ForceFlush();
        }

        Assert.DoesNotContain(exportedActivities, a =>
            a.TagObjects.Any(t => t.Value?.ToString()?.Contains(feishuToken, StringComparison.Ordinal) == true));
    }
}
