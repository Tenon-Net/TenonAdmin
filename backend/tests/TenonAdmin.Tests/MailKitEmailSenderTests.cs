using System.Text;
using MailKit.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using TenonAdmin.Core;
using TenonAdmin.Email.MailKit;
using TenonAdmin.Services;

namespace TenonAdmin.Tests;

/// <summary>
/// 可选包 <c>TenonAdmin.Email.MailKit</c>:装配(TryAdd 前置替换)、MIME 组装、加密模式解析,
/// 以及连本地假 SMTP(含 465 隐式 TLS)的真实报文断言。
/// </summary>
public class MailKitEmailSenderTests
{
    private static readonly byte[] AllBytes = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();

    private static AdminEmailOptions Opts(Action<AdminEmailOptions>? tweak = null)
    {
        var o = new AdminEmailOptions { Host = "smtp.test", Port = 25, From = "noreply@example.com" };
        tweak?.Invoke(o);
        return o;
    }

    private static EmailMessage Messy() => new()
    {
        To = ["a@x.com", " b@x.com ", "", "A@X.com"],
        Cc = ["c@x.com", "d@x.com", "A@x.com"],
        Bcc = ["e@x.com", "C@x.com", "  "],
        ReplyTo = " reply@x.com ",
        Subject = "月度预防计划通知",
        HtmlBody = "<p>请查收附件</p>",
        TextBody = "请查收附件",
        Attachments =
        [
            new EmailAttachment("测试报告.xlsx", AllBytes, "application/vnd.ms-excel"),
            new EmailAttachment("说明.bin", [1, 2, 3]),
        ],
    };

    // ── 装配 ──

    [Fact]
    public void AddTenonAdminMailKit_before_kernel_wins_try_add()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new AdminEmailOptions());
        services.AddTenonAdminMailKit();   // 前置
        services.TryAddSingleton<IEmailSender, LoggingEmailSender>();   // 模拟内核默认注册:TryAdd,先到者胜

        using var sp = services.BuildServiceProvider();
        Assert.IsType<MailKitEmailSender>(sp.GetRequiredService<IEmailSender>());
    }

    [Fact]
    public void Consumer_registration_before_mailkit_still_wins()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new AdminEmailOptions());
        services.AddSingleton<IEmailSender, ConsumerSender>();
        services.AddTenonAdminMailKit();

        using var sp = services.BuildServiceProvider();
        Assert.IsType<ConsumerSender>(sp.GetRequiredService<IEmailSender>());
    }

    private sealed class ConsumerSender : IEmailSender
    {
        public Task SendAsync(string to, string subject, string htmlBody, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    // ── 加密模式 / MIME 组装 ──

    [Theory]
    [InlineData(SmtpSecurityMode.Auto, true, SecureSocketOptions.StartTls)]
    [InlineData(SmtpSecurityMode.Auto, false, SecureSocketOptions.None)]
    [InlineData(SmtpSecurityMode.None, true, SecureSocketOptions.None)]
    [InlineData(SmtpSecurityMode.StartTls, false, SecureSocketOptions.StartTls)]
    [InlineData(SmtpSecurityMode.SslOnConnect, false, SecureSocketOptions.SslOnConnect)]
    public void Security_mode_resolves_to_socket_options(SmtpSecurityMode mode, bool enableSsl, SecureSocketOptions expected)
    {
        var sender = new ProbeSender(Opts(o => { o.SecurityMode = mode; o.EnableSsl = enableSsl; }));
        Assert.Equal(expected, sender.Resolve());
    }

    [Fact]
    public void Mime_message_is_assembled_with_dedupe_reply_to_and_chinese_attachment()
    {
        var sender = new ProbeSender(Opts(o => o.FromName = "预防计划管理系统"));
        var msg = sender.Build(Messy().Normalize());

        Assert.Equal(["a@x.com", "b@x.com"], msg.To.Mailboxes.Select(x => x.Address).ToArray());
        Assert.Equal(["c@x.com", "d@x.com"], msg.Cc.Mailboxes.Select(x => x.Address).ToArray());
        Assert.Equal(["e@x.com"], msg.Bcc.Mailboxes.Select(x => x.Address).ToArray());
        Assert.Equal(["reply@x.com"], msg.ReplyTo.Mailboxes.Select(x => x.Address).ToArray());
        var from = msg.From.Mailboxes.Single();
        Assert.Equal("noreply@example.com", from.Address);
        Assert.Equal("预防计划管理系统", from.Name);
        Assert.Equal("月度预防计划通知", msg.Subject);
        Assert.Equal("<p>请查收附件</p>", msg.HtmlBody);
        Assert.Equal("请查收附件", msg.TextBody);

        var parts = msg.Attachments.OfType<MimePart>().ToList();
        Assert.Equal(2, parts.Count);
        Assert.Equal("测试报告.xlsx", parts[0].FileName);
        Assert.Equal("application/vnd.ms-excel", parts[0].ContentType.MimeType);
        Assert.Equal(AllBytes, Decode(parts[0]));
        Assert.Equal("application/octet-stream", parts[1].ContentType.MimeType);
        Assert.Equal([1, 2, 3], Decode(parts[1]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void Blank_from_name_falls_back_to_plain_address(string? fromName)
    {
        var msg = new ProbeSender(Opts(o => o.FromName = fromName))
            .Build(new EmailMessage { To = ["a@x.com"], TextBody = "t" }.Normalize());
        Assert.Equal("", msg.From.Mailboxes.Single().Name);
    }

    // ── Host 为空:只记日志 ──

    [Fact]
    public async Task Blank_host_only_logs_and_does_not_connect()
    {
        var logger = new CapturingLogger();
        var sender = new MailKitEmailSender(new AdminEmailOptions { From = "n@x.com" }, logger);
        await sender.SendAsync(new EmailMessage { To = ["a@x.com", "A@x.com"], Subject = "s", HtmlBody = "b" });
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Equal("a@x.com", entry.State["To"]);
        await Assert.ThrowsAsync<ArgumentException>(() => sender.SendAsync(new EmailMessage { To = [" "] }));
    }

    // ── 回环假 SMTP ──

    [Fact(Timeout = 15000)]
    public async Task Loopback_anonymous_relay_delivers_real_message()
    {
        using var server = new FakeSmtpServer();
        var sender = new MailKitEmailSender(
            Opts(o => { o.Host = "127.0.0.1"; o.Port = server.Port; o.SecurityMode = SmtpSecurityMode.None; o.FromName = "预防计划管理系统"; }),
            NullLogger<MailKitEmailSender>.Instance);

        await sender.SendAsync(Messy());
        await server.Completion;

        Assert.False(server.AuthAttempted);
        Assert.Equal(
            ["a@x.com", "b@x.com", "c@x.com", "d@x.com", "e@x.com"],
            server.Recipients.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray());
        AssertDeliveredMessage(server.Data);
    }

    [Fact(Timeout = 15000)]
    public async Task Loopback_authenticated_mode_sends_credentials_for_legacy_signature()
    {
        using var server = new FakeSmtpServer();
        var sender = new MailKitEmailSender(
            Opts(o => { o.Host = "127.0.0.1"; o.Port = server.Port; o.SecurityMode = SmtpSecurityMode.None; o.User = "robot"; o.Password = "s3cret"; }),
            NullLogger<MailKitEmailSender>.Instance);

        await sender.SendAsync("a@x.com", "s", "b");
        await server.Completion;

        Assert.True(server.AuthAttempted);
        Assert.Equal("robot", server.AuthUser);
        Assert.Equal("s3cret", server.AuthPassword);
    }

    [Fact(Timeout = 20000)]
    public async Task Loopback_implicit_tls_delivers_over_ssl_on_connect()
    {
        using var cert = FakeSmtpServer.CreateSelfSignedCertificate();
        using var server = new FakeSmtpServer(implicitTlsCertificate: cert);
        var sender = new TrustingSender(
            Opts(o => { o.Host = "127.0.0.1"; o.Port = server.Port; o.SecurityMode = SmtpSecurityMode.SslOnConnect; o.FromName = "预防计划管理系统"; }));

        await sender.SendAsync(Messy());
        await server.Completion;

        Assert.True(server.UsedImplicitTls);
        Assert.False(server.AuthAttempted);
        AssertDeliveredMessage(server.Data);
    }

    [Fact(Timeout = 15000)]
    public async Task Loopback_silent_server_times_out()
    {
        using var server = new FakeSmtpServer(silent: true);
        var sender = new MailKitEmailSender(
            Opts(o => { o.Host = "127.0.0.1"; o.Port = server.Port; o.SecurityMode = SmtpSecurityMode.None; o.TimeoutMs = 500; }),
            NullLogger<MailKitEmailSender>.Instance);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => sender.SendAsync("a@x.com", "s", "b"));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"耗时 {sw.Elapsed}");
    }

    [Fact(Timeout = 15000)]
    public async Task Caller_cancellation_is_not_reported_as_timeout()
    {
        using var server = new FakeSmtpServer(silent: true);
        var sender = new MailKitEmailSender(
            Opts(o => { o.Host = "127.0.0.1"; o.Port = server.Port; o.SecurityMode = SmtpSecurityMode.None; o.TimeoutMs = 60_000; }),
            NullLogger<MailKitEmailSender>.Instance);

        using var cts = new CancellationTokenSource(200);
        var ex = await Record.ExceptionAsync(() => sender.SendAsync("a@x.com", "s", "b", cts.Token));
        Assert.IsAssignableFrom<OperationCanceledException>(ex);
        Assert.IsNotType<TimeoutException>(ex);
    }

    // ── 工具 ──

    private static void AssertDeliveredMessage(string data)
    {
        var msg = MimeMessage.Load(new MemoryStream(Encoding.Latin1.GetBytes(data)));
        Assert.Equal("月度预防计划通知", msg.Subject);
        Assert.Equal("预防计划管理系统", msg.From.Mailboxes.Single().Name);
        Assert.Equal(["a@x.com", "b@x.com"], msg.To.Mailboxes.Select(x => x.Address).ToArray());
        Assert.Equal(["c@x.com", "d@x.com"], msg.Cc.Mailboxes.Select(x => x.Address).ToArray());
        Assert.Equal(["reply@x.com"], msg.ReplyTo.Mailboxes.Select(x => x.Address).ToArray());
        Assert.Empty(msg.Bcc);
        Assert.False(msg.Headers.Contains(HeaderId.Bcc));
        Assert.DoesNotContain("e@x.com", data);   // 密送地址不得泄露在报文里
        Assert.Equal("请查收附件", msg.TextBody);
        Assert.Equal("<p>请查收附件</p>", msg.HtmlBody);
        var attachment = msg.Attachments.OfType<MimePart>().First();
        Assert.Equal("测试报告.xlsx", attachment.FileName);
        Assert.Equal(AllBytes, Decode(attachment));
    }

    private static byte[] Decode(MimePart part)
    {
        using var ms = new MemoryStream();
        part.Content!.DecodeTo(ms);
        return ms.ToArray();
    }

    private class ProbeSender(AdminEmailOptions options) : MailKitEmailSender(options, NullLogger<MailKitEmailSender>.Instance)
    {
        public SecureSocketOptions Resolve() => ResolveSocketOptions();
        public MimeMessage Build(EmailMessage m) => BuildMimeMessage(m);
    }

    /// <summary>信任自签证书(仅测试)</summary>
    private sealed class TrustingSender(AdminEmailOptions options) : MailKitEmailSender(options, NullLogger<MailKitEmailSender>.Instance)
    {
        protected override global::MailKit.Net.Smtp.SmtpClient CreateClient()
        {
            var client = base.CreateClient();
            client.ServerCertificateValidationCallback = (_, _, _, _) => true;
            client.CheckCertificateRevocation = false;
            return client;
        }
    }

    private sealed record LogRow(LogLevel Level, Dictionary<string, object?> State);

    private sealed class CapturingLogger : ILogger<MailKitEmailSender>
    {
        public readonly List<LogRow> Entries = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (state is IEnumerable<KeyValuePair<string, object?>> kv)
                Entries.Add(new LogRow(logLevel, kv.ToDictionary(p => p.Key, p => p.Value)));
        }
    }
}
