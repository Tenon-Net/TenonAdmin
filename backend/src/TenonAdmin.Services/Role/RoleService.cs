using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Services;

/// <summary>
/// <see cref="IRoleService"/> 默认实现——角色本体是标准字典式 CRUD(照职位范式);
/// 与职位唯一的不同是<b>删除要级联清理关联</b>(用户↔角色 / 角色↔菜单 / 角色数据范围),
/// 这段清理 + 缓存失效逻辑复用 <see cref="IRbacService.OnRoleDeletedAsync"/>(那里已握有关联仓储与缓存)。
/// <para>
/// QA36:角色<b>定义</b>(新增/更新/删除/批量删除)是超管专属操作,越过路由权限之外的强约束——
/// 即便某普通管理员被授予了对应路由权限码,也不能创建/修改/删除角色本体(只能被超管授予"可转授"角色去分配给他人)。
/// <c>currentUser</c> 尾随可选:未注入(消费者精简子类/手工构造的旧测试)时不加限制,行为与批次前一致。
/// </para>
/// </summary>
public class RoleService(IRepository<SysRole> roles, IRbacService rbac, ICurrentUser? currentUser = null) : IRoleService
{
    /// <summary>超管专属操作守卫;系统/未认证上下文(与 <see cref="IDataScopeContext"/> 同一约定)视为可信,不受限。</summary>
    protected virtual void EnsureSuperAdmin() =>
        AdminException.ThrowIf(
            currentUser is { IsAuthenticated: true, IsSuperAdmin: false },
            ErrorCode.SuperAdminRequired);

    /// <inheritdoc />
    public virtual async Task<PagedList<SysRole>> PageAsync(RolePageInput input) =>
        await roles.AsQueryable()
            .WhereIF(!string.IsNullOrEmpty(input.Name), r => r.Name.Contains(input.Name!))
            .OrderBy(r => r.Sort)
            .ToPagedListAsync(input.Current, input.Size);

    /// <inheritdoc />
    public virtual async Task<SysRole> GetAsync(long id)
    {
        var role = await roles.GetByIdAsync(id);
        AdminException.ThrowIf(role is null, ErrorCode.RoleNotFound);
        return role!;
    }

    /// <inheritdoc />
    public virtual async Task<long> AddAsync(RoleInput input)
    {
        EnsureSuperAdmin();   // QA36:角色定义超管专属
        // 编码唯一(库有 idx_sys_role_code 唯一索引):查重纳入软删行,避免撞约束抛原生 500(同职位 P1-10)
        AdminException.ThrowIf(
            await roles.AsQueryable().ClearFilter<ISoftDelete>().AnyAsync(r => r.Code == input.Code),
            ErrorCode.RoleCodeExists);

        var role = new SysRole
        {
            Name = input.Name,
            Code = input.Code,
            Sort = input.Sort,
            Enabled = input.Enabled,
            Remark = input.Remark,
            IsDelegatable = input.IsDelegatable,
        };
        await roles.InsertAsync(role);
        return role.Id;
    }

    /// <inheritdoc />
    public virtual async Task UpdateAsync(long id, RoleInput input)
    {
        EnsureSuperAdmin();   // QA36:角色定义超管专属
        var role = await GetAsync(id);
        AdminException.ThrowIf(
            input.Code != role.Code &&
            await roles.AsQueryable().ClearFilter<ISoftDelete>().AnyAsync(r => r.Code == input.Code && r.Id != id),
            ErrorCode.RoleCodeExists);

        var enabledChanged = input.Enabled != role.Enabled;
        if (enabledChanged)
            roles.Db.EnsureAfterCommitSupported();
        role.Name = input.Name;
        role.Code = input.Code;
        role.Sort = input.Sort;
        role.Enabled = input.Enabled;
        role.Remark = input.Remark;
        role.IsDelegatable = input.IsDelegatable;
        await roles.UpdateAsync(role);

        if (enabledChanged)
            await roles.Db.RunAfterCommitAsync(() => rbac.InvalidateByRoleAsync(id));
    }

    /// <inheritdoc />
    public virtual async Task DeleteAsync(long id)
    {
        EnsureSuperAdmin();   // QA36:角色定义超管专属
        roles.Db.EnsureAfterCommitSupported();
        await GetAsync(id);
        await roles.DeleteAsync(id);
        // 软删不清关联(QA23):角色恢复后关联自动生效;真正清理在回收站 Purge。
        // 必须在最外层事务提交后再失效受影响用户的权限/数据范围缓存，避免批量删提交前并发读回填旧缓存。
        await roles.Db.RunAfterCommitAsync(() => rbac.InvalidateByRoleAsync(id));
    }

    /// <inheritdoc />
    public virtual async Task DeleteBatchAsync(IReadOnlyCollection<long> ids)
    {
        if (ids.Count == 0) return;
        await roles.Db.ExecuteInTransactionAsync(async () =>
        {
            foreach (var id in ids)
                await DeleteAsync(id);
        });
    }

    /// <inheritdoc />
    public virtual async Task<long> CopyAsync(long id, RoleCopyInput? input = null)
    {
        EnsureSuperAdmin();   // QA36:角色定义与复制均属超管专属
        var source = await GetAsync(id);

        // 编码唯一（库有 idx_sys_role_code 唯一索引）：纳入软删行避免撞唯一约束
        var usedCodes = (await roles.AsQueryable().ClearFilter<ISoftDelete>().Select(r => r.Code).ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        string targetCode;
        if (!string.IsNullOrWhiteSpace(input?.Code))
        {
            targetCode = input!.Code!.Trim();
            AdminException.ThrowIf(usedCodes.Contains(targetCode), ErrorCode.RoleCodeExists);
        }
        else
        {
            targetCode = NextUniqueCode(source.Code, usedCodes);
        }

        var targetName = !string.IsNullOrWhiteSpace(input?.Name)
            ? input!.Name!.Trim()
            : BuildCopyName(source.Name);

        var copyMenus = input?.CopyMenus ?? true;
        var copyDataScope = input?.CopyDataScope ?? true;

        var menuIds = copyMenus
            ? (await rbac.GetRoleMenuIdsAsync(id)).Distinct().ToList()
            : [];
        var sourceScope = copyDataScope
            ? await rbac.GetRoleDataScopeAsync(id)
            : null;
        var sourceCustomOrgIds = sourceScope is null ? [] : ParseCustomOrgIds(sourceScope.CustomOrgIds);

        var clone = new SysRole
        {
            Name = targetName,
            Code = targetCode,
            Sort = source.Sort,
            Enabled = source.Enabled,
            Remark = source.Remark,
            IsDelegatable = source.IsDelegatable,
        };

        // 角色本体、菜单授权、数据范围经由 rbac 在单事务内克隆，兼顾 IRbacService 可替换性与全回滚；不复制用户绑定
        roles.Db.EnsureAfterCommitSupported();
        await roles.Db.ExecuteInTransactionAsync(async () =>
        {
            await roles.InsertAsync(clone);
            if (menuIds.Count > 0)
                await rbac.SetRoleMenusAsync(clone.Id, menuIds);
            if (sourceScope is not null)
                await rbac.SetRoleDataScopeAsync(clone.Id, sourceScope.ScopeType, sourceCustomOrgIds);
        });
        return clone.Id;
    }

    private static IReadOnlyCollection<long> ParseCustomOrgIds(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv)) return [];
        var list = new List<long>();
        foreach (var part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (long.TryParse(part, out var orgId))
                list.Add(orgId);
        }
        return list;
    }

    private static string BuildCopyName(string sourceName)
    {
        const string suffix = "-副本";
        const int maxLen = 64;
        if (sourceName.Length + suffix.Length <= maxLen) return sourceName + suffix;
        return sourceName[..Math.Max(0, maxLen - suffix.Length)] + suffix;
    }

    private static string NextUniqueCode(string baseCode, HashSet<string> used)
    {
        const int maxLen = 64;
        static string Fit(string raw, string suffix) =>
            raw.Length + suffix.Length <= maxLen
                ? raw + suffix
                : raw[..Math.Max(0, maxLen - suffix.Length)] + suffix;

        var candidate = Fit(baseCode, "_copy");
        for (var i = 2; used.Contains(candidate); i++)
            candidate = Fit(baseCode, $"_copy{i}");
        used.Add(candidate);
        return candidate;
    }
}
