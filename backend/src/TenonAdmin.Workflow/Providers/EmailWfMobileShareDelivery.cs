using System.Net;
using Microsoft.Extensions.Logging;
using TenonAdmin.Core;

namespace TenonAdmin.Workflow;

/// <summary>
/// 默认移动端分享投递器：复用内核 <see cref="IEmailSender"/> 发送包含 4 位提取码与专属审批链接的通知邮件。
/// 正文刻意不包含金额与表单明细（防邮件转发或网关扫描泄密），明细仅在输入提取码解锁后呈现。
/// </summary>
public class EmailWfMobileShareDelivery(
    IEmailSender emailSender,
    ILogger<EmailWfMobileShareDelivery> logger) : IWfMobileShareDelivery
{
    /// <inheritdoc />
    public virtual async Task DeliverAsync(
        WfMobileShareDeliveryContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrWhiteSpace(context.AssigneeEmail))
        {
            if (context.IsManualReminder)
            {
                throw WorkflowErrorCode.Exception(
                    WorkflowErrorCode.MobileShareRecipientUnreachable,
                    new Dictionary<string, object?> { ["userId"] = context.UserId });
            }

            logger.LogWarning(
                "工作流移动端分享自动发码跳过：办理人未配置邮箱。InstanceId={InstanceId} TaskId={TaskId} UserId={UserId}",
                context.InstanceId,
                context.TaskId,
                context.UserId);
            return;
        }

        var defName = string.IsNullOrWhiteSpace(context.DefinitionName) ? "审批单" : context.DefinitionName.Trim();
        var subject = $"【待审批】{defName} — 移动端提取码 {context.AccessCode}";
        var expireText = context.ExpiresAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
        var starterText = string.IsNullOrWhiteSpace(context.StarterName) ? "同事" : context.StarterName.Trim();
        var nodeText = string.IsNullOrWhiteSpace(context.NodeName) ? "审批节点" : context.NodeName.Trim();
        var spacedCode = string.Join(' ', context.AccessCode.ToCharArray());

        var html = BuildHtmlBody(defName, starterText, nodeText, context.BusinessKey, spacedCode, context.ShareUrl, expireText);
        var text = BuildTextBody(defName, starterText, nodeText, context.BusinessKey, context.AccessCode, context.ShareUrl, expireText);

        await emailSender.SendAsync(new EmailMessage
        {
            To = [context.AssigneeEmail.Trim()],
            Subject = subject,
            HtmlBody = html,
            TextBody = text,
        }, cancellationToken);
    }

    protected virtual string BuildHtmlBody(
        string definitionName,
        string starterName,
        string nodeName,
        string? businessKey,
        string spacedCode,
        string shareUrl,
        string expireText)
    {
        var encDef = WebUtility.HtmlEncode(definitionName);
        var encStarter = WebUtility.HtmlEncode(starterName);
        var encNode = WebUtility.HtmlEncode(nodeName);
        var encKey = string.IsNullOrWhiteSpace(businessKey) ? "" : $"（单号：{WebUtility.HtmlEncode(businessKey.Trim())}）";
        var encCode = WebUtility.HtmlEncode(spacedCode);
        var encUrl = WebUtility.HtmlEncode(shareUrl);
        var encExpire = WebUtility.HtmlEncode(expireText);

        return $"""
            <div style="font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,sans-serif;max-width:520px;margin:0 auto;padding:24px;color:#1f2937;background:#ffffff;border:1px solid #e5e7eb;border-radius:12px;">
              <h2 style="margin:0 0 12px;font-size:18px;font-weight:600;color:#111827;">有一笔待您审批：{encDef}</h2>
              <p style="margin:0 0 20px;font-size:14px;line-height:1.6;color:#4b5563;">
                发起人：{encStarter} · 当前节点：{encNode}{encKey}
              </p>
              <div style="margin:0 0 20px;padding:18px;background:#f3f4f6;border-radius:10px;text-align:center;">
                <div style="font-size:12px;color:#6b7280;margin-bottom:6px;">审批提取码（切勿转发他人）</div>
                <div style="font-size:30px;font-weight:700;letter-spacing:6px;color:#111827;font-family:ui-monospace,SFMono-Regular,Menlo,monospace;">{encCode}</div>
              </div>
              <div style="text-align:center;margin:24px 0;">
                <a href="{encUrl}" style="display:inline-block;padding:12px 28px;background:#2563eb;color:#ffffff;text-decoration:none;border-radius:8px;font-size:15px;font-weight:600;">前往审批</a>
              </div>
              <p style="margin:0;font-size:12px;line-height:1.5;color:#9ca3af;">
                链接有效期至 {encExpire}，连续输错提取码将自动锁定作废。若按钮无法点击，请复制链接在浏览器打开：{encUrl}
              </p>
            </div>
            """;
    }

    protected virtual string BuildTextBody(
        string definitionName,
        string starterName,
        string nodeName,
        string? businessKey,
        string accessCode,
        string shareUrl,
        string expireText)
    {
        var keyLine = string.IsNullOrWhiteSpace(businessKey) ? "" : $"\n单号：{businessKey.Trim()}";
        return $"""
            有一笔待您审批：{definitionName}
            发起人：{starterName}
            当前节点：{nodeName}{keyLine}
            审批提取码：{accessCode}（切勿转发他人）
            前往审批：{shareUrl}
            链接有效期至：{expireText}
            """;
    }
}
