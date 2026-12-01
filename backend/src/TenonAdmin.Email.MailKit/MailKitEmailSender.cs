using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using MimeKit;
using TenonAdmin.Core;

namespace TenonAdmin.Email.MailKit;

/// <summary>
/// <see cref="IEmailSender"/> 的 MailKit 实现(MIT,可选卫星包)。读取同一份 <see cref="AdminEmailOptions"/>:
/// 支持明文 / STARTTLS / 465 隐式 TLS(<see cref="SmtpSecurityMode.SslOnConnect"/>)、匿名中继(<c>User</c> 为空不发 AUTH)、
/// 发件人显示名、多主送 / 抄送 / 密送、回复地址、附件、HTML + 纯文本双视图与单次发信超时。
/// 收件人整理规则与内置实现一致(<see cref="EmailMessage.Normalize"/>)。
/// <para><c>Host</c> 为空时与内核默认行为一致:只写日志、不连接 SMTP(开发期够用)。
/// 不含 OAuth2;需要时继承本类覆写 <see cref="DeliverAsync"/>,或自行实现 <see cref="IEmailSender"/>。步骤 <c>virtual</c> 可覆写。</para>
/// </summary>
public class MailKitEmailSender(AdminEmailOptions options, ILogger<MailKitEmailSender> logger) : IEmailSender
{
    /// <inheritdoc />
    public virtual Task SendAsync(string to, string subject, string htmlBody, CancellationToken cancellationToken = default)
        => SendAsync(new EmailMessage { To = [to], Subject = subject, HtmlBody = htmlBody }, cancellationToken);

    /// <inheritdoc />
    public virtual async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var m = message.Normalize();   // 校验错误直接抛给调用方,不当作 SMTP 故障记日志

        if (string.IsNullOrWhiteSpace(options.Host))
        {
            // 与内核默认(日志通道)同样的开发期行为:没配 Host 不连接,只留痕
            logger.LogWarning(
                "[EMAIL] 未配置 TenonAdmin:Email:Host,MailKit 通道仅记录日志:To={To} | Cc={Cc} | Bcc={Bcc} | Subject={Subject} | AttachmentCount={AttachmentCount}",
                string.Join(", ", m.To), string.Join(", ", m.Cc), string.Join(", ", m.Bcc), m.Subject, m.Attachments.Count);
            return;
        }

        using var mime = BuildMimeMessage(m);
        using var client = CreateClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (options.TimeoutMs > 0) cts.CancelAfter(options.TimeoutMs);

        try
        {
            await DeliverAsync(client, mime, cts.Token);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "SMTP 邮件发送超时({TimeoutMs} ms):{Host}:{Port} | To={To} | {Subject}",
                options.TimeoutMs, options.Host, options.Port, string.Join(", ", m.To), m.Subject);
            throw new TimeoutException($"SMTP 发送超时({options.TimeoutMs} ms):{options.Host}:{options.Port}", ex);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "SMTP 邮件发送失败:To={To} Cc={Cc} | {Subject}",
                string.Join(", ", m.To), string.Join(", ", m.Cc), m.Subject);
            throw;
        }
    }

    /// <summary>创建 MailKit SMTP 客户端(协议级超时与总超时一致)。</summary>
    protected virtual SmtpClient CreateClient()
    {
        var client = new SmtpClient();
        if (options.TimeoutMs > 0) client.Timeout = options.TimeoutMs;
        return client;
    }

    /// <summary>
    /// 解析传输加密:<see cref="SmtpSecurityMode.Auto"/> 沿用 <see cref="AdminEmailOptions.EnableSsl"/>
    /// (true → STARTTLS,false → 明文),与内置实现语义一致;其余模式按字面。
    /// </summary>
    protected virtual SecureSocketOptions ResolveSocketOptions() => options.SecurityMode switch
    {
        SmtpSecurityMode.None => SecureSocketOptions.None,
        SmtpSecurityMode.StartTls => SecureSocketOptions.StartTls,
        SmtpSecurityMode.SslOnConnect => SecureSocketOptions.SslOnConnect,
        _ => options.EnableSsl ? SecureSocketOptions.StartTls : SecureSocketOptions.None,
    };

    /// <summary>把(已规范化的)<see cref="EmailMessage"/> 组装成 <see cref="MimeMessage"/>。</summary>
    protected virtual MimeMessage BuildMimeMessage(EmailMessage m)
    {
        var msg = new MimeMessage();
        msg.From.Add(new MailboxAddress(string.IsNullOrWhiteSpace(options.FromName) ? "" : options.FromName.Trim(), options.From));
        foreach (var a in m.To) msg.To.Add(MailboxAddress.Parse(a));
        foreach (var a in m.Cc) msg.Cc.Add(MailboxAddress.Parse(a));
        foreach (var a in m.Bcc) msg.Bcc.Add(MailboxAddress.Parse(a));
        if (m.ReplyTo is not null) msg.ReplyTo.Add(MailboxAddress.Parse(m.ReplyTo));
        msg.Subject = m.Subject;

        var body = new BodyBuilder
        {
            HtmlBody = string.IsNullOrEmpty(m.HtmlBody) ? null : m.HtmlBody,
            TextBody = string.IsNullOrEmpty(m.TextBody) ? null : m.TextBody,
        };
        if (body.HtmlBody is null && body.TextBody is null) body.TextBody = "";
        foreach (var a in m.Attachments)
            body.Attachments.Add(a.FileName, a.Content, ContentType.Parse(a.ContentType));
        msg.Body = body.ToMessageBody();
        return msg;
    }

    /// <summary>真正投递:连接 → (有 <c>User</c> 才)认证 → 发送 → 断开。测试 / OAuth2 可覆写。</summary>
    protected virtual async Task DeliverAsync(SmtpClient client, MimeMessage message, CancellationToken cancellationToken)
    {
        await client.ConnectAsync(options.Host!, options.Port, ResolveSocketOptions(), cancellationToken);
        if (!string.IsNullOrWhiteSpace(options.User))
            await client.AuthenticateAsync(options.User, options.Password ?? "", cancellationToken);   // 无 User = 匿名中继,不发 AUTH
        await client.SendAsync(message, cancellationToken);
        await client.DisconnectAsync(true, cancellationToken);
    }
}
