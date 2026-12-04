using TenonAdmin.Core;

namespace TenonAdmin.Services;

/// <summary>
/// 权限洞察、反向溯源与诊断服务契约。
/// <para>类 public、方法 virtual：消费方可继承扩展或通过前置注册整包替换，遵循内核 TryAdd 可替换契约。</para>
/// </summary>
public interface IPermissionInsightService
{
    /// <summary>获取模块、菜单树、机构树、角色授权矩阵底座及全局健康体检摘要。</summary>
    Task<PermissionInsightOverview> GetOverviewAsync(CancellationToken cancellationToken = default);

    /// <summary>分页检索调用者机构数据范围内可见的用户及其角色挂载摘要。</summary>
    Task<PagedList<InsightUserItem>> SearchUsersAsync(InsightUserQueryInput input, CancellationToken cancellationToken = default);

    /// <summary>正向透视单个用户的角色、菜单/按钮权限贡献、机构数据范围命中来源与诊断结论。</summary>
    Task<UserPermissionTrace> InspectUserAsync(long userId, CancellationToken cancellationToken = default);

    /// <summary>透视单个角色的授权菜单、独占项、数据范围与持有用户影响面。</summary>
    Task<RolePermissionTrace> InspectRoleAsync(long roleId, CancellationToken cancellationToken = default);

    /// <summary>反向溯源单个菜单或按钮权限：返回授予角色、经角色间接持有的生效用户与超管人数。</summary>
    Task<MenuPermissionTrace> InspectMenuAsync(long menuId, CancellationToken cancellationToken = default);
}
