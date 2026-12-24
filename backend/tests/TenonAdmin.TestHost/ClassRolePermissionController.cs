using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.JsonWebTokens;
using TenonAdmin.AspNetCore;
using TenonAdmin.Core;
using TenonAdmin.Services;

namespace TenonAdmin.TestHost;

/// <summary>
/// 消费方外部程序集控制器，锁类级 <c>[RolePermission]</c> 与方法级 <c>[ActiveSession]</c> / <c>[RolePermissionFallback]</c> 的组合语义。
/// </summary>
[ApiController]
[Route("api/v1/sample/class-perm")]
[RolePermission]
public class ClassRolePermissionController(
    IDataScopeContext dataScope,
    IPermissionProvider permissions) : ControllerBase
{
    /// <summary>继承类级 [RolePermission]</summary>
    [HttpGet("restricted")]
    public Result<bool> Restricted() => Result<bool>.Ok(true);

    /// <summary>动作级 [ActiveSession] 覆写类级 [RolePermission]，仍须绑定数据范围并从可授权路由清单排除。</summary>
    [HttpGet("session")]
    [ActiveSession]
    public Result<object> Session() => Result<object>.Ok(new
    {
        isUnrestricted = dataScope.Current.IsUnrestricted,
    });

    /// <summary>
    /// 外部程序集直接标注 public [RolePermissionFallback]，在 [ActiveSession] 之后执行复合权限码校验，
    /// 允许持本路由权限码或 GET:/api/v1/ping 权限码的普通用户访问，同时保留路由在菜单权限清单中可见。
    /// </summary>
    [HttpGet("fallback")]
    [ActiveSession]
    [RolePermissionFallback]
    public async Task<IActionResult> Fallback()
    {
        if (!User.HasClaim(TokenClaimNames.SUPER_ADMIN, "true"))
        {
            var userId = long.Parse(User.FindFirstValue(JwtRegisteredClaimNames.Sub)!);
            var codes = await permissions.GetPermissionCodesAsync(userId, HttpContext.RequestAborted);
            var selfCode = PermissionCode.Build(HttpContext.Request.Method, ControllerContext.ActionDescriptor.AttributeRouteInfo?.Template);
            if (!codes.Contains(selfCode) && !codes.Contains("GET:/api/v1/ping"))
                return StatusCode(StatusCodes.Status403Forbidden, Result<object>.Fail(ErrorCode.NoPermission));
        }

        return Ok(Result<bool>.Ok(true));
    }

    /// <summary>同一动作同时显式标注 [RolePermission] 与 [ActiveSession] 时保持 fail-closed，仍要求权限码且出现在路由清单。</summary>
    [HttpGet("explicit-both")]
    [RolePermission]
    [ActiveSession]
    public Result<bool> ExplicitBoth() => Result<bool>.Ok(true);
}
