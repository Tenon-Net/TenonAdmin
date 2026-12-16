using System.Runtime.ExceptionServices;
using TenonAdmin.Core;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Services;

/// <summary>
/// <see cref="IRbacService"/> 默认实现。关联维护用"整删再插"全量替换语义:
/// 关联行是纯连接数据、无保留价值,故物理删除(走 <c>Db.Deleteable</c> 逃生舱口)而非软删——
/// 免得软删残行既撑大表又撞唯一索引。删+插包在事务里,失效缓存放在事务提交之后。
/// <para>
/// QA36/QA09:角色<b>授权面</b>(菜单挂载、数据范围)是超管专属,越过路由权限之外的强约束——
/// 由 <see cref="EnsureSuperAdmin"/> 兜底;角色<b>指派面</b>(把角色关联到用户)经 <see cref="IRoleGrantPolicy"/>
/// 收口,非超管只能把"可转授"角色授予其数据范围内的用户。两个依赖均尾随可选:未注入(消费者精简子类/
/// 手工构造的旧测试)时不加限制,行为与批次前一致。
/// </para>
/// </summary>
public class RbacService(
    IRepository<SysRole> roles,
    IRepository<SysUser> users,
    IRepository<SysUserRole> userRoles,
    IRepository<SysRoleMenu> roleMenus,
    IRepository<SysRoleDataScope> roleScopes,
    ICacheProvider cache,
    IRoleGrantPolicy? grantPolicy = null,
    ICurrentUser? currentUser = null,
    TimeProvider? timeProvider = null) : IRbacService
{
    private DateTime NowUtc => (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;

    /// <summary>超管专属操作守卫(角色授权面);系统/未认证上下文视为可信,不受限。</summary>
    protected virtual void EnsureSuperAdmin() =>
        AdminException.ThrowIf(
            currentUser is { IsAuthenticated: true, IsSuperAdmin: false },
            ErrorCode.SuperAdminRequired);

    /// <inheritdoc />
    public virtual async Task SetRoleMenusAsync(long roleId, IReadOnlyCollection<long> menuIds)
    {
        EnsureSuperAdmin();   // QA36:角色菜单授权超管专属
        roleMenus.Db.EnsureAfterCommitSupported();
        AdminException.ThrowIf(!await roles.AnyAsync(r => r.Id == roleId), ErrorCode.RoleNotFound);

        var links = menuIds.Distinct().Select(mid => new SysRoleMenu { RoleId = roleId, MenuId = mid }).ToList();
        await ReplaceAsync(
            deleteExisting: () => roleMenus.Db.Deleteable<SysRoleMenu>().Where(x => x.RoleId == roleId).ExecuteCommandAsync(),
            insertNew: links);

        // 授权变了 → 提交后失效所有挂该角色用户的权限缓存(下次请求即按新授权重算)
        var affectedUsers = await userRoles.AsQueryable().Where(x => x.RoleId == roleId).Select(x => x.UserId).ToListAsync();
        await roleMenus.Db.RunAfterCommitAsync(
            () => InvalidatePermissionsAsync(affectedUsers),
            () => cache.IncrementAsync(CacheKeys.PortalGeneration));   // 授权变动改门户模块/菜单树 → 门户缓存整体失效
    }

    /// <inheritdoc />
    public virtual async Task SetRoleMenusBatchAsync(IReadOnlyCollection<SetRoleMenusInput> items)
    {
        EnsureSuperAdmin();   // QA36:角色菜单授权超管专属
        if (items is null || items.Count == 0) return;
        roleMenus.Db.EnsureAfterCommitSupported();

        // 同角色重复传入时以最后一项为准,保持与前端变更合并语义一致。
        var normalized = new Dictionary<long, List<long>>();
        foreach (var item in items)
        {
            if (item is null) continue;
            normalized[item.RoleId] = (item.MenuIds ?? []).Distinct().ToList();
        }
        if (normalized.Count == 0) return;

        var roleIds = normalized.Keys.ToList();
        var existingCount = await roles.AsQueryable().Where(r => roleIds.Contains(r.Id)).CountAsync();
        AdminException.ThrowIf(existingCount != roleIds.Count, ErrorCode.RoleNotFound);

        var allMenuIds = normalized.Values.SelectMany(v => v).Distinct().ToList();
        if (allMenuIds.Count > 0)
        {
            var existingMenuCount = allMenuIds.Count <= 500
                ? await roleMenus.Db.Queryable<SysMenu>().Where(m => allMenuIds.Contains(m.Id)).CountAsync()
                : (await roleMenus.Db.Queryable<SysMenu>().Select(m => m.Id).ToListAsync()).ToHashSet().Intersect(allMenuIds).Count();
            AdminException.ThrowIf(existingMenuCount != allMenuIds.Count, ErrorCode.MenuNotFound);
        }

        var insertLinks = normalized
            .SelectMany(kv => kv.Value.Select(mid => new SysRoleMenu { RoleId = kv.Key, MenuId = mid }))
            .ToList();

        await ReplaceAsync(
            deleteExisting: () => roleMenus.Db.Deleteable<SysRoleMenu>().Where(x => roleIds.Contains(x.RoleId)).ExecuteCommandAsync(),
            insertNew: insertLinks);

        var affectedUsers = (await userRoles.AsQueryable()
            .Where(x => roleIds.Contains(x.RoleId))
            .Select(x => x.UserId)
            .ToListAsync())
            .Distinct()
            .ToList();
        await roleMenus.Db.RunAfterCommitAsync(
            () => InvalidatePermissionsAsync(affectedUsers),
            () => cache.IncrementAsync(CacheKeys.PortalGeneration));
    }

    /// <inheritdoc />
    public virtual async Task SetUserRolesAsync(long userId, IReadOnlyCollection<long> roleIds)
    {
        var nowUtc = NowUtc;
        // 仅传 RoleId 列表（兼容旧调用方）：保留既有未过期角色的 ExpiresAt；
        // 对已过期的绑定拒绝经陈旧 ID 列表静默恢复为永久有效（须显式走 SetUserRoleAssignmentsAsync）。
        var existingByRole = (await userRoles.AsQueryable().Where(x => x.UserId == userId).ToListAsync())
            .ToDictionary(x => x.RoleId, x => x.ExpiresAt);

        var assignments = roleIds
            .Distinct()
            .Select(rid => new UserRoleAssignment
            {
                RoleId = rid,
                ExpiresAt = ResolveLegacyExpiry(existingByRole, rid, nowUtc),
            })
            .ToList();
        await SetUserRoleAssignmentsAsync(userId, assignments);
    }

    /// <inheritdoc />
    public virtual async Task SetUserRoleAssignmentsAsync(long userId, IReadOnlyCollection<UserRoleAssignment> assignments)
    {
        var user = await users.GetByIdAsync(userId);
        AdminException.ThrowIf(user is null, ErrorCode.UserNotFound);

        var nowUtc = NowUtc;
        var byRole = new Dictionary<long, DateTime?>();
        foreach (var item in assignments)
        {
            if (item is null) continue;
            var exp = RoleExpiryHelper.NormalizeUtc(item.ExpiresAt);
            AdminException.ThrowIf(exp is { } dt && dt <= nowUtc, ErrorCode.RoleGrantExpiryInvalid);
            byRole[item.RoleId] = exp;
        }

        // QA36: 新增、已过期重授或延长有效期的角色均须经过转授策略校验，防止非超管把临时授权偷偷延成永久
        var oldByRole = (await userRoles.AsQueryable().Where(x => x.UserId == userId).ToListAsync())
            .ToDictionary(x => x.RoleId, x => x.ExpiresAt);
        var rolesToCheck = byRole
            .Where(kv =>
            {
                var existed = oldByRole.TryGetValue(kv.Key, out var oldExp);
                return RoleExpiryHelper.RequiresDelegationCheck(existed, oldExp, kv.Value, nowUtc);
            })
            .Select(kv => kv.Key)
            .ToList();
        if (grantPolicy is not null && rolesToCheck.Count > 0)
            await grantPolicy.EnsureGrantableAsync(rolesToCheck, userId, user!.OrgId);

        roleMenus.Db.EnsureAfterCommitSupported();
        var links = byRole
            .Select(kv => new SysUserRole { UserId = userId, RoleId = kv.Key, ExpiresAt = kv.Value })
            .ToList();
        await ReplaceAsync(
            deleteExisting: () => userRoles.Db.Deleteable<SysUserRole>().Where(x => x.UserId == userId).ExecuteCommandAsync(),
            insertNew: links);

        // 角色变了 → 提交后失效权限与数据范围缓存及门户代际
        await roleMenus.Db.RunAfterCommitAsync(
            () => InvalidatePermissionsAsync([userId]),
            () => InvalidateScopesAsync([userId]),
            () => cache.IncrementAsync(CacheKeys.PortalGeneration));   // 用户角色变动改其门户模块/菜单树 → 门户缓存整体失效
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyCollection<long>> GetRoleMenuIdsAsync(long roleId) =>
        await roleMenus.AsQueryable().Where(x => x.RoleId == roleId).Select(x => x.MenuId).ToListAsync();

    /// <inheritdoc />
    public virtual async Task<IReadOnlyCollection<long>> GetUserRoleIdsAsync(long userId)
    {
        var nowUtc = NowUtc;
        return await userRoles.AsQueryable()
            .Where(x => x.UserId == userId && (x.ExpiresAt == null || x.ExpiresAt > nowUtc))
            .Select(x => x.RoleId)
            .ToListAsync();
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyList<UserRoleAssignment>> GetUserRoleAssignmentsAsync(long userId)
    {
        var nowUtc = NowUtc;
        return (await userRoles.AsQueryable()
            .Where(x => x.UserId == userId && (x.ExpiresAt == null || x.ExpiresAt > nowUtc))
            .OrderBy(x => x.Id)
            .ToListAsync())
            .Select(x => new UserRoleAssignment
            {
                RoleId = x.RoleId,
                ExpiresAt = RoleExpiryHelper.NormalizeUtc(x.ExpiresAt),
            })
            .ToList();
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyCollection<long>> GetRoleUserIdsAsync(long roleId)
    {
        var nowUtc = NowUtc;
        return await userRoles.AsQueryable()
            .Where(x => x.RoleId == roleId && (x.ExpiresAt == null || x.ExpiresAt > nowUtc))
            .Select(x => x.UserId)
            .ToListAsync();
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyList<RoleUserAssignment>> GetRoleUserAssignmentsAsync(long roleId)
    {
        var nowUtc = NowUtc;
        return (await userRoles.AsQueryable()
            .Where(x => x.RoleId == roleId && (x.ExpiresAt == null || x.ExpiresAt > nowUtc))
            .OrderBy(x => x.Id)
            .ToListAsync())
            .Select(x => new RoleUserAssignment
            {
                UserId = x.UserId,
                ExpiresAt = RoleExpiryHelper.NormalizeUtc(x.ExpiresAt),
            })
            .ToList();
    }

    /// <inheritdoc />
    public virtual async Task SetRoleUsersAsync(long roleId, IReadOnlyCollection<long> userIds)
    {
        var nowUtc = NowUtc;
        var existingByUser = (await userRoles.AsQueryable().Where(x => x.RoleId == roleId).ToListAsync())
            .ToDictionary(x => x.UserId, x => x.ExpiresAt);

        var assignments = userIds
            .Distinct()
            .Select(uid => new RoleUserAssignment
            {
                UserId = uid,
                ExpiresAt = ResolveLegacyExpiry(existingByUser, uid, nowUtc),
            })
            .ToList();
        await SetRoleUserAssignmentsAsync(roleId, assignments);
    }

    /// <inheritdoc />
    public virtual async Task SetRoleUsersWithExplicitAsync(long roleId, IReadOnlyCollection<long> userIds, IReadOnlyCollection<long>? explicitUserIds)
    {
        if (explicitUserIds is null || explicitUserIds.Count == 0)
        {
            await SetRoleUsersAsync(roleId, userIds);
            return;
        }

        var explicitSet = explicitUserIds.ToHashSet();
        var existingByUser = (await userRoles.AsQueryable().Where(x => x.RoleId == roleId).ToListAsync())
            .ToDictionary(x => x.UserId, x => x.ExpiresAt);

        // 若没有任何新勾选用户命中既有计时绑定（含已过期残行），继续走 2 参路径以保留消费方覆写
        if (!existingByUser.Any(kv => kv.Value is not null && explicitSet.Contains(kv.Key)))
        {
            await SetRoleUsersAsync(roleId, userIds);
            return;
        }

        var nowUtc = NowUtc;
        var assignments = userIds
            .Distinct()
            .Select(uid => new RoleUserAssignment
            {
                UserId = uid,
                ExpiresAt = explicitSet.Contains(uid)
                    ? null
                    : ResolveLegacyExpiry(existingByUser, uid, nowUtc),
            })
            .ToList();
        await SetRoleUserAssignmentsAsync(roleId, assignments);
    }

    private static DateTime? ResolveLegacyExpiry(IReadOnlyDictionary<long, DateTime?> existingByKey, long key, DateTime nowUtc)
    {
        if (!existingByKey.TryGetValue(key, out var oldExp)) return null;
        AdminException.ThrowIf(!RoleExpiryHelper.IsActive(oldExp, nowUtc), ErrorCode.RoleGrantExpiryInvalid);
        return RoleExpiryHelper.NormalizeUtc(oldExp);
    }

    /// <inheritdoc />
    public virtual async Task SetRoleUserAssignmentsAsync(long roleId, IReadOnlyCollection<RoleUserAssignment> assignments)
    {
        AdminException.ThrowIf(!await roles.AnyAsync(r => r.Id == roleId), ErrorCode.RoleNotFound);

        var nowUtc = NowUtc;
        var byUser = new Dictionary<long, DateTime?>();
        foreach (var item in assignments)
        {
            if (item is null) continue;
            var exp = RoleExpiryHelper.NormalizeUtc(item.ExpiresAt);
            AdminException.ThrowIf(exp is { } dt && dt <= nowUtc, ErrorCode.RoleGrantExpiryInvalid);
            byUser[item.UserId] = exp;
        }

        var existing = await userRoles.AsQueryable().Where(x => x.RoleId == roleId).ToListAsync();
        var oldByUser = existing.ToDictionary(x => x.UserId, x => x.ExpiresAt);

        // QA36: 新增、已过期重授或延长有效期的用户均须经过转授校验
        var usersToCheck = byUser
            .Where(kv =>
            {
                var existed = oldByUser.TryGetValue(kv.Key, out var oldExp);
                return RoleExpiryHelper.RequiresDelegationCheck(existed, oldExp, kv.Value, nowUtc);
            })
            .Select(kv => kv.Key)
            .ToList();

        if (grantPolicy is not null && usersToCheck.Count > 0)
        {
            var checkedUsers = await users.AsQueryable()
                .Where(u => usersToCheck.Contains(u.Id))
                .Select(u => new { u.Id, u.OrgId })
                .ToListAsync();
            foreach (var u in checkedUsers)
                await grantPolicy.EnsureGrantableAsync([roleId], u.Id, u.OrgId);
        }

        roleMenus.Db.EnsureAfterCommitSupported();
        var links = byUser
            .Select(kv => new SysUserRole { UserId = kv.Key, RoleId = roleId, ExpiresAt = kv.Value })
            .ToList();
        await ReplaceAsync(
            deleteExisting: () => userRoles.Db.Deleteable<SysUserRole>().Where(x => x.RoleId == roleId).ExecuteCommandAsync(),
            insertNew: links);

        var affected = oldByUser.Keys.Union(byUser.Keys).Distinct().ToList();
        await roleMenus.Db.RunAfterCommitAsync(
            () => InvalidatePermissionsAsync(affected),
            () => InvalidateScopesAsync(affected),
            () => cache.IncrementAsync(CacheKeys.PortalGeneration));
    }

    /// <inheritdoc />
    public virtual async Task SetRoleDataScopeAsync(long roleId, DataScopeType scopeType, IReadOnlyCollection<long>? customOrgIds = null)
    {
        EnsureSuperAdmin();   // QA09:数据范围配置超管专属
        roleMenus.Db.EnsureAfterCommitSupported();
        AdminException.ThrowIf(!await roles.AnyAsync(r => r.Id == roleId), ErrorCode.RoleNotFound);

        // 自定义机构仅 Custom 有意义;非 Custom 一律清空,避免残留误导
        var csv = scopeType == DataScopeType.Custom && customOrgIds is { Count: > 0 }
            ? string.Join(',', customOrgIds.Distinct())
            : "";

        var existing = await roleScopes.GetFirstAsync(x => x.RoleId == roleId);
        if (existing is null)
            await roleScopes.InsertAsync(new SysRoleDataScope { RoleId = roleId, ScopeType = scopeType, CustomOrgIds = csv });
        else
        {
            existing.ScopeType = scopeType;
            existing.CustomOrgIds = csv;
            await roleScopes.UpdateAsync(existing);
        }

        var affectedUsers = await userRoles.AsQueryable().Where(x => x.RoleId == roleId).Select(x => x.UserId).ToListAsync();
        await roleMenus.Db.RunAfterCommitAsync(() => InvalidateScopesAsync(affectedUsers));
    }

    /// <inheritdoc />
    public virtual Task<SysRoleDataScope?> GetRoleDataScopeAsync(long roleId) =>
        roleScopes.GetFirstAsync(x => x.RoleId == roleId);

    /// <inheritdoc />
    public virtual async Task InvalidatePermissionsByMenuAsync(long menuId)
    {
        // 菜单 → 授它的角色(sys_role_menu) → 挂这些角色的用户(sys_user_role) → 失效其权限缓存。
        // 菜单 CRUD 低频,过量失效无害(下次请求按新授权重算);软删菜单不清 sys_role_menu,故删后此扇出仍能命中受影响用户。
        roleMenus.Db.EnsureAfterCommitSupported();
        var roleIds = await roleMenus.AsQueryable().Where(x => x.MenuId == menuId).Select(x => x.RoleId).ToListAsync();
        if (roleIds.Count == 0) return;
        var affectedUsers = await userRoles.AsQueryable().Where(x => roleIds.Contains(x.RoleId)).Select(x => x.UserId).ToListAsync();
        await roleMenus.Db.RunAfterCommitAsync(() => InvalidatePermissionsAsync(affectedUsers));
    }

    /// <inheritdoc />
    public virtual async Task InvalidateAllScopesAsync()
    {
        // 机构树结构变更影响"本机构及以下/自定义"范围的解析结果,受影响用户集难以精确圈定(跨角色、跨层级)。
        // ponytail: 机构增改删极低频,直接失效全体用户 scope 最简且正确;若用户量巨大 + Redis 使 N 次删成本显著,
        //           再收窄为"仅 OrgAndChildren/Custom 范围角色所属用户",或改 scope 代际(generation)键做 O(1) 失效。
        roleMenus.Db.EnsureAfterCommitSupported();
        var allUserIds = await users.AsQueryable().Select(u => u.Id).ToListAsync();
        await roleMenus.Db.RunAfterCommitAsync(() => InvalidateScopesAsync(allUserIds));
    }

    /// <inheritdoc />
    public virtual async Task InvalidateByRoleAsync(long roleId)
    {
        roleMenus.Db.EnsureAfterCommitSupported();
        var affectedUsers = await userRoles.AsQueryable().Where(x => x.RoleId == roleId).Select(x => x.UserId).ToListAsync();
        await roleMenus.Db.RunAfterCommitAsync(
            () => InvalidatePermissionsAsync(affectedUsers),
            () => InvalidateScopesAsync(affectedUsers),
            () => cache.IncrementAsync(CacheKeys.PortalGeneration));
    }

    /// <inheritdoc />
    public virtual async Task OnRoleDeletedAsync(long roleId)
    {
        roleMenus.Db.EnsureAfterCommitSupported();
        // 删前圈定受影响用户(下面要失效其权限/数据范围缓存);此刻关联行尚在。
        var affectedUsers = await userRoles.AsQueryable().Where(x => x.RoleId == roleId).Select(x => x.UserId).ToListAsync();

        // 事务内物理删三组关联(纯连接数据、无保留价值,走 Db.Deleteable 逃生舱口;同 ReplaceAsync 语义)。
        await roleMenus.Db.ExecuteInTransactionAsync(async () =>
        {
            await roleMenus.Db.Deleteable<SysUserRole>().Where(x => x.RoleId == roleId).ExecuteCommandAsync();
            await roleMenus.Db.Deleteable<SysRoleMenu>().Where(x => x.RoleId == roleId).ExecuteCommandAsync();
            await roleMenus.Db.Deleteable<SysRoleDataScope>().Where(x => x.RoleId == roleId).ExecuteCommandAsync();
        });

        await roleMenus.Db.RunAfterCommitAsync(
            () => InvalidatePermissionsAsync(affectedUsers),
            () => InvalidateScopesAsync(affectedUsers),
            () => cache.IncrementAsync(CacheKeys.PortalGeneration));
    }

    /// <summary>事务内"整删再插"。任一步失败整体回滚,关联不会处于半更新状态。</summary>
    private async Task ReplaceAsync<TLink>(Func<Task<int>> deleteExisting, List<TLink> insertNew) where TLink : BaseEntity, new()
    {
        await roleMenus.Db.ExecuteInTransactionAsync(async () =>
        {
            await deleteExisting();
            // 分批写入避免多角色大矩阵授权在 SQL Server 上超过 2100 参数上限(200 行 × ~8 列 = ~1600 参数)。
            if (insertNew.Count > 0) await roleMenus.Db.Insertable(insertNew).PageSize(200).ExecuteCommandAsync();
        });
    }

    private Task InvalidatePermissionsAsync(IEnumerable<long> userIds) =>
        InvalidateKeysIndependentlyAsync(userIds, CacheKeys.UserPermissions);

    private Task InvalidateScopesAsync(IEnumerable<long> userIds) =>
        InvalidateKeysIndependentlyAsync(userIds, CacheKeys.UserDataScope);

    private async Task InvalidateKeysIndependentlyAsync(IEnumerable<long> userIds, Func<long, string> keyFactory)
    {
        List<Exception>? failures = null;
        foreach (var uid in userIds.Distinct())
        {
            try
            {
                await cache.RemoveAsync(keyFactory(uid));
            }
            catch (Exception ex)
            {
                failures ??= [];
                failures.Add(ex);
            }
        }

        if (failures is { Count: 1 })
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        if (failures is { Count: > 1 })
            throw new AggregateException("缓存清理期间出现多个异常。", failures);
    }
}
