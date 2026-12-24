using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using TenonAdmin.Core;
using TenonAdmin.Services;

namespace TenonAdmin.AspNetCore;

/// <summary>
/// 接口授权标记(设计 §6,沿用旧版模型):<b>无参数、无权限字符串</b>——权限码就是规范化路由。
/// <para>授权管道:未认证 → 401;超管(令牌 sadm claim)→ 放行;
/// 其余取 <see cref="IPermissionProvider"/> 的权限码集合,包含
/// <c>{METHOD}:/{路由模板}</c>(如 <c>GET:/api/v1/ping</c>)才放行,否则 403 + 41001。</para>
/// <para>若控制器类级标注 <c>[RolePermission]</c>,而具体动作级单独标注 <see cref="ActiveSessionAttribute"/>
/// 且未在动作级显式标注 <c>[RolePermission]</c>,则视为动作级覆写,本特性跳过执行并从可授权路由清单排除
/// (除非该动作同时标注 <see cref="RolePermissionFallbackAttribute"/>)。</para>
/// <para>用户业务接口同样只需挂 <c>[RolePermission]</c>,角色-菜单授权界面上勾选路由即完成配权,
/// 代码里永远不出现 <c>"sys:user:add"</c> 之类的魔法字符串。</para>
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public class RolePermissionAttribute : Attribute, IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        // 类级 [RolePermission] + 动作级 [ActiveSession] 时交由动作级 [ActiveSession] 负责会话与数据范围校验。
        if (IsOverriddenByActionActiveSession(context.ActionDescriptor))
            return;

        var user = context.HttpContext.User;
        var services = context.HttpContext.RequestServices;
        var abort = context.HttpContext.RequestAborted;

        // 1. 必须已通过 JWT 认证(令牌缺失/过期/被篡改在认证中间件即被拒)。
        //    401 也套统一信封(40006),与会话失活/框架 challenge 出口一致,前端可读 msgKey(P1-2)。
        if (user.Identity?.IsAuthenticated != true)
        {
            context.Result = new ObjectResult(Result<object>.Fail(ErrorCode.TokenInvalid)) { StatusCode = StatusCodes.Status401Unauthorized };
            return;
        }

        // 2. 会话状态校验(§15 强退即时生效):sid 对应会话被吊销/过期 → 401,超管同样受此约束。
        var sessionId = user.FindFirstValue(TokenClaimNames.SESSION_ID);
        if (string.IsNullOrEmpty(sessionId) || !await services.GetRequiredService<ISessionService>().IsActiveAsync(sessionId))
        {
            context.Result = new ObjectResult(Result<object>.Fail(ErrorCode.TokenInvalid)) { StatusCode = StatusCodes.Status401Unauthorized };
            return;
        }

        // 数据范围载体:本请求后续的 DataEntity 查询由全局过滤器读它(设计 §6)。
        // 在授权阶段(动作执行前)写入,保证查询时已就绪。与 [ActiveSession] 同源,见 DataScopeRequestBinder。
        await DataScopeRequestBinder.BindAsync(context.HttpContext, user, abort);

        if (!await HasPermissionAsync(context.HttpContext, context.ActionDescriptor.AttributeRouteInfo?.Template))
            context.Result = new ObjectResult(Result<object>.Fail(ErrorCode.NoPermission))
            {
                StatusCode = StatusCodes.Status403Forbidden,
            };
    }

    // 调用方须先校验活动会话。超管身份与权限码都沿用同一判断，供资源授权回退使用。
    internal static async Task<bool> HasPermissionAsync(HttpContext context, string? routeTemplate)
    {
        var user = context.User;
        if (user.HasClaim(TokenClaimNames.SUPER_ADMIN, "true")) return true;

        var userId = long.Parse(user.FindFirstValue(JwtRegisteredClaimNames.Sub)!);
        var code = PermissionCode.Build(context.Request.Method, routeTemplate ?? context.Request.Path.Value);
        var codes = await context.RequestServices.GetRequiredService<IPermissionProvider>()
            .GetPermissionCodesAsync(userId, context.RequestAborted);
        return codes.Contains(code);
    }

    internal static bool IsOverriddenByActionActiveSession(ActionDescriptor? descriptor) =>
        HasActionLevelFilter<ActiveSessionAttribute>(descriptor)
        && !HasActionLevelFilter<RolePermissionAttribute>(descriptor);

    internal static bool IsGrantableEndpoint(Endpoint endpoint)
    {
        if (endpoint.Metadata.GetMetadata<RolePermissionFallbackAttribute>() is not null)
            return true;
        if (endpoint.Metadata.GetMetadata<RolePermissionAttribute>() is null)
            return false;
        return !IsOverriddenByActionActiveSession(endpoint.Metadata.GetMetadata<ActionDescriptor>());
    }

    private static bool HasActionLevelFilter<TAttribute>(ActionDescriptor? descriptor)
        where TAttribute : Attribute
    {
        if (descriptor?.FilterDescriptors is { Count: > 0 } filters)
            return filters.Any(f => f.Scope >= FilterScope.Action && f.Filter is TAttribute);
        return descriptor is ControllerActionDescriptor cad
               && cad.MethodInfo.IsDefined(typeof(TAttribute), inherit: true);
    }
}
