using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.JsonWebTokens;
using TenonAdmin.AspNetCore;
using TenonAdmin.Core;

namespace TenonAdmin.Workflow;

/// <summary>
/// 移动端免登分享审批匿名入口。
/// URL 路径刻意不含分享令牌，凭证一律经请求头 <c>X-Wf-Share-Token</c> / <c>X-Wf-Share-Unlock</c> 传递，
/// 避免令牌进入反代访问日志与 <c>sys_op_log.Path</c>；决断成功后构造不含 <c>sid</c> 的受限主体，仅供审计记录真实审批人。
/// </summary>
[ApiController]
[Route("api/v1/workflow/mobile")]
[AllowAnonymous]
public class WfMobilePublicController(IWfMobileApprovalService service) : ControllerBase
{
    public const string ShareTokenHeader = "X-Wf-Share-Token";
    public const string UnlockTicketHeader = "X-Wf-Share-Unlock";
    public const string ShareLinkIdClaim = "wf_share_link_id";

    /// <summary>读取分享信封（未解锁仅返回脱敏提示；已解锁按实时状态返回待办卡片或精简回执）。</summary>
    [HttpGet("envelope")]
    public async Task<Result<WfMobileEnvelopeOutput>> Envelope(CancellationToken cancellationToken)
    {
        ApplyNoLeakHeaders();
        var token = Request.Headers[ShareTokenHeader].FirstOrDefault();
        var unlock = Request.Headers[UnlockTicketHeader].FirstOrDefault();
        return Result<WfMobileEnvelopeOutput>.Ok(
            await service.GetEnvelopeAsync(token, unlock, cancellationToken));
    }

    /// <summary>校验 4 位随机提取码并签发浏览器短时解锁票据。</summary>
    [HttpPost("unlock")]
    public async Task<Result<WfMobileUnlockOutput>> Unlock(
        WfMobileUnlockInput input,
        CancellationToken cancellationToken)
    {
        ApplyNoLeakHeaders();
        var token = Request.Headers[ShareTokenHeader].FirstOrDefault();
        return Result<WfMobileUnlockOutput>.Ok(
            await service.UnlockAsync(token, input.AccessCode, cancellationToken));
    }

    /// <summary>凭有效分享令牌与解锁票据提交审批决断（approve / reject / return）。</summary>
    [HttpPost("decide")]
    [OperationLog("移动端分享审批")]
    public async Task<Result<WfMobileEnvelopeOutput>> Decide(
        WfMobileDecideInput input,
        CancellationToken cancellationToken)
    {
        ApplyNoLeakHeaders();
        var token = Request.Headers[ShareTokenHeader].FirstOrDefault();
        var unlock = Request.Headers[UnlockTicketHeader].FirstOrDefault();
        var result = await service.DecideAsync(
            token,
            unlock,
            input,
            (userId, shareLinkId) =>
            {
                // 刻意不写 sid claim：该主体永不可越权通过任何 [ActiveSession] / [RolePermission] 校验。
                var identity = new ClaimsIdentity(
                [
                    new Claim(JwtRegisteredClaimNames.Sub, userId.ToString(CultureInfo.InvariantCulture)),
                    new Claim(ShareLinkIdClaim, shareLinkId.ToString(CultureInfo.InvariantCulture)),
                ],
                "WfShareLink");
                HttpContext.User = new ClaimsPrincipal(identity);
            },
            cancellationToken);
        return Result<WfMobileEnvelopeOutput>.Ok(result);
    }

    private void ApplyNoLeakHeaders()
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["Pragma"] = "no-cache";
        Response.Headers["Referrer-Policy"] = "no-referrer";
    }
}
