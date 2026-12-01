using TenonAdmin.Core;

namespace TenonAdmin.Tests;

/// <summary>
/// <see cref="EmailMessage.Normalize"/> 规则与 <see cref="IEmailSender"/> 新入口的默认实现(兼容仅实现旧入口的存量实现)。
/// </summary>
public class EmailMessageTests
{
    [Fact]
    public void Normalize_trims_and_drops_blank_entries()
    {
        var m = new EmailMessage { To = ["  a@x.com ", "", "   ", null!], Subject = "s" }.Normalize();
        Assert.Equal(["a@x.com"], m.To);
    }

    [Fact]
    public void Normalize_dedupes_case_insensitively_within_list_keeping_first_casing()
    {
        var m = new EmailMessage { To = ["A@x.com", "a@X.COM", "b@x.com"] }.Normalize();
        Assert.Equal(["A@x.com", "b@x.com"], m.To);
    }

    [Fact]
    public void Normalize_removes_to_addresses_from_cc_and_bcc_and_cc_from_bcc()
    {
        var m = new EmailMessage
        {
            To = ["a@x.com", "b@x.com"],
            Cc = ["B@x.com", "c@x.com", "C@x.com"],
            Bcc = ["a@X.com", "c@x.com", "d@x.com", "D@x.com"],
        }.Normalize();
        Assert.Equal(["a@x.com", "b@x.com"], m.To);
        Assert.Equal(["c@x.com"], m.Cc);
        Assert.Equal(["d@x.com"], m.Bcc);
    }

    [Fact]
    public void Normalize_trims_reply_to_and_nulls_blank()
    {
        Assert.Equal("r@x.com", new EmailMessage { To = ["a@x.com"], ReplyTo = " r@x.com " }.Normalize().ReplyTo);
        Assert.Null(new EmailMessage { To = ["a@x.com"], ReplyTo = "  " }.Normalize().ReplyTo);
    }

    [Fact]
    public void Normalize_rejects_empty_to()
    {
        Assert.Throws<ArgumentException>(() => new EmailMessage().Normalize());
        Assert.Throws<ArgumentException>(() => new EmailMessage { To = [" ", ""] }.Normalize());
        // 只有 Cc/Bcc 也不行
        Assert.Throws<ArgumentException>(() => new EmailMessage { Cc = ["c@x.com"], Bcc = ["d@x.com"] }.Normalize());
    }

    [Fact]
    public void Normalize_rejects_invalid_attachments()
    {
        Assert.Throws<ArgumentException>(() => new EmailMessage
        {
            To = ["a@x.com"],
            Attachments = [new EmailAttachment(" ", [1])],
        }.Normalize());
        Assert.Throws<ArgumentException>(() => new EmailMessage
        {
            To = ["a@x.com"],
            Attachments = [new EmailAttachment("a.txt", null!)],
        }.Normalize());
    }

    // ── 仅实现旧入口的存量实现:新入口默认实现的兼容行为 ──

    [Fact]
    public async Task Legacy_only_sender_gets_one_call_per_to_with_html_body()
    {
        var legacy = new LegacyOnlySender();
        IEmailSender sender = legacy;
        await sender.SendAsync(new EmailMessage { To = ["a@x.com", " B@x.com ", "A@X.com"], Subject = "主题", HtmlBody = "<b>x</b>", TextBody = "x" });
        Assert.Equal(
            [("a@x.com", "主题", "<b>x</b>"), ("B@x.com", "主题", "<b>x</b>")],
            legacy.Calls);
    }

    [Fact]
    public async Task Legacy_only_sender_text_only_uses_text_body()
    {
        var legacy = new LegacyOnlySender();
        await ((IEmailSender)legacy).SendAsync(new EmailMessage { To = ["a@x.com"], Subject = "s", TextBody = "plain" });
        Assert.Equal([("a@x.com", "s", "plain")], legacy.Calls);
    }

    [Fact]
    public async Task Legacy_only_sender_rejects_cc_bcc_reply_to_and_attachments()
    {
        IEmailSender sender = new LegacyOnlySender();
        var ex = await Assert.ThrowsAsync<NotSupportedException>(() =>
            sender.SendAsync(new EmailMessage { To = ["a@x.com"], Cc = ["c@x.com"] }));
        Assert.Contains(nameof(LegacyOnlySender), ex.Message);
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            sender.SendAsync(new EmailMessage { To = ["a@x.com"], Bcc = ["c@x.com"] }));
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            sender.SendAsync(new EmailMessage { To = ["a@x.com"], ReplyTo = "r@x.com" }));
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            sender.SendAsync(new EmailMessage { To = ["a@x.com"], Attachments = [new EmailAttachment("a.txt", [1])] }));
    }

    [Fact]
    public async Task Legacy_only_sender_rejects_empty_to_without_sending()
    {
        var legacy = new LegacyOnlySender();
        await Assert.ThrowsAsync<ArgumentException>(() => ((IEmailSender)legacy).SendAsync(new EmailMessage { To = [" "] }));
        Assert.Empty(legacy.Calls);
    }

    /// <summary>模拟升级前的外部实现:只有旧签名</summary>
    private sealed class LegacyOnlySender : IEmailSender
    {
        public readonly List<(string To, string Subject, string Body)> Calls = [];

        public Task SendAsync(string to, string subject, string htmlBody, CancellationToken cancellationToken = default)
        {
            Calls.Add((to, subject, htmlBody));
            return Task.CompletedTask;
        }
    }
}
