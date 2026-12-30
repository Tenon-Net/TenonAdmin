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
using TenonAdmin.Core;
using TenonAdmin.Observability.OpenTelemetry;
using TenonAdmin.Services;
using TenonAdmin.Sms;

namespace TenonAdmin.Tests;

/// <summary>
/// 真实短信卫星包（<c>TenonAdmin.Sms</c>）单测与可替换性测试：覆盖阿里云 V3 / 腾讯云 TC3 签名向量、
/// 请求报文与用途模板解析、E.164 手机号规范化、异常/取消语义、配置校验、DI 接管顺序与日志/追踪零泄露。
/// </summary>
public class SmsSatelliteTests
{
    private sealed class SeqHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _steps = new();
        public List<RecordedRequest> Requests { get; } = [];

        public sealed record RecordedRequest(
            HttpMethod Method,
            Uri? RequestUri,
            Dictionary<string, string> Headers,
            string? ContentType,
            string? Body);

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
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in request.Headers)
                headers[h.Key] = string.Join(",", h.Value);
            var body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);

            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri,
                headers,
                request.Content?.Headers.ContentType?.ToString(),
                body));

            if (_steps.Count == 0)
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);

            return await _steps.Dequeue()(request, cancellationToken);
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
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

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
                => lines.Enqueue($"[{logLevel}] {category}: {formatter(state, exception)}");
        }
    }

    private sealed class CustomAppSmsSender : ISmsSender
    {
        public Task SendCodeAsync(string phone, string code, string purpose, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    [Fact]
    public void Signer_computes_deterministic_aliyun_acs3_and_tencent_tc3_vectors()
    {
        var now = new DateTimeOffset(2026, 12, 8, 6, 53, 9, TimeSpan.Zero);
        var body = Encoding.UTF8.GetBytes("PhoneNumbers=13800001234&SignName=Tenon&TemplateCode=SMS_1");

        // 1. 阿里云 ACS3-HMAC-SHA256 独立复算对比
        var ali = SmsSigner.SignAliyunV3(
            "ak_id",
            "ak_secret",
            "dysmsapi.aliyuncs.com",
            "/",
            "application/x-www-form-urlencoded",
            body,
            now,
            "nonce-123");

        Assert.Equal("2026-12-08T06:53:09Z", ali.Date);
        Assert.Equal("nonce-123", ali.Nonce);
        var aliPayloadHash = Convert.ToHexStringLower(SHA256.HashData(body));
        Assert.Equal(aliPayloadHash, ali.ContentSha256);

        const string aliSignedHeaders = "content-type;host;x-acs-action;x-acs-content-sha256;x-acs-date;x-acs-signature-nonce;x-acs-version";
        var aliCanonical =
            "POST\n/\n\n" +
            $"content-type:application/x-www-form-urlencoded\n" +
            $"host:dysmsapi.aliyuncs.com\n" +
            $"x-acs-action:SendSms\n" +
            $"x-acs-content-sha256:{aliPayloadHash}\n" +
            $"x-acs-date:2026-12-08T06:53:09Z\n" +
            $"x-acs-signature-nonce:nonce-123\n" +
            $"x-acs-version:2017-05-25\n\n" +
            $"{aliSignedHeaders}\n{aliPayloadHash}";
        var aliStringToSign = "ACS3-HMAC-SHA256\n" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(aliCanonical)));
        var aliExpectedSig = Convert.ToHexStringLower(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes("ak_secret"),
            Encoding.UTF8.GetBytes(aliStringToSign)));
        Assert.Equal($"ACS3-HMAC-SHA256 Credential=ak_id,SignedHeaders={aliSignedHeaders},Signature={aliExpectedSig}", ali.Authorization);

        // 2. 腾讯云 TC3-HMAC-SHA256 独立复算对比
        var tcBody = Encoding.UTF8.GetBytes("""{"PhoneNumberSet":["+8613800001234"]}""");
        var tc = SmsSigner.SignTencentTc3(
            "tc_id",
            "tc_secret",
            "sms.tencentcloudapi.com",
            "/",
            "application/json; charset=utf-8",
            tcBody,
            now);

        Assert.Equal(now.ToUnixTimeSeconds().ToString(), tc.Timestamp);
        var tcPayloadHash = Convert.ToHexStringLower(SHA256.HashData(tcBody));
        var tcCanonical =
            "POST\n/\n\n" +
            "content-type:application/json; charset=utf-8\n" +
            "host:sms.tencentcloudapi.com\n" +
            "x-tc-action:sendsms\n\n" +
            $"content-type;host;x-tc-action\n{tcPayloadHash}";
        var scope = "2026-12-08/sms/tc3_request";
        var tcStringToSign = $"TC3-HMAC-SHA256\n{tc.Timestamp}\n{scope}\n" +
                             Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(tcCanonical)));
        var kDate = HMACSHA256.HashData(Encoding.UTF8.GetBytes("TC3tc_secret"), Encoding.UTF8.GetBytes("2026-12-08"));
        var kService = HMACSHA256.HashData(kDate, Encoding.UTF8.GetBytes("sms"));
        var kSigning = HMACSHA256.HashData(kService, Encoding.UTF8.GetBytes("tc3_request"));
        var tcExpectedSig = Convert.ToHexStringLower(HMACSHA256.HashData(kSigning, Encoding.UTF8.GetBytes(tcStringToSign)));
        Assert.Equal($"TC3-HMAC-SHA256 Credential=tc_id/{scope}, SignedHeaders=content-type;host;x-tc-action, Signature={tcExpectedSig}", tc.Authorization);
    }

    [Fact]
    public async Task AliyunSmsSender_posts_form_body_resolves_template_and_handles_failures()
    {
        var handler = new SeqHandler();
        handler.Enqueue(HttpStatusCode.OK, """{"Code":"OK","Message":"OK","BizId":"biz-1"}""");
        handler.Enqueue(HttpStatusCode.OK, """{"Code":"OK","Message":"OK"}""");
        handler.Enqueue(HttpStatusCode.OK, """{"Code":"isv.BUSINESS_LIMIT_CONTROL","Message":"rate limit"}""");
        handler.Enqueue(HttpStatusCode.BadGateway, """{}""");

        var opts = new AliyunSmsOptions
        {
            AccessKeyId = "ak_1",
            AccessKeySecret = "sec_1",
            SignName = "榫卯管理",
            DefaultTemplateCode = "SMS_DEFAULT",
            Templates = new Dictionary<string, string> { ["Login"] = "SMS_LOGIN_01" },
        };

        var sender = new AliyunSmsSender(
            opts,
            new HttpClient(handler),
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 8, 7, 0, 0, TimeSpan.Zero)),
            NullLogger<AliyunSmsSender>.Instance);

        await sender.SendCodeAsync("13800001234", "654321", "login");
        await sender.SendCodeAsync("13800001234", "999000", "mfa");

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("https://dysmsapi.aliyuncs.com/", handler.Requests[0].RequestUri!.ToString());
        Assert.Empty(handler.Requests[0].RequestUri!.Query);
        Assert.Equal("application/x-www-form-urlencoded", handler.Requests[0].ContentType);
        Assert.Equal("SendSms", handler.Requests[0].Headers["x-acs-action"]);
        Assert.Equal("2017-05-25", handler.Requests[0].Headers["x-acs-version"]);
        Assert.Contains("TemplateCode=SMS_LOGIN_01", handler.Requests[0].Body!, StringComparison.Ordinal);
        Assert.Contains("PhoneNumbers=13800001234", handler.Requests[0].Body!, StringComparison.Ordinal);
        Assert.Contains("TemplateCode=SMS_DEFAULT", handler.Requests[1].Body!, StringComparison.Ordinal);

        await Assert.ThrowsAsync<InvalidOperationException>(() => sender.SendCodeAsync("13800001234", "111222", "login"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => sender.SendCodeAsync("13800001234", "111222", "login"));

        var cancelHandler = new SeqHandler();
        cancelHandler.EnqueueOnCancel();
        var cancelSender = new AliyunSmsSender(opts, new HttpClient(cancelHandler), TimeProvider.System, NullLogger<AliyunSmsSender>.Instance);
        using var cts = new CancellationTokenSource();
        var task = cancelSender.SendCodeAsync("13800001234", "111222", "login", cts.Token);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Fact]
    public async Task TencentSmsSender_normalizes_phone_resolves_template_and_handles_failures()
    {
        var handler = new SeqHandler();
        handler.Enqueue(HttpStatusCode.OK, """{"Response":{"SendStatusSet":[{"Code":"Ok","SerialNo":"s-1"}]}}""");
        handler.Enqueue(HttpStatusCode.OK, """{"Response":{"SendStatusSet":[{"Code":"Ok","SerialNo":"s-2"}]}}""");
        handler.Enqueue(HttpStatusCode.OK, """{"Response":{"Error":{"Code":"AuthFailure.SignatureFailure","Message":"bad sign"}}}""");
        handler.Enqueue(HttpStatusCode.OK, """{"Response":{"SendStatusSet":[{"Code":"LimitExceeded.PhoneNumberDailyLimit"}]}}""");

        var opts = new TencentSmsOptions
        {
            SecretId = "sid_1",
            SecretKey = "skey_1",
            SmsSdkAppId = "1400000001",
            SignName = "榫卯科技",
            DefaultTemplateId = "tpl_default",
            Templates = new Dictionary<string, string> { ["mfa"] = "tpl_mfa" },
        };

        var sender = new TencentSmsSender(
            opts,
            new HttpClient(handler),
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 8, 7, 0, 0, TimeSpan.Zero)),
            NullLogger<TencentSmsSender>.Instance);

        await sender.SendCodeAsync("13900009999", "246810", "mfa");
        await sender.SendCodeAsync("+14155550100", "135790", "login");

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("https://sms.tencentcloudapi.com/", handler.Requests[0].RequestUri!.ToString());
        Assert.Equal("SendSms", handler.Requests[0].Headers["X-TC-Action"]);
        Assert.Equal("2021-01-11", handler.Requests[0].Headers["X-TC-Version"]);
        Assert.Equal("ap-guangzhou", handler.Requests[0].Headers["X-TC-Region"]);

        using (var doc0 = JsonDocument.Parse(handler.Requests[0].Body!))
        {
            var r = doc0.RootElement;
            Assert.Equal("+8613900009999", r.GetProperty("PhoneNumberSet")[0].GetString());
            Assert.Equal("tpl_mfa", r.GetProperty("TemplateId").GetString());
            Assert.Equal("246810", r.GetProperty("TemplateParamSet")[0].GetString());
        }

        using (var doc1 = JsonDocument.Parse(handler.Requests[1].Body!))
        {
            var r = doc1.RootElement;
            Assert.Equal("+14155550100", r.GetProperty("PhoneNumberSet")[0].GetString());
            Assert.Equal("tpl_default", r.GetProperty("TemplateId").GetString());
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => sender.SendCodeAsync("13900009999", "246810", "mfa"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => sender.SendCodeAsync("13900009999", "246810", "mfa"));
    }

    [Fact]
    public void Setup_validates_options_and_integrates_with_TryAdd_replaceability_order()
    {
        // 1. Provider=None 时为空操作，不覆盖后续 AddTenonAdmin() 默认 LoggingSmsSender
        var noneCfg = new ConfigurationBuilder().Build();
        var sNone = new ServiceCollection();
        sNone.AddTenonAdminSms(noneCfg);
        using (var spNone = sNone.BuildServiceProvider())
        {
            Assert.Empty(spNone.GetServices<ISmsSender>());
        }

        // 2. 配置校验：缺失字段或非法端点/区号直接抛出
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddTenonAdminSms(o =>
        {
            o.Provider = SmsProvider.Aliyun;
            o.Aliyun.AccessKeyId = "";
        }));
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddTenonAdminSms(o =>
        {
            o.Provider = SmsProvider.Tencent;
            o.Tencent.SecretId = "id";
            o.Tencent.SecretKey = "sec";
            o.Tencent.SmsSdkAppId = "1400";
            o.Tencent.SignName = "sig";
            o.Tencent.DefaultTemplateId = "tpl";
            o.Tencent.DefaultCountryCode = "86"; // 缺 +
        }));

        // 3. 在 AddTenonAdminServices 前调用 AddTenonAdminSms → 接管内核 LoggingSmsSender；
        //    自定义先注册 -> AddTenonAdminSms → 自定义胜出。
        var aliCfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TenonAdmin:Sms:Provider"] = "Aliyun",
                ["TenonAdmin:Sms:Aliyun:AccessKeyId"] = "ak",
                ["TenonAdmin:Sms:Aliyun:AccessKeySecret"] = "sec",
                ["TenonAdmin:Sms:Aliyun:SignName"] = "榫卯",
                ["TenonAdmin:Sms:Aliyun:DefaultTemplateCode"] = "SMS_1",
            })
            .Build();
        var ordered = new ServiceCollection();
        ordered.AddLogging();
        ordered.AddTenonAdminSms(aliCfg);
        ordered.TryAddSingleton<ISmsSender, LoggingSmsSender>();
        using (var sp = ordered.BuildServiceProvider())
        {
            Assert.IsType<AliyunSmsSender>(sp.GetRequiredService<ISmsSender>());
        }

        var preRegistered = new ServiceCollection();
        preRegistered.AddLogging();
        preRegistered.AddSingleton<ISmsSender, CustomAppSmsSender>();
        preRegistered.AddTenonAdminSms(o =>
        {
            o.Provider = SmsProvider.Tencent;
            o.Tencent.SecretId = "id";
            o.Tencent.SecretKey = "sec";
            o.Tencent.SmsSdkAppId = "1400";
            o.Tencent.SignName = "榫卯";
            o.Tencent.DefaultTemplateId = "tpl";
        });
        using (var sp = preRegistered.BuildServiceProvider())
        {
            Assert.IsType<CustomAppSmsSender>(sp.GetRequiredService<ISmsSender>());
        }
    }

    [Fact]
    public async Task Di_sms_client_and_otel_never_log_or_trace_secrets_phone_or_otp()
    {
        const string phone = "13812345678";
        const string otpCode = "847291";
        const string secret = "ak_secret_super_sensitive";

        using var sock = new TcpListener(IPAddress.Loopback, 0);
        sock.Start();
        var unusedPort = ((IPEndPoint)sock.LocalEndpoint).Port;
        sock.Stop();

        var endpoint = $"http://127.0.0.1:{unusedPort}/";
        var loggerProvider = new CapturingLoggerProvider();
        var exportedActivities = new InMemoryTelemetryCollection<Activity>();

        var rawHttpActivities = new ConcurrentQueue<Activity>();
        using var rawListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "System.Net.Http",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a => rawHttpActivities.Enqueue(a),
        };
        ActivitySource.AddActivityListener(rawListener);

        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(loggerProvider));
        services.AddTenonAdminOpenTelemetry(
            o =>
            {
                o.Enabled = true;
                o.EnableAspNetCoreInstrumentation = false;
                o.EnableHttpClientInstrumentation = true;
                o.EnableMetrics = false;
            },
            configureTracing: t => t.AddInMemoryExporter(exportedActivities));
        services.AddTenonAdminSms(o =>
        {
            o.Provider = SmsProvider.Aliyun;
            o.TimeoutSeconds = 2;
            o.Aliyun.AccessKeyId = "ak_1";
            o.Aliyun.AccessKeySecret = secret;
            o.Aliyun.SignName = "榫卯";
            o.Aliyun.DefaultTemplateCode = "SMS_1";
            o.Aliyun.Endpoint = endpoint;
        });

        await using (var sp = services.BuildServiceProvider())
        {
            var tracerProvider = sp.GetRequiredService<TracerProvider>();
            var sender = sp.GetRequiredService<ISmsSender>();
            await Assert.ThrowsAsync<InvalidOperationException>(() => sender.SendCodeAsync(phone, otpCode, "login"));
            tracerProvider.ForceFlush();
        }

        Assert.DoesNotContain(rawHttpActivities, a =>
            a.TagObjects.Any(t => t.Value?.ToString()?.Contains(unusedPort.ToString(), StringComparison.Ordinal) == true));
        Assert.DoesNotContain(exportedActivities, a =>
            a.TagObjects.Any(t => t.Value?.ToString()?.Contains(unusedPort.ToString(), StringComparison.Ordinal) == true));

        var allLogs = string.Join("\n", loggerProvider.Lines);
        Assert.DoesNotContain(phone, allLogs, StringComparison.Ordinal);
        Assert.DoesNotContain(otpCode, allLogs, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, allLogs, StringComparison.Ordinal);
    }
}
