using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using TenonAdmin.AspNetCore;
using TenonAdmin.Core;
using TenonAdmin.Services;

namespace TenonAdmin.Mcp;

/// <summary>只修改已启用宿主的个人资料响应，未引用卫星包的宿主不暴露相关入口。</summary>
internal sealed class McpProfileFilter : IResultFilter
{
    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (context.Result is ObjectResult { Value: Result<UserProfile> { Code: 0, Data: { } profile } } result)
            result.Value = Result<UserProfile>.Ok(profile with { McpEnabled = true });
    }

    public void OnResultExecuted(ResultExecutedContext context) { }
}

/// <summary>本人授权管理，仅允许后台网页会话访问。</summary>
[NonController, ApiController, ActiveSession]
[Route("api/v1/personal/mcp")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class PersonalMcpController(IMcpGrantService grants, McpOptions options, ICurrentUser caller) : ControllerBase
{
    [HttpGet]
    public async Task<Result<McpOverview>> Overview(CancellationToken ct) =>
        Result<McpOverview>.Ok(await grants.OverviewAsync(options.ResourceUrl ?? $"{Request.Scheme}://{Request.Host}{Request.PathBase}/mcp", ct));

    [HttpPost, RequireReauth, RequestSizeLimit(32768)]
    public async Task<Result<McpIssuedGrant>> Issue(McpIssueInput input, CancellationToken ct) =>
        Result<McpIssuedGrant>.Ok(await grants.IssueAsync(input, ct));

    [HttpDelete("{id}")]
    public async Task<Result<bool>> Revoke(long id)
    {
        await grants.RevokeAsync(caller.UserId ?? throw new AdminException(ErrorCode.TokenInvalid), id);
        return Result<bool>.Ok(true);
    }
}

/// <summary>后台管理员按目标用户管理授权。逐操作授权并校验目标机构，不能获得令牌原文。</summary>
[NonController, ApiController, RolePermission]
[Route("api/v1/sys/mcp")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class AdminMcpController(IMcpGrantService grants, IMcpAuthorization authorization) : ControllerBase
{
    [HttpGet("{userId}")]
    public async Task<Result<McpGrantInfo[]>> List(long userId)
    {
        await authorization.CheckManagementScopeAsync(userId);
        return Result<McpGrantInfo[]>.Ok(await grants.ListAsync(userId));
    }

    [HttpDelete("{userId}/{id}"), RequireReauth]
    public Task<Result<bool>> Revoke(long userId, long id) => RevokeUserAsync(userId, id);

    [HttpDelete("{userId}"), RequireReauth]
    public Task<Result<bool>> RevokeAll(long userId) => RevokeUserAsync(userId, null);

    private async Task<Result<bool>> RevokeUserAsync(long userId, long? id)
    {
        await authorization.CheckManagementScopeAsync(userId);
        await grants.RevokeAsync(userId, id);
        return Result<bool>.Ok(true);
    }
}
