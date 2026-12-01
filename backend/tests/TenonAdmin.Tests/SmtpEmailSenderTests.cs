using System.Net;
using System.Net.Mail;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using TenonAdmin.Core;
using TenonAdmin.Services;

namespace TenonAdmin.Tests;

/// <summary>
/// 内置 <see cref="SmtpEmailSender"/>:单元部分截获组装好的 <see cref="MailMessage"/> 断言;
/// 回环部分连本地假 SMTP 服务器,断言线上真实报文头与附件字节。
/// </summary>
public class SmtpEmailSenderTests
{
    private static readonly byte[] AllBytes = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();

    private static AdminEmailOptions Opts(Action<AdminEmailOptions>? tweak = null)
    {
        var o = new AdminEmailOptions { Host = "smtp.test", Port = 25, From = "noreply@example.com" };
        tweak?.Invoke(o);
        return o;
    }

    // ── 单元:截获组装结果 ──

    [Fact]
    public async Task Legacy_signature_forwards_to_message_pipeline()
    {
        var sender = new ProbeSender(Opts());
        await sender.SendAsync("a@x.com", "你好", "<b>hi</b>");
        var c = Assert.Single(sender.Captured);
        Assert.Equal(["a@x.com"], c.To);
        Assert.Empty(c.Cc);
        Assert.Equal("你好", c.Subject);
        Assert.Equal("<b>hi</b>", c.Body);
        Assert.True(c.IsBodyHtml);
    }

    [Fact]
    public async Task Full_message_is_assembled_with_dedupe_reply_to_and_chinese_attachments()
    {
        var sender = new ProbeSender(Opts());
        await sender.SendAsync(new EmailMessage
        {
            To = ["a@x.com", " b@x.com ", "", "A@X.com"],
            Cc = ["c@x.com", "d@x.com", "A@x.com"],
            Bcc = ["e@x.com", "C@x.com", "  "],
            ReplyTo = " reply@x.com ",
            Subject = "月度预防计划",
            HtmlBody = "<p>正文</p>",
            TextBody = "正文",
            Attachments =
            [
                new EmailAttachment("测试报告.xlsx", AllBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"),
                new EmailAttachment("说明.bin", [1, 2, 3]),
            ],
        });
        var c = Assert.Single(sender.Captured);
        Assert.Equal(["a@x.com", "b@x.com"], c.To);
        Assert.Equal(["c@x.com", "d@x.com"], c.Cc);
        Assert.Equal(["e@x.com"], c.Bcc);
        Assert.Equal(["reply@x.com"], c.ReplyTo);
        Assert.Equal("月度预防计划", c.Subject);
        Assert.Equal(Encoding.UTF8.WebName, c.SubjectEncoding);
        // html + text 双视图:Body 是纯文本,HTML 在 AlternateView
        Assert.Equal("正文", c.Body);
        Assert.False(c.IsBodyHtml);
        Assert.Equal(["text/html; charset=utf-8"], c.AlternateViews);
        Assert.Equal(2, c.Attachments.Count);
        Assert.Equal("测试报告.xlsx", c.Attachments[0].Name);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", c.Attachments[0].MediaType);
        Assert.Equal(AllBytes, c.Attachments[0].Bytes);
        Assert.Equal("application/octet-stream", c.Attachments[1].MediaType);
        Assert.Equal([1, 2, 3], c.Attachments[1].Bytes);
    }

    [Fact]
    public async Task Html_only_and_text_only_bodies()
    {
        var sender = new ProbeSender(Opts());
        await sender.SendAsync(new EmailMessage { To = ["a@x.com"], HtmlBody = "<i>h</i>" });
        await sender.SendAsync(new EmailMessage { To = ["a@x.com"], TextBody = "plain" });
        Assert.True(sender.Captured[0].IsBodyHtml);
        Assert.Empty(sender.Captured[0].AlternateViews);
        Assert.False(sender.Captured[1].IsBodyHtml);
        Assert.Equal("plain", sender.Captured[1].Body);
    }

    [Theory]
    [InlineData("预防计划管理系统", "预防计划管理系统")]
    [InlineData("  预防计划管理系统 ", "预防计划管理系统")]
    [InlineData(null, "")]
    [InlineData("   ", "")]
    public async Task From_name_is_applied_or_falls_back_to_plain_address(string? fromName, string expectedDisplay)
    {
        var sender = new ProbeSender(Opts(o => o.FromName = fromName));
        await sender.SendAsync("a@x.com", "s", "b");
        var c = Assert.Single(sender.Captured);
        Assert.Equal("noreply@example.com", c.FromAddress);
        Assert.Equal(expectedDisplay, c.FromDisplayName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Anonymous_relay_sets_no_credentials(string? user)
    {
        var sender = new ProbeSender(Opts(o => { o.User = user; o.Password = "ignored"; }));
        await sender.SendAsync("a@x.com", "s", "b");
        Assert.Null(Assert.Single(sender.Captured).Credential);
    }

    [Fact]
    public async Task Authenticated_mode_sets_network_credential()
    {
        var sender = new ProbeSender(Opts(o => { o.User = "robot"; o.Password = "p@ss"; }));
        await sender.SendAsync("a@x.com", "s", "b");
        var cred = Assert.Single(sender.Captured).Credential;
        Assert.NotNull(cred);
        Assert.Equal("robot", cred!.UserName);
        Assert.Equal("p@ss", cred.Password);
    }

    [Theory]
    [InlineData(SmtpSecurityMode.Auto, true, true)]
    [InlineData(SmtpSecurityMode.Auto, false, false)]
    [InlineData(SmtpSecurityMode.None, true, false)]
    [InlineData(SmtpSecurityMode.None, false, false)]
    [InlineData(SmtpSecurityMode.StartTls, false, true)]
    [InlineData(SmtpSecurityMode.StartTls, true, true)]
    public async Task Security_mode_and_enable_ssl_compatibility(SmtpSecurityMode mode, bool enableSsl, bool expected)
    {
        var sender = new ProbeSender(Opts(o => { o.SecurityMode = mode; o.EnableSsl = enableSsl; }));
        await sender.SendAsync("a@x.com", "s", "b");
        var c = Assert.Single(sender.Captured);
        Assert.Equal(expected, c.EnableSsl);
        Assert.Equal("smtp.test", c.Host);
        Assert.Equal(25, c.Port);
    }

    [Fact]
    public async Task Ssl_on_connect_is_rejected_with_pointer_to_mailkit_package()
    {
        var sender = new ProbeSender(Opts(o => o.SecurityMode = SmtpSecurityMode.SslOnConnect));
        var ex = await Assert.ThrowsAsync<NotSupportedException>(() => sender.SendAsync("a@x.com", "s", "b"));
        Assert.Contains("TenonAdmin.Email.MailKit", ex.Message);
        Assert.Empty(sender.Captured);
    }

    [Fact]
    public void Options_defaults_keep_legacy_behavior()
    {
        var o = new AdminEmailOptions();
        Assert.Equal(SmtpSecurityMode.Auto, o.SecurityMode);
        Assert.True(o.EnableSsl);
        Assert.Equal(15000, o.TimeoutMs);
        Assert.Null(o.FromName);
        Assert.Equal(587, o.Port);
    }

    [Fact]
    public async Task Empty_to_is_rejected_before_any_delivery()
    {
        var sender = new ProbeSender(Opts());
        await Assert.ThrowsAsync<ArgumentException>(() => sender.SendAsync(new EmailMessage { To = [" "], Cc = ["c@x.com"] }));
        await Assert.ThrowsAsync<ArgumentException>(() => sender.SendAsync("  ", "s", "b"));
        Assert.Empty(sender.Captured);
    }

    [Fact]
    public async Task Timeout_throws_timeout_exception()
    {
        var sender = new ProbeSender(Opts(o => o.TimeoutMs = 50)) { Hang = true };
        await Assert.ThrowsAsync<TimeoutException>(() => sender.SendAsync("a@x.com", "s", "b"));
    }

    [Fact]
    public async Task Caller_cancellation_is_not_reported_as_timeout()
    {
        var sender = new ProbeSender(Opts(o => o.TimeoutMs = 60_000)) { Hang = true };
        using var cts = new CancellationTokenSource(50);
        var ex = await Record.ExceptionAsync(() => sender.SendAsync("a@x.com", "s", "b", cts.Token));
        Assert.IsAssignableFrom<OperationCanceledException>(ex);
        Assert.IsNotType<TimeoutException>(ex);
    }

    // ── 集成:回环假 SMTP ──

    [Fact(Timeout = 15000)]
    public async Task Loopback_anonymous_relay_delivers_real_headers_and_attachment_bytes()
    {
        using var server = new FakeSmtpServer();
        var sender = new SmtpEmailSender(
            Opts(o => { o.Host = "127.0.0.1"; o.Port = server.Port; o.SecurityMode = SmtpSecurityMode.None; o.FromName = "预防计划管理系统"; }),
            NullLogger<SmtpEmailSender>.Instance);

        await sender.SendAsync(new EmailMessage
        {
            To = ["a@x.com", "B@x.com"],
            Cc = ["c@x.com", "b@x.com"],
            Bcc = ["d@x.com", "C@x.com", "e@x.com"],
            ReplyTo = "reply@x.com",
            Subject = "月度预防计划通知",
            HtmlBody = "<p>请查收附件</p>",
            TextBody = "请查收附件",
            Attachments = [new EmailAttachment("测试报告.xlsx", AllBytes, "application/vnd.ms-excel")],
        });
        await server.Completion;

        // 匿名:服务器声明了 AUTH,但客户端不应发起
        Assert.False(server.AuthAttempted);
        Assert.Contains("noreply@example.com", server.MailFrom);
        // 信封收件人 = 去重后的 5 个地址,各一次(Bcc 只在信封里)
        Assert.Equal(
            ["a@x.com", "B@x.com", "c@x.com", "d@x.com", "e@x.com"],
            server.Recipients.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray());

        var (headers, body) = SplitMessage(server.Data);
        Assert.Contains("预防计划管理系统", DecodeHeader(headers["From"]));
        Assert.Contains("noreply@example.com", headers["From"]);
        Assert.Equal("月度预防计划通知", DecodeHeader(headers["Subject"]));
        Assert.Contains("a@x.com", headers["To"]);
        Assert.Contains("B@x.com", headers["To"]);
        Assert.Contains("c@x.com", headers["CC"]);
        Assert.DoesNotContain("b@x.com", headers["CC"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("reply@x.com", headers["Reply-To"]);
        Assert.False(headers.ContainsKey("Bcc"));
        Assert.DoesNotContain("d@x.com", server.Data);   // 密送地址不得泄露在报文里

        Assert.Contains("text/plain", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("text/html", body, StringComparison.OrdinalIgnoreCase);

        var attachment = ExtractAttachmentPart(body);
        Assert.Contains("测试报告.xlsx", DecodeHeader(attachment.Headers));
        Assert.Equal(AllBytes, attachment.Bytes);
    }

    [Fact(Timeout = 15000)]
    public async Task Loopback_authenticated_mode_sends_credentials()
    {
        using var server = new FakeSmtpServer();
        var sender = new SmtpEmailSender(
            Opts(o => { o.Host = "127.0.0.1"; o.Port = server.Port; o.SecurityMode = SmtpSecurityMode.None; o.User = "robot"; o.Password = "s3cret"; }),
            NullLogger<SmtpEmailSender>.Instance);

        await sender.SendAsync("a@x.com", "s", "b");
        await server.Completion;

        Assert.True(server.AuthAttempted);
        Assert.Equal("robot", server.AuthUser);
        Assert.Equal("s3cret", server.AuthPassword);
    }

    [Fact(Timeout = 15000)]
    public async Task Loopback_silent_server_times_out()
    {
        using var server = new FakeSmtpServer(silent: true);
        var sender = new SmtpEmailSender(
            Opts(o => { o.Host = "127.0.0.1"; o.Port = server.Port; o.SecurityMode = SmtpSecurityMode.None; o.TimeoutMs = 500; }),
            NullLogger<SmtpEmailSender>.Instance);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => sender.SendAsync("a@x.com", "s", "b"));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"耗时 {sw.Elapsed}");
    }

    // ── 报文解析小工具 ──

    private static (Dictionary<string, string> Headers, string Body) SplitMessage(string raw)
    {
        var idx = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        var headerText = raw[..idx];
        var body = raw[(idx + 4)..];
        return (ParseHeaders(headerText), body);
    }

    private static Dictionary<string, string> ParseHeaders(string headerText)
    {
        var unfolded = Regex.Replace(headerText, @"\r\n[ \t]+", " ");
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in unfolded.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var i = line.IndexOf(':');
            if (i > 0) dict[line[..i].Trim()] = line[(i + 1)..].Trim();
        }
        return dict;
    }

    /// <summary>解码 RFC 2047 encoded-word(B / Q),相邻 encoded-word 之间的空白丢弃</summary>
    private static string DecodeHeader(string value)
    {
        value = Regex.Replace(value, @"(\?=)\s+(=\?)", "$1$2");
        return Regex.Replace(value, @"=\?([^?]+)\?([bBqQ])\?([^?]*)\?=", m =>
        {
            var enc = Encoding.GetEncoding(m.Groups[1].Value);
            if (m.Groups[2].Value.Equals("B", StringComparison.OrdinalIgnoreCase))
                return enc.GetString(Convert.FromBase64String(m.Groups[3].Value));
            var bytes = new List<byte>();
            var s = m.Groups[3].Value;
            for (var i = 0; i < s.Length; i++)
            {
                if (s[i] == '_') bytes.Add((byte)' ');
                else if (s[i] == '=' && i + 2 < s.Length + 0 && Uri.IsHexDigit(s[i + 1]) && Uri.IsHexDigit(s[i + 2]))
                {
                    bytes.Add(Convert.ToByte(s.Substring(i + 1, 2), 16));
                    i += 2;
                }
                else bytes.Add((byte)s[i]);
            }
            return enc.GetString(bytes.ToArray());
        });
    }

    private static string DecodeHeader(Dictionary<string, string> headers)
        => string.Join(" | ", headers.Select(kv => $"{kv.Key}: {DecodeHeader(kv.Value)}"));

    private static (Dictionary<string, string> Headers, byte[] Bytes) ExtractAttachmentPart(string body)
    {
        // 找到带 attachment 的 MIME 段:从其头起,到下一个边界行为止
        var marker = body.IndexOf("Content-Disposition: attachment", StringComparison.OrdinalIgnoreCase);
        Assert.True(marker >= 0, "报文里没有 attachment 段");
        var partStart = body.LastIndexOf("\r\n--", marker, StringComparison.Ordinal);
        partStart = partStart < 0 ? 0 : partStart + 2;
        var headerEnd = body.IndexOf("\r\n\r\n", marker, StringComparison.Ordinal);
        var headerStart = body.IndexOf("\r\n", partStart, StringComparison.Ordinal) + 2;
        var headers = ParseHeaders(body[headerStart..headerEnd]);
        var contentStart = headerEnd + 4;
        var next = body.IndexOf("\r\n--", contentStart, StringComparison.Ordinal);
        var b64 = body[contentStart..(next < 0 ? body.Length : next)];
        return (headers, Convert.FromBase64String(Regex.Replace(b64, @"\s+", "")));
    }

    // ── 探针:截获 DeliverAsync ──

    private sealed record CapturedAttachment(string Name, string MediaType, byte[] Bytes);

    private sealed record CapturedMail(
        string Host, int Port, bool EnableSsl, NetworkCredential? Credential,
        string FromAddress, string FromDisplayName,
        string[] To, string[] Cc, string[] Bcc, string[] ReplyTo,
        string Subject, string SubjectEncoding, string Body, bool IsBodyHtml,
        string[] AlternateViews, List<CapturedAttachment> Attachments);

    private sealed class ProbeSender(AdminEmailOptions options)
        : SmtpEmailSender(options, NullLogger<SmtpEmailSender>.Instance)
    {
        public readonly List<CapturedMail> Captured = [];
        public bool Hang { get; init; }

        protected override async Task DeliverAsync(SmtpClient client, MailMessage mail, CancellationToken cancellationToken)
        {
            // 在 mail 被释放前截获快照
            Captured.Add(new CapturedMail(
                client.Host!, client.Port, client.EnableSsl, client.Credentials as NetworkCredential,
                mail.From!.Address, mail.From.DisplayName,
                mail.To.Select(a => a.Address).ToArray(),
                mail.CC.Select(a => a.Address).ToArray(),
                mail.Bcc.Select(a => a.Address).ToArray(),
                mail.ReplyToList.Select(a => a.Address).ToArray(),
                mail.Subject, mail.SubjectEncoding!.WebName, mail.Body, mail.IsBodyHtml,
                mail.AlternateViews.Select(v => v.ContentType.ToString().Trim()).ToArray(),
                mail.Attachments.Select(a => new CapturedAttachment(
                    a.Name!, a.ContentType.MediaType, ((MemoryStream)a.ContentStream).ToArray())).ToList()));
            if (Hang) await Task.Delay(Timeout.Infinite, cancellationToken);
        }
    }
}
