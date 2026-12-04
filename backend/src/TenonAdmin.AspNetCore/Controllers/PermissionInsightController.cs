using Microsoft.AspNetCore.Mvc;
using TenonAdmin.Core;
using TenonAdmin.Services;

namespace TenonAdmin.AspNetCore;

/// <summary>
/// 权限洞察、反向溯源与诊断端点（只读分析）。
/// <para>全端点挂 <c>[RolePermission]</c>，同时内部严格执行调用者机构数据范围过滤（QA08）。</para>
/// </summary>
[ApiController]
[Route("api/v1/sys/rbac/insight")]
public class PermissionInsightController(IPermissionInsightService insightService) : ControllerBase
{
    /// <summary>获取权限洞察总览与矩阵底座（模块、菜单树、机构树、角色摘要及健康度指标）。</summary>
    [HttpGet("overview")]
    [RolePermission]
    public async Task<Result<PermissionInsightOverview>> GetOverview(CancellationToken cancellationToken) =>
        Result<PermissionInsightOverview>.Ok(await insightService.GetOverviewAsync(cancellationToken));

    /// <summary>分页检索当前数据范围内可见的用户及角色挂载摘要。</summary>
    [HttpGet("users")]
    [RolePermission]
    public async Task<Result<PagedList<InsightUserItem>>> GetUsers([FromQuery] InsightUserQueryInput input, CancellationToken cancellationToken) =>
        Result<PagedList<InsightUserItem>>.Ok(await insightService.SearchUsersAsync(input, cancellationToken));

    /// <summary>正向透视单个用户的角色权限贡献、机构数据范围命中溯源与诊断结论。</summary>
    [HttpGet("user/{id}")]
    [RolePermission]
    public async Task<Result<UserPermissionTrace>> GetUser(long id, CancellationToken cancellationToken) =>
        Result<UserPermissionTrace>.Ok(await insightService.InspectUserAsync(id, cancellationToken));

    /// <summary>透视单个角色的授权菜单、独占授权项、数据范围与持有者辐射面。</summary>
    [HttpGet("role/{id}")]
    [RolePermission]
    public async Task<Result<RolePermissionTrace>> GetRole(long id, CancellationToken cancellationToken) =>
        Result<RolePermissionTrace>.Ok(await insightService.InspectRoleAsync(id, cancellationToken));

    /// <summary>反向溯源单个菜单/按钮权限：返回授予角色、经启用角色间接持有的生效用户与超管人数。</summary>
    [HttpGet("menu/{id}")]
    [RolePermission]
    public async Task<Result<MenuPermissionTrace>> GetMenu(long id, CancellationToken cancellationToken) =>
        Result<MenuPermissionTrace>.Ok(await insightService.InspectMenuAsync(id, cancellationToken));
}
