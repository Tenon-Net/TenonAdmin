namespace TenonAdmin.Core;

/// <summary>邮件附件(内容整体在内存,适合报表/截图等中小文件)</summary>
/// <param name="FileName">附件文件名(支持中文,内置实现以 UTF-8 编码)</param>
/// <param name="Content">附件字节</param>
/// <param name="ContentType">MIME 类型,默认 <c>application/octet-stream</c></param>
public sealed record EmailAttachment(string FileName, byte[] Content, string ContentType = "application/octet-stream");

/// <summary>
/// 一封待发邮件(<see cref="IEmailSender.SendAsync(EmailMessage, CancellationToken)"/> 的入参)。
/// <para>正文:只给 <see cref="HtmlBody"/> 为 HTML 邮件;只给 <see cref="TextBody"/> 为纯文本邮件;
/// 两者都给则发 multipart/alternative 双视图。</para>
/// </summary>
public sealed record EmailMessage
{
    /// <summary>主送人(至少需要一个有效地址)</summary>
    public IReadOnlyList<string> To { get; init; } = [];

    /// <summary>抄送</summary>
    public IReadOnlyList<string> Cc { get; init; } = [];

    /// <summary>密送(不会出现在邮件头里)</summary>
    public IReadOnlyList<string> Bcc { get; init; } = [];

    /// <summary>回复地址(可选)</summary>
    public string? ReplyTo { get; init; }

    /// <summary>主题(支持中文)</summary>
    public string Subject { get; init; } = "";

    /// <summary>HTML 正文</summary>
    public string? HtmlBody { get; init; }

    /// <summary>纯文本正文</summary>
    public string? TextBody { get; init; }

    /// <summary>附件</summary>
    public IReadOnlyList<EmailAttachment> Attachments { get; init; } = [];

    /// <summary>
    /// 规范化并校验:对 To/Cc/Bcc 做 Trim、过滤空项、忽略大小写去重(<b>跨列表</b>去重,优先级 To &gt; Cc &gt; Bcc,
    /// 同一地址不会同时出现在 To 与 Cc);保留首次出现时的大小写。
    /// </summary>
    /// <exception cref="ArgumentException">去重后没有任何主送人,或附件项非法</exception>
    public EmailMessage Normalize()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var to = Clean(To, seen);
        var cc = Clean(Cc, seen);
        var bcc = Clean(Bcc, seen);
        if (to.Count == 0)
            throw new ArgumentException("邮件至少需要一个有效主送人(To):去重并过滤空白后为空。", nameof(To));

        var attachments = Attachments ?? [];
        foreach (var a in attachments)
        {
            if (a is null) throw new ArgumentException("附件列表包含空项。", nameof(Attachments));
            if (string.IsNullOrWhiteSpace(a.FileName)) throw new ArgumentException("附件文件名不能为空。", nameof(Attachments));
            if (a.Content is null) throw new ArgumentException($"附件 {a.FileName} 内容为空引用。", nameof(Attachments));
        }

        return this with
        {
            To = to,
            Cc = cc,
            Bcc = bcc,
            ReplyTo = string.IsNullOrWhiteSpace(ReplyTo) ? null : ReplyTo.Trim(),
            Subject = Subject ?? "",
            Attachments = attachments,
        };
    }

    private static List<string> Clean(IReadOnlyList<string>? source, HashSet<string> seen)
    {
        var result = new List<string>();
        if (source is null) return result;
        foreach (var raw in source)
        {
            var addr = raw?.Trim();
            if (string.IsNullOrEmpty(addr)) continue;
            if (seen.Add(addr)) result.Add(addr);
        }
        return result;
    }
}
