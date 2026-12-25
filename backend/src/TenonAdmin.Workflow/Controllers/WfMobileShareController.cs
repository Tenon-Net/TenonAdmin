using Microsoft.AspNetCore.Mvc;
using TenonAdmin.AspNetCore;
using TenonAdmin.Core;

namespace TenonAdmin.Workflow;

/// <summary>
/// 移动端免登分享审批管理端：个人开关、手动发送（不回显链接/提取码）、监控列表与一键作废。
/// </summary>
[ApiController]
[Route("api/v1/workflow/mobile-share")]
[ActiveSession]
public class WfMobileShareController(
    IWfMobileApprovalService service,
    ICurrentUser currentUser) : ControllerBase
{
    private long CurrentUserId => currentUser.UserId ?? throw new AdminException(ErrorCode.TokenInvalid);

    /// <summary>查询当前用户的手机免登审批开关偏好与宿主启用状态。</summary>
    [HttpGet("preference")]
    public async Task<Result<WfMobileUserPrefOutput>> GetPreference(CancellationToken cancellationToken) =>
        Result<WfMobileUserPrefOutput>.Ok(await service.GetPreferenceAsync(CurrentUserId, cancellationToken));

    /// <summary>更新当前用户的手机免登审批开关偏好。</summary>
    [HttpPut("preference")]
    [OperationLog("更新手机免登审批偏好")]
    public async Task<Result<WfMobileUserPrefOutput>> SetPreference(
        WfMobileUserPrefInput input,
        CancellationToken cancellationToken) =>
        Result<WfMobileUserPrefOutput>.Ok(await service.SetPreferenceAsync(CurrentUserId, input.Enabled, cancellationToken));

    /// <summary>向指定审批人发送移动端审批链接与提取码（发起人/本人/监控管理员可调；绝不回显明文凭证）。</summary>
    [HttpPost("send")]
    [OperationLog("发送移动端审批链接")]
    public async Task<Result<WfMobileShareSendOutput>> Send(
        WfMobileShareSendInput input,
        CancellationToken cancellationToken)
    {
        var requestBaseUrl = Request.Host.HasValue ? $"{Request.Scheme}://{Request.Host}" : null;
        return Result<WfMobileShareSendOutput>.Ok(
            await service.SendAsync(input, CurrentUserId, requestBaseUrl, cancellationToken));
    }

    /// <summary>分页查看分享链接（继承实例机构数据范围）。</summary>
    [HttpGet("page")]
    [RolePermission]
    public async Task<Result<PagedList<WfMobileShareItemOutput>>> Page(
        [FromQuery] WfMobileSharePageInput input,
        CancellationToken cancellationToken) =>
        Result<PagedList<WfMobileShareItemOutput>>.Ok(await service.PageLinksAsync(input, cancellationToken));

    /// <summary>一键作废分享链接（继承实例机构数据范围）。</summary>
    [HttpPost("revoke")]
    [RolePermission]
    [OperationLog("作废移动端审批链接")]
    public async Task<Result<bool>> Revoke(
        WfMobileShareRevokeInput input,
        CancellationToken cancellationToken)
    {
        await service.RevokeAsync(input.Id, CurrentUserId, cancellationToken);
        return Result<bool>.Ok(true);
    }
}
