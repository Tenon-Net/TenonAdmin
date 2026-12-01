namespace TenonAdmin.Core;

/// <summary>
/// 邮件发送通道(设计 §14 投递通道,与 <see cref="ISmsSender"/> 同款抽象)。内核只定义抽象、不带任何第三方邮件库
/// (运行时依赖纪律:仅 SqlSugarCore + Microsoft.*),默认实现仅把邮件写日志(开发期够用);配了 SMTP 主机则用
/// 内置 <c>SmtpEmailSender</c>(BCL <c>System.Net.Mail</c>)。
/// <para>两个发信入口:<see cref="SendAsync(EmailMessage, CancellationToken)"/>(多主送 / 抄送 / 密送 / 附件,推荐)与
/// 旧的单收件人 <see cref="SendAsync(string, string, string, CancellationToken)"/>(保持不变,存量调用方零修改)。</para>
/// <para>实现新通道:旧入口一行转发即可
/// <c>=&gt; SendAsync(new EmailMessage { To = [to], Subject = subject, HtmlBody = htmlBody }, cancellationToken);</c>,
/// 并实现 <see cref="SendAsync(EmailMessage, CancellationToken)"/>。仅实现旧入口的存量实现仍可用:
/// 新入口的默认实现会按主送人逐个调用旧入口;若邮件带抄送 / 密送 / 回复地址 / 附件则抛 <see cref="NotSupportedException"/>。</para>
/// <para>465 隐式 TLS:安装可选包 <c>TenonAdmin.Email.MailKit</c> 并在 <c>AddTenonAdmin()</c> 之前调用
/// <c>AddTenonAdminMailKit()</c>。OAuth2 SMTP / 云厂商 API:实现本接口并在 <c>AddTenonAdmin()</c> 之前注册即接管
/// (TryAdd 前置替换,§5.2):<c>services.AddSingleton&lt;IEmailSender, MyEmailSender&gt;();</c></para>
/// </summary>
public interface IEmailSender
{
    /// <summary>
    /// 发送一封邮件(单收件人,向后兼容入口)。
    /// </summary>
    /// <param name="to">收件人地址</param>
    /// <param name="subject">主题</param>
    /// <param name="htmlBody">正文(HTML;纯文本原样传入亦可)</param>
    /// <param name="cancellationToken">取消令牌</param>
    Task SendAsync(string to, string subject, string htmlBody, CancellationToken cancellationToken = default);

    /// <summary>
    /// 发送一封邮件(多主送 / 抄送 / 密送 / 回复地址 / 附件)。
    /// <para>默认实现仅为兼容只实现旧入口的存量实现:先 <see cref="EmailMessage.Normalize"/>,
    /// 有抄送 / 密送 / 回复地址 / 附件则抛 <see cref="NotSupportedException"/>,否则按主送人逐个调用旧入口。</para>
    /// </summary>
    /// <param name="message">邮件</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <exception cref="ArgumentException">去重后没有有效主送人,或附件非法</exception>
    async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var m = message.Normalize();
        if (m.Cc.Count > 0 || m.Bcc.Count > 0 || m.ReplyTo is not null || m.Attachments.Count > 0)
            throw new NotSupportedException(
                $"{GetType().Name} 仅实现了单收件人 SendAsync(to, subject, htmlBody),不支持抄送/密送/回复地址/附件;"
                + "请实现 SendAsync(EmailMessage, CancellationToken)。");

        var body = string.IsNullOrEmpty(m.HtmlBody) ? m.TextBody ?? "" : m.HtmlBody;
        foreach (var to in m.To)
            await SendAsync(to, m.Subject, body, cancellationToken);
    }
}
