using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace TenonAdmin.Workflow;

/// <summary>任务到达后的移动端分享凭证自动签发协调器（可替换）。</summary>
public interface IWfMobileAutoDispatcher
{
    Task OnTaskAssignedAsync(
        WfNotifyContext ctx,
        IReadOnlyList<long> userIds,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// 默认自动签发实现：宿主开启 <see cref="MobileApprovalOptions.Enabled"/> 与
/// <see cref="MobileApprovalOptions.AutoIssueOnTaskAssigned"/> 时，逐办理人检查节点开关与个人开关，
/// 仅向同时满足两层条件的办理人签发凭证并经 <see cref="IWfMobileShareDelivery"/> 投递；单个办理人失败不阻断其他人。
/// 通过 <see cref="IServiceProvider"/> 延迟解析 <see cref="IWfMobileApprovalService"/>，打破
/// IWorkflowEngine → IWfMobileAutoDispatcher → IWfMobileApprovalService → IWfTaskService → IWorkflowEngine 的作用域循环依赖。
/// </summary>
public class WfMobileAutoDispatcher(
    WorkflowOptions options,
    IServiceProvider services,
    IWfMobileShareDelivery delivery,
    ILogger<WfMobileAutoDispatcher> logger) : IWfMobileAutoDispatcher
{
    /// <inheritdoc />
    public virtual async Task OnTaskAssignedAsync(
        WfNotifyContext ctx,
        IReadOnlyList<long> userIds,
        CancellationToken cancellationToken = default)
    {
        if (!options.MobileApproval.Enabled
            || !options.MobileApproval.AutoIssueOnTaskAssigned
            || ctx.TaskId is not > 0
            || userIds.Count == 0)
        {
            return;
        }

        if (!MobileApprovalOptions.TryNormalizePublicBaseUrl(options.MobileApproval.PublicBaseUrl, out _))
        {
            logger.LogWarning(
                "工作流移动端自动发码跳过：未配置 TenonAdmin:Workflow:MobileApproval:PublicBaseUrl。InstanceId={InstanceId} TaskId={TaskId}",
                ctx.InstanceId,
                ctx.TaskId.Value);
            return;
        }

        var mobileApproval = services.GetRequiredService<IWfMobileApprovalService>();
        foreach (var userId in userIds.Distinct())
        {
            try
            {
                var eligibility = await mobileApproval.EvaluateEligibilityAsync(
                    ctx.TaskId.Value, userId, cancellationToken);
                if (!eligibility.Eligible)
                    continue;

                var issued = await mobileApproval.IssueAsync(
                    ctx.TaskId.Value,
                    userId,
                    issuedByUserId: null,
                    baseUrlOverride: null,
                    cancellationToken);
                await delivery.DeliverAsync(issued.DeliveryContext, cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "工作流移动端分享自动签发或投递失败。InstanceId={InstanceId} TaskId={TaskId} UserId={UserId}",
                    ctx.InstanceId,
                    ctx.TaskId.Value,
                    userId);
            }
        }
    }
}
