using TenonAdmin.Core;

namespace TenonAdmin.Services;

/// <summary>
/// 角色-菜单授权服务(设计 §6,T1 纵切核心)——维护"用户↔角色""角色↔菜单"两组关联 + 角色数据范围,
/// 并在变更后<b>精确失效受影响用户的权限/数据范围缓存</b>,保证授权改动即时生效。
/// <para>类 public、方法 virtual:接外部权限中心或加自定义规则时继承覆写(设计 §5.3)。</para>
/// </summary>
public interface IRbacService
{
    /// <summary>设置某角色授予的菜单(全量替换)。之后失效所有挂该角色用户的权限缓存。</summary>
    Task SetRoleMenusAsync(long roleId, IReadOnlyCollection<long> menuIds);

    /// <summary>批量设置多个角色授予的菜单(全量替换语义,单事务执行并统一失效相关用户权限缓存)。</summary>
    async Task SetRoleMenusBatchAsync(IReadOnlyCollection<SetRoleMenusInput> items)
    {
        foreach (var item in items)
            await SetRoleMenusAsync(item.RoleId, item.MenuIds);
    }

    /// <summary>设置某用户拥有的角色(全量替换,对保留的未过期角色沿用其既有到期时间)。之后失效该用户的权限缓存。</summary>
    Task SetUserRolesAsync(long userId, IReadOnlyCollection<long> roleIds);

    /// <summary>设置某用户的角色分配（支持每角色独立 UTC 到期时间）；全部替换并按需触发转授校验。</summary>
    Task SetUserRoleAssignmentsAsync(long userId, IReadOnlyCollection<UserRoleAssignment> assignments)
    {
        // 自定义 IRbacService 未覆写限时授权时拒绝悄然丢弃 ExpiresAt（避免临时授权退化为永久提权）
        if (assignments.Any(a => a?.ExpiresAt is not null))
            throw new NotSupportedException("Custom IRbacService must override SetUserRoleAssignmentsAsync to support temporary role expirations.");
        return SetUserRolesAsync(userId, assignments.Where(a => a is not null).Select(a => a.RoleId).ToList());
    }

    /// <summary>取某角色当前授予的菜单 Id 集合</summary>
    Task<IReadOnlyCollection<long>> GetRoleMenuIdsAsync(long roleId);

    /// <summary>取某用户当前未过期的角色 Id 集合</summary>
    Task<IReadOnlyCollection<long>> GetUserRoleIdsAsync(long userId);

    /// <summary>取某用户当前未过期的角色分配明细（含 <c>ExpiresAt</c>）。</summary>
    async Task<IReadOnlyList<UserRoleAssignment>> GetUserRoleAssignmentsAsync(long userId) =>
        (await GetUserRoleIdsAsync(userId)).Select(rid => new UserRoleAssignment { RoleId = rid }).ToList();

    /// <summary>取某角色当前未过期关联的用户 Id 集合</summary>
    Task<IReadOnlyCollection<long>> GetRoleUserIdsAsync(long roleId);

    /// <summary>取某角色当前未过期的用户分配明细（含 <c>ExpiresAt</c>）。</summary>
    async Task<IReadOnlyList<RoleUserAssignment>> GetRoleUserAssignmentsAsync(long roleId) =>
        (await GetRoleUserIdsAsync(roleId)).Select(uid => new RoleUserAssignment { UserId = uid }).ToList();

    /// <summary>设置某角色关联的用户(全量替换,对保留的未过期用户沿用其既有到期时间)。之后失效所有受影响用户的权限+数据范围缓存。</summary>
    Task SetRoleUsersAsync(long roleId, IReadOnlyCollection<long> userIds);

    /// <summary>设置某角色关联的用户（通过 <paramref name="explicitUserIds"/> 区分新显式勾选用户与陈旧保留用户）。</summary>
    Task SetRoleUsersWithExplicitAsync(long roleId, IReadOnlyCollection<long> userIds, IReadOnlyCollection<long>? explicitUserIds) =>
        SetRoleUsersAsync(roleId, userIds);

    /// <summary>设置某角色关联的用户（支持每用户独立 UTC 到期时间）；全部替换并按需触发转授校验。</summary>
    Task SetRoleUserAssignmentsAsync(long roleId, IReadOnlyCollection<RoleUserAssignment> assignments)
    {
        if (assignments.Any(a => a?.ExpiresAt is not null))
            throw new NotSupportedException("Custom IRbacService must override SetRoleUserAssignmentsAsync to support temporary role expirations.");
        return SetRoleUsersAsync(roleId, assignments.Where(a => a is not null).Select(a => a.UserId).ToList());
    }

    /// <summary>设置某角色的数据范围(每角色一条,upsert)。自定义机构仅 <see cref="DataScopeType.Custom"/> 时有意义。
    /// 之后失效所有挂该角色用户的数据范围缓存。</summary>
    Task SetRoleDataScopeAsync(long roleId, DataScopeType scopeType, IReadOnlyCollection<long>? customOrgIds = null);

    /// <summary>取某角色的数据范围配置(未配置返回 null)</summary>
    Task<SysRoleDataScope?> GetRoleDataScopeAsync(long roleId);

    /// <summary>菜单的权限码/启用态变更后,失效"经某角色被授予该菜单"用户的权限缓存(菜单→角色→用户扇出)。</summary>
    Task InvalidatePermissionsByMenuAsync(long menuId);

    /// <summary>机构树结构(增/改父/删)变更后,失效全体用户的数据范围缓存(受影响集难精确圈定,机构变更极低频)。</summary>
    Task InvalidateAllScopesAsync();

    /// <summary>角色启用/禁用态变更后,失效挂该角色的所有用户的权限+数据范围缓存 + 门户代际(不删关联行)。</summary>
    Task InvalidateByRoleAsync(long roleId);

    /// <summary>
    /// 角色被删除后的关联清理:物理删该角色的"用户↔角色/角色↔菜单/角色数据范围"关联行,
    /// 并失效受影响用户的权限/数据范围缓存 + 门户代际。由 <see cref="IRoleService.DeleteAsync"/> 在软删角色本体后调用。
    /// </summary>
    Task OnRoleDeletedAsync(long roleId);
}
