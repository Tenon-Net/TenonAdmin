using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using Microsoft.Extensions.Logging;
using TenonAdmin.Core;

namespace TenonAdmin.Services;

/// <summary>
/// <see cref="IEmailSender"/> 的内置 SMTP 实现(BCL <c>System.Net.Mail</c>,零第三方依赖)。配了
/// <c>TenonAdmin:Email:Host</c> 时由 DI 选中(见 <c>ServicesSetup</c>)。步骤 <c>virtual</c> 可覆写。
/// <para>能力:多主送 / 抄送 / 密送(发送前 Trim、过滤空项、忽略大小写跨列表去重)、发件人显示名、回复地址、
/// 附件、中文主题与附件名(UTF-8)、HTML + 纯文本双视图、单次发信超时;<c>User</c> 为空时跳过 SMTP AUTH(内网匿名中继)。</para>
/// <para>ponytail: 天花板是 BCL <see cref="SmtpClient"/>——支持明文与 STARTTLS,但不支持 465 隐式 TLS、
/// OAuth2 SMTP 与现代认证。465 隐式 TLS 安装可选包 <c>TenonAdmin.Email.MailKit</c>(<c>AddTenonAdminMailKit()</c>);
/// OAuth2 等前置注册自有 <see cref="IEmailSender"/> 即接管(内核不引第三方邮件库)。</para>
/// </summary>
public class SmtpEmailSender(AdminEmailOptions options, ILogger<SmtpEmailSender> logger) : IEmailSender
{
    /// <inheritdoc />
    public virtual Task SendAsync(string to, string subject, string htmlBody, CancellationToken cancellationToken = default)
        => SendAsync(new EmailMessage { To = [to], Subject = subject, HtmlBody = htmlBody }, cancellationToken);

    /// <inheritdoc />
    public virtual async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var m = message.Normalize();   // 校验错误(无主送人等)直接抛给调用方,不当作 SMTP 故障记日志

        using var client = CreateClient();
        using var mail = BuildMailMessage(m);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (options.TimeoutMs > 0) cts.CancelAfter(options.TimeoutMs);

        try
        {
            await DeliverAsync(client, mail, cts.Token);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "SMTP 邮件发送超时({TimeoutMs} ms):{Host}:{Port} | To={To} | {Subject}",
                options.TimeoutMs, options.Host, options.Port, string.Join(", ", m.To), m.Subject);
            throw new TimeoutException($"SMTP 发送超时({options.TimeoutMs} ms):{options.Host}:{options.Port}", ex);
        }
        catch (Exception ex)
        {
            // 发信失败要让调用方知情(不同于日志通道的静默)——但先留一条诊断,便于排 SMTP 配置错。
            logger.LogError(ex, "SMTP 邮件发送失败:To={To} Cc={Cc} | {Subject}",
                string.Join(", ", m.To), string.Join(", ", m.Cc), m.Subject);
            throw;
        }
    }

    /// <summary>创建 SMTP 客户端:<c>User</c> 为空则不设凭据(跳过 AUTH,匿名中继)。</summary>
    protected virtual SmtpClient CreateClient()
    {
        var client = new SmtpClient(options.Host, options.Port)
        {
            DeliveryMethod = SmtpDeliveryMethod.Network,
            UseDefaultCredentials = false,
            EnableSsl = ResolveEnableSsl(),
        };
        if (!string.IsNullOrWhiteSpace(options.User))
            client.Credentials = new NetworkCredential(options.User, options.Password);
        return client;
    }

    /// <summary>
    /// 解析是否启用 STARTTLS:<see cref="SmtpSecurityMode.None"/> → 否;<see cref="SmtpSecurityMode.StartTls"/> → 是;
    /// <see cref="SmtpSecurityMode.Auto"/> → 沿用 <see cref="AdminEmailOptions.EnableSsl"/>(兼容旧配置)。
    /// </summary>
    protected virtual bool ResolveEnableSsl() => options.SecurityMode switch
    {
        SmtpSecurityMode.None => false,
        SmtpSecurityMode.StartTls => true,
        SmtpSecurityMode.SslOnConnect => throw new NotSupportedException(
            "内置 SMTP(System.Net.Mail)不支持 465 隐式 TLS(SecurityMode=SslOnConnect);"
            + "请安装 TenonAdmin.Email.MailKit 并在 AddTenonAdmin() 之前调用 AddTenonAdminMailKit()。"),
        _ => options.EnableSsl,
    };

    /// <summary>把(已规范化的)<see cref="EmailMessage"/> 组装成 <see cref="MailMessage"/>。</summary>
    protected virtual MailMessage BuildMailMessage(EmailMessage m)
    {
        var mail = new MailMessage
        {
            From = string.IsNullOrWhiteSpace(options.FromName)
                ? new MailAddress(options.From)
                : new MailAddress(options.From, options.FromName.Trim(), Encoding.UTF8),
            Subject = m.Subject,
            SubjectEncoding = Encoding.UTF8,
            HeadersEncoding = Encoding.UTF8,
            BodyEncoding = Encoding.UTF8,
        };
        try
        {
            // 逐个 new MailAddress:Collection.Add(string) 会按逗号拆分,这里地址已规范化,不应再拆
            foreach (var a in m.To) mail.To.Add(new MailAddress(a));
            foreach (var a in m.Cc) mail.CC.Add(new MailAddress(a));
            foreach (var a in m.Bcc) mail.Bcc.Add(new MailAddress(a));
            if (m.ReplyTo is not null) mail.ReplyToList.Add(new MailAddress(m.ReplyTo));

            var hasHtml = !string.IsNullOrEmpty(m.HtmlBody);
            var hasText = !string.IsNullOrEmpty(m.TextBody);
            if (hasHtml && hasText)
            {
                mail.Body = m.TextBody!;
                mail.IsBodyHtml = false;
                mail.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(m.HtmlBody!, Encoding.UTF8, MediaTypeNames.Text.Html));
            }
            else if (hasHtml)
            {
                mail.Body = m.HtmlBody!;
                mail.IsBodyHtml = true;
            }
            else
            {
                mail.Body = m.TextBody ?? "";
                mail.IsBodyHtml = false;
            }

            foreach (var a in m.Attachments)
            {
                var attachment = new Attachment(new MemoryStream(a.Content, writable: false), a.FileName, a.ContentType)
                {
                    NameEncoding = Encoding.UTF8,
                };
                mail.Attachments.Add(attachment);
            }
            return mail;
        }
        catch
        {
            mail.Dispose();
            throw;
        }
    }

    /// <summary>真正投递(测试可覆写以截获组装好的报文)。</summary>
    protected virtual Task DeliverAsync(SmtpClient client, MailMessage mail, CancellationToken cancellationToken)
        => client.SendMailAsync(mail, cancellationToken);
}
