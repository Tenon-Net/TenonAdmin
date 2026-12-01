using Microsoft.Extensions.Logging;
using TenonAdmin.Core;

namespace TenonAdmin.Services;

/// <summary>
/// <see cref="IEmailSender"/> 默认实现:只把邮件写进日志(Information)。
/// <para>这是<b>开发/演示通道</b>——本地跑通全流程不需要任何邮件账号,内容在后端控制台可见。
/// 记录 To / Cc / Bcc / ReplyTo / Subject / 附件数量与明细 / 正文长度(不记录正文本身)。
/// 生产接真实邮件:配 <c>TenonAdmin:Email:Host</c> 用内置 SMTP,或实现 <see cref="IEmailSender"/>
/// 并在 <c>AddTenonAdmin()</c> 前注册即接管(§5.2)。</para>
/// </summary>
public class LoggingEmailSender(ILogger<LoggingEmailSender> logger) : IEmailSender
{
    /// <inheritdoc />
    public virtual Task SendAsync(string to, string subject, string htmlBody, CancellationToken cancellationToken = default)
        => SendAsync(new EmailMessage { To = [to], Subject = subject, HtmlBody = htmlBody }, cancellationToken);

    /// <inheritdoc />
    public virtual Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var m = message.Normalize();   // 与 SMTP 通道同一套校验,开发期就能暴露"无主送人"之类的问题

        logger.LogInformation(
            "[EMAIL] → To={To} | Cc={Cc} | Bcc={Bcc} | ReplyTo={ReplyTo} | Subject={Subject} | AttachmentCount={AttachmentCount} | Attachments={Attachments} | HtmlLength={HtmlLength} | TextLength={TextLength}(日志通道,生产请配 SMTP 或注册真实 IEmailSender)",
            string.Join(", ", m.To),
            string.Join(", ", m.Cc),
            string.Join(", ", m.Bcc),
            m.ReplyTo,
            m.Subject,
            m.Attachments.Count,
            string.Join(", ", m.Attachments.Select(a => $"{a.FileName}({a.Content.Length} B)")),
            m.HtmlBody?.Length ?? 0,
            m.TextBody?.Length ?? 0);
        return Task.CompletedTask;
    }
}
