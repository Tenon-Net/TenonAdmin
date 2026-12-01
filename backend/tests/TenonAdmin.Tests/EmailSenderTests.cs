using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TenonAdmin.Core;
using TenonAdmin.Services;

namespace TenonAdmin.Tests;

/// <summary>
/// 邮件通道(B2)——默认零配置走日志实现(不发信、开发期够用);配了 SMTP 主机则内核自动选内置 SmtpEmailSender。
/// 消费方前置注册自有 <see cref="IEmailSender"/> 覆盖此选择,见 <c>ReplaceabilityTests.ReplaceEmailSender_*</c>。
/// </summary>
public class EmailSenderTests
{
    [Fact]
    public async Task Default_no_host_uses_logging_sender_and_does_not_throw()
    {
        using var f = new AdminAppFactory();
        var sender = f.Services.GetRequiredService<IEmailSender>();
        Assert.IsType<LoggingEmailSender>(sender);
        await sender.SendAsync("a@example.com", "hi", "<b>body</b>");   // 日志通道:静默成功
    }

    [Fact]
    public void Configured_host_selects_builtin_smtp_sender()
    {
        using var f = new AdminAppFactory
        {
            Settings = new Dictionary<string, string?>
            {
                ["TenonAdmin:Email:Host"] = "smtp.example.com",
                ["TenonAdmin:Email:From"] = "noreply@example.com",
            },
        };
        Assert.IsType<SmtpEmailSender>(f.Services.GetRequiredService<IEmailSender>());
    }

    [Fact]
    public void Email_options_bind_new_keys_and_keep_legacy_defaults()
    {
        using var f = new AdminAppFactory
        {
            Settings = new Dictionary<string, string?>
            {
                ["TenonAdmin:Email:Host"] = "smtp.example.com",
                ["TenonAdmin:Email:FromName"] = "预防计划管理系统",
                ["TenonAdmin:Email:TimeoutMs"] = "3000",
                ["TenonAdmin:Email:SecurityMode"] = "None",
            },
        };
        var o = f.Services.GetRequiredService<AdminEmailOptions>();
        Assert.Equal("预防计划管理系统", o.FromName);
        Assert.Equal(3000, o.TimeoutMs);
        Assert.Equal(SmtpSecurityMode.None, o.SecurityMode);

        using var legacy = new AdminAppFactory
        {
            Settings = new Dictionary<string, string?> { ["TenonAdmin:Email:Host"] = "smtp.example.com", ["TenonAdmin:Email:EnableSsl"] = "false" },
        };
        var lo = legacy.Services.GetRequiredService<AdminEmailOptions>();
        Assert.Equal(SmtpSecurityMode.Auto, lo.SecurityMode);
        Assert.False(lo.EnableSsl);
        Assert.Equal(15000, lo.TimeoutMs);
    }

    [Fact]
    public async Task Logging_sender_records_all_recipients_subject_and_attachments()
    {
        var logger = new CapturingLogger();
        IEmailSender sender = new LoggingEmailSender(logger);
        await sender.SendAsync(new EmailMessage
        {
            To = ["a@x.com", "A@x.com", " b@x.com "],
            Cc = ["c@x.com", "a@x.com"],
            Bcc = ["d@x.com"],
            ReplyTo = "r@x.com",
            Subject = "月度通知",
            HtmlBody = "<p>x</p>",
            TextBody = "x",
            Attachments = [new EmailAttachment("测试报告.xlsx", new byte[123]), new EmailAttachment("b.txt", [1])],
        });

        var state = Assert.Single(logger.Entries);
        Assert.Equal("a@x.com, b@x.com", state["To"]);
        Assert.Equal("c@x.com", state["Cc"]);
        Assert.Equal("d@x.com", state["Bcc"]);
        Assert.Equal("r@x.com", state["ReplyTo"]);
        Assert.Equal("月度通知", state["Subject"]);
        Assert.Equal(2, state["AttachmentCount"]);
        Assert.Equal("测试报告.xlsx(123 B), b.txt(1 B)", state["Attachments"]);
        Assert.Equal(8, state["HtmlLength"]);
        Assert.Equal(1, state["TextLength"]);
    }

    [Fact]
    public async Task Logging_sender_legacy_signature_logs_single_to_without_attachments()
    {
        var logger = new CapturingLogger();
        await new LoggingEmailSender(logger).SendAsync("a@x.com", "hi", "<b>body</b>");
        var state = Assert.Single(logger.Entries);
        Assert.Equal("a@x.com", state["To"]);
        Assert.Equal("", state["Cc"]);
        Assert.Equal("", state["Bcc"]);
        Assert.Equal(0, state["AttachmentCount"]);
    }

    [Fact]
    public async Task Logging_sender_rejects_empty_to()
    {
        var logger = new CapturingLogger();
        await Assert.ThrowsAsync<ArgumentException>(() => new LoggingEmailSender(logger).SendAsync(new EmailMessage { To = [" "] }));
        Assert.Empty(logger.Entries);
    }

    private sealed class CapturingLogger : ILogger<LoggingEmailSender>
    {
        public readonly List<Dictionary<string, object?>> Entries = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (state is IEnumerable<KeyValuePair<string, object?>> kv)
                Entries.Add(kv.ToDictionary(p => p.Key, p => p.Value));
        }
    }
}
