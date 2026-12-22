using TenonAdmin.Core;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Services;

/// <summary>
/// <see cref="IMenuService"/> 默认实现。菜单表很小,整表载入内存做树运算(上溯根目录取 ModuleId、
/// 授权叶子的祖先脚手架),避免多次递归查库。授权链复用 <c>RbacPermissionProvider</c> 同款三步短路。
/// </summary>
public class MenuService(
    IRepository<SysUserRole> userRoles,
    IRepository<SysRoleMenu> roleMenus,
    IRepository<SysMenu> menus,
    IRepository<SysModule> modules,
    IRbacService rbac,
    ICacheProvider cache,
    AdminCacheOptions cacheOptions,
    TimeProvider? timeProvider = null) : IMenuService
{
    private static readonly AsyncLocal<RoleExpiryHelper.ExpiryCapture?> CurrentExpiryCapture = new();

    private DateTime NowUtc => (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;

    /// <summary>上溯 ParentId 链到根目录的最大步数(防断链/环)。菜单层级远小于此。</summary>
    private const int WalkGuard = 64;

    /// <summary>
    /// 当前用户启用中且未过期的角色 Id。与 <see cref="RbacPermissionProvider"/> 同口径(停用或过期角色不授码),
    /// 门户模块/菜单树必须同样过滤,否则停用或到期后接口 403、侧栏仍显示入口。
    /// </summary>
    protected virtual async Task<List<long>> ResolveEnabledRoleIdsAsync(long userId)
    {
        var (roleIds, earliest) = await RoleExpiryHelper.GetActiveRolesSnapshotAsync(userRoles, userId, NowUtc);
        RoleExpiryHelper.RecordCapturedExpiry(CurrentExpiryCapture, earliest);
        return roleIds;
    }

    // 门户缓存 TTL:仅作孤儿回收 + 直连改库的兜底(正确性由 CUD 自增 PortalGeneration 保证);复用权限缓存过期配置。
    private TimeSpan? PortalTtl => cacheOptions.PermissionMinutes > 0 ? TimeSpan.FromMinutes(cacheOptions.PermissionMinutes) : null;

    /// <summary>令门户缓存(模块列表 + 菜单树)整体惰性失效——自增代际,旧键不再被读到。菜单/角色-菜单/用户-角色变更后调用。</summary>
    private Task BumpPortalAsync() => cache.IncrementAsync(CacheKeys.PortalGeneration);

    /// <inheritdoc />
    public virtual async Task<IReadOnlyList<ModuleItem>> GetMyModulesAsync(long userId, bool isSuperAdmin)
    {
        if (menus.Db.Ado.Transaction is not null)
            return await ComputeMyModulesAsync(userId, isSuperAdmin);

        var gen = await cache.GetAsync<long>(CacheKeys.PortalGeneration);   // 键缺失 → 0(首代)
        var key = CacheKeys.PortalModules(userId, gen);
        var cached = await cache.GetAsync<List<ModuleItem>>(key);
        if (cached is not null) return cached;                              // 命中(含缓存的空列表,与未缓存可区分)

        if (isSuperAdmin)
        {
            var adminModules = await ComputeMyModulesAsync(userId, true);
            await CachePortalEntryAsync(key, adminModules, true, null);
            return adminModules;
        }

        var (result, earliest) = await RoleExpiryHelper.RunWithExpiryCaptureAsync(
            CurrentExpiryCapture,
            () => ComputeMyModulesAsync(userId, false),
            userRoles,
            userId,
            NowUtc);
        await CachePortalEntryAsync(key, result, false, earliest);
        return result;
    }

    /// <summary>聚合查库计算用户可访问模块(仅缓存未命中时执行)。</summary>
    protected virtual async Task<List<ModuleItem>> ComputeMyModulesAsync(long userId, bool isSuperAdmin)
    {
        var allModules = await modules.AsQueryable().Where(m => m.Enabled == true).OrderBy(m => m.Sort).OrderBy(m => m.Id).ToListAsync();
        if (isSuperAdmin) return allModules.Select(ToItem).ToList();

        var roleIds = await ResolveEnabledRoleIdsAsync(userId);
        if (roleIds.Count == 0) return [];
        var grantedMenuIds = await roleMenus.AsQueryable().Where(x => roleIds.Contains(x.RoleId)).Select(x => x.MenuId).ToListAsync();
        if (grantedMenuIds.Count == 0) return [];

        // 只用启用菜单反推模块访问权:与 RbacPermissionProvider 的生效权限口径一致。
        // 若角色仍关联已停用菜单,它不应继续让用户在门户看到该模块(Permission 本身也不会授出)。
        var byId = (await menus.AsQueryable().Where(m => m.Enabled == true).ToListAsync()).ToDictionary(m => m.Id);
        var accessibleModuleIds = grantedMenuIds
            .Select(id => RootModuleId(id, byId))
            .Where(mid => mid is not null)
            .Select(mid => mid!.Value)
            .ToHashSet();

        return allModules.Where(m => accessibleModuleIds.Contains(m.Id)).Select(ToItem).ToList();
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyList<MenuNode>> GetMyMenuTreeAsync(long userId, bool isSuperAdmin, long moduleId)
    {
        if (menus.Db.Ado.Transaction is not null)
            return await ComputeMyMenuTreeAsync(userId, isSuperAdmin, moduleId);

        var gen = await cache.GetAsync<long>(CacheKeys.PortalGeneration);
        var key = CacheKeys.PortalMenuTree(userId, moduleId, gen);
        var cached = await cache.GetAsync<List<MenuNode>>(key);
        if (cached is not null) return cached;

        if (isSuperAdmin)
        {
            var adminTree = await ComputeMyMenuTreeAsync(userId, true, moduleId);
            await CachePortalEntryAsync(key, adminTree, true, null);
            return adminTree;
        }

        var (result, earliest) = await RoleExpiryHelper.RunWithExpiryCaptureAsync(
            CurrentExpiryCapture,
            () => ComputeMyMenuTreeAsync(userId, false, moduleId),
            userRoles,
            userId,
            NowUtc);
        await CachePortalEntryAsync(key, result, false, earliest);
        return result;
    }

    private async Task CachePortalEntryAsync<T>(string key, T value, bool isSuperAdmin, DateTime? earliestExpiryUtc)
    {
        if (isSuperAdmin)
        {
            await cache.SetAsync(key, value, PortalTtl);
            return;
        }
        var ttl = RoleExpiryHelper.ClampTtl(PortalTtl, earliestExpiryUtc, NowUtc, out var shouldCache);
        if (shouldCache)
            await cache.SetAsync(key, value, ttl);
    }

    /// <summary>聚合查库计算用户在某模块下的菜单树(仅缓存未命中时执行)。</summary>
    protected virtual async Task<List<MenuNode>> ComputeMyMenuTreeAsync(long userId, bool isSuperAdmin, long moduleId)
    {
        var allMenus = await menus.AsQueryable().Where(m => m.Enabled == true).OrderBy(m => m.Sort).OrderBy(m => m.Id).ToListAsync();
        var byId = allMenus.ToDictionary(m => m.Id);

        // 该模块下的节点 = 其根目录 ModuleId == moduleId
        var moduleMenus = allMenus.Where(m => RootModuleId(m.Id, byId) == moduleId).ToList();

        IEnumerable<SysMenu> visible = moduleMenus;
        if (!isSuperAdmin)
        {
            var roleIds = await ResolveEnabledRoleIdsAsync(userId);
            var grantedMenuIds = roleIds.Count == 0
                ? []
                : await roleMenus.AsQueryable().Where(x => roleIds.Contains(x.RoleId)).Select(x => x.MenuId).ToListAsync();

            // 授权叶子 ∪ 其祖先目录(脚手架:让被授权节点在树上有完整的父路径)
            var keep = new HashSet<long>();
            foreach (var id in grantedMenuIds)
            {
                var cur = byId.GetValueOrDefault(id);
                var guard = 0;
                while (cur is not null && guard++ < WalkGuard)
                {
                    if (!keep.Add(cur.Id)) break;          // 已收录,其祖先链亦已收录
                    if (cur.ParentId == 0) break;
                    cur = byId.GetValueOrDefault(cur.ParentId);
                }
            }
            visible = moduleMenus.Where(m => keep.Contains(m.Id));
        }

        // 只保留导航节点(目录/页面);按钮仅承载权限码,不进侧边栏。
        var navNodes = visible.Where(m => m.Type != MenuType.Button).ToList();
        return BuildForest(navNodes);
    }

    // ── 管理端 CRUD ──────────────────────────────────────────────────────

    /// <inheritdoc />
    public virtual async Task<IReadOnlyList<MenuTreeNode>> GetTreeAsync()
    {
        // 管理端要看全量原始菜单(含停用、含按钮),不套门户的授权裁剪;软删仍由全局过滤器隐藏。
        var all = await menus.AsQueryable().OrderBy(m => m.Sort).OrderBy(m => m.Id).ToListAsync();
        return BuildAdminForest(all);
    }

    /// <inheritdoc />
    public virtual async Task<long> CreateAsync(MenuInput input)
    {
        menus.Db.EnsureAfterCommitSupported();
        await EnsureParentValidAsync(null, input.ParentId);
        var entity = ApplyInput(new SysMenu(), input);
        await menus.InsertAsync(entity);   // AOP 补雪花 Id/审计字段
        await menus.Db.RunAfterCommitAsync(BumpPortalAsync);            // 新菜单可能改变门户模块/树 → 门户缓存整体失效
        return entity.Id;
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyList<long>> CreateBatchAsync(MenuBatchCreateInput input)
    {
        if (input.Items is null || input.Items.Count == 0)
            return [];
        menus.Db.EnsureAfterCommitSupported();

        // 在事务写入前通过虚方法逐个校验 ParentId（含顶级 0），保留消费方覆写 EnsureParentValidAsync 的契约。
        foreach (var pid in input.Items.Select(x => x.ParentId).Distinct())
            await EnsureParentValidAsync(null, pid);

        var entities = input.Items.Select(item => ApplyInput(new SysMenu(), item)).ToList();
        await menus.Db.ExecuteInTransactionAsync(async () =>
        {
            foreach (var entity in entities)
                await menus.InsertAsync(entity);
        });

        await menus.Db.RunAfterCommitAsync(BumpPortalAsync);
        return entities.Select(e => e.Id).ToList();
    }

    /// <inheritdoc />
    public virtual async Task UpdateAsync(long id, MenuInput input)
    {
        menus.Db.EnsureAfterCommitSupported();
        var entity = await menus.GetByIdAsync(id);
        AdminException.ThrowIf(entity is null, ErrorCode.MenuNotFound);
        await EnsureParentValidAsync(id, input.ParentId);
        await menus.UpdateAsync(ApplyInput(entity!, input));
        // 权限码/启用态可能已变 → 失效被授该菜单用户的权限缓存,授权改动即时生效(不等 TTL)
        await menus.Db.RunAfterCommitAsync(
            () => rbac.InvalidatePermissionsByMenuAsync(id),
            BumpPortalAsync);   // 标题/启用/父级/所属模块变更也会改门户模块/树 → 门户缓存整体失效
    }

    /// <summary>
    /// 校验目标父节点合法:父必须存在(顶级 ParentId==0 除外);更新时父不得指向自身或自身子孙——
    /// 否则 <see cref="BuildAdminForest"/> 会把成环的节点挂到彼此下、永不成为根,整个子树从管理端树上消失且无从修复
    /// (还会被 <see cref="DeleteAsync"/> 的"有子节点"判据卡死)。菜单表小,整表载入内存上溯判环。
    /// </summary>
    protected virtual async Task EnsureParentValidAsync(long? selfId, long parentId)
    {
        if (parentId == 0) return;   // 顶级目录:无父

        var byId = (await menus.AsQueryable().ToListAsync()).ToDictionary(m => m.Id);
        AdminException.ThrowIf(!byId.ContainsKey(parentId), ErrorCode.MenuInvalidParent);   // 父必须存在
        if (selfId is null) return;   // 新增:节点尚不存在,不可能成环

        // 更新:从新父上溯根,若触达自身则成环(含 parentId==selfId 的自指)——拒绝。
        var cur = byId.GetValueOrDefault(parentId);
        var guard = 0;
        while (cur is not null && guard++ < WalkGuard)
        {
            AdminException.ThrowIf(cur.Id == selfId, ErrorCode.MenuInvalidParent);
            if (cur.ParentId == 0) break;
            cur = byId.GetValueOrDefault(cur.ParentId);
        }
    }

    /// <inheritdoc />
    public virtual async Task DeleteAsync(long id)
    {
        menus.Db.EnsureAfterCommitSupported();
        AdminException.ThrowIf(await menus.GetByIdAsync(id) is null, ErrorCode.MenuNotFound);
        AdminException.ThrowIf(await menus.AsQueryable().AnyAsync(m => m.ParentId == id), ErrorCode.MenuHasChildren);
        // ponytail: 不级联清 sys_role_menu——软删后该菜单被全局过滤器隐藏,其权限码不再聚合、门户不再可见,
        //           悬空关联行无害;需要物理回收再加清理任务。
        await menus.DeleteAsync(id);
        // 悬空的 sys_role_menu 仍在,故删后扇出仍能定位受影响用户,失效其权限缓存(否则最长 TTL 内仍按旧权限)
        await menus.Db.RunAfterCommitAsync(
            () => rbac.InvalidatePermissionsByMenuAsync(id),
            BumpPortalAsync);   // 删菜单会改门户模块/树 → 门户缓存整体失效
    }

    /// <summary>把入参写入实体;<b>ModuleId 仅顶级目录(ParentId==0)保留,子节点强制置空</b>(归属靠上溯解析,不冗余存)。</summary>
    protected virtual SysMenu ApplyInput(SysMenu e, MenuInput input)
    {
        e.ParentId = input.ParentId;
        e.Type = input.Type;
        e.Title = input.Title;
        e.Permission = input.Permission;
        e.Sort = input.Sort;
        e.Enabled = input.Enabled;
        e.ModuleId = input.ParentId == 0 ? input.ModuleId : null;
        e.Path = input.Path;
        e.Component = input.Component;
        e.Icon = input.Icon;
        e.Visible = input.Visible;
        return e;
    }

    /// <summary>按 ParentId 把平铺(已排序)节点拼成森林(管理端全字段节点);父不在集合内的升为根。</summary>
    private static IReadOnlyList<MenuTreeNode> BuildAdminForest(List<SysMenu> nodes)
    {
        var map = nodes.ToDictionary(m => m.Id, ToAdminNode);
        var roots = new List<MenuTreeNode>();
        foreach (var m in nodes)
        {
            var node = map[m.Id];
            if (m.ParentId != 0 && map.TryGetValue(m.ParentId, out var parent))
                parent.Children.Add(node);
            else
                roots.Add(node);
        }
        return roots;
    }

    private static MenuTreeNode ToAdminNode(SysMenu m) => new()
    {
        Id = m.Id, ParentId = m.ParentId, Type = m.Type, Title = m.Title, Permission = m.Permission,
        Sort = m.Sort, Enabled = m.Enabled, ModuleId = m.ModuleId,
        Path = m.Path, Component = m.Component, Icon = m.Icon, Visible = m.Visible,
    };

    /// <summary>上溯 <paramref name="menuId"/> 的 ParentId 链到根目录,返回根目录的 ModuleId(未挂模块或断链为 null)。</summary>
    private static long? RootModuleId(long menuId, IReadOnlyDictionary<long, SysMenu> byId)
    {
        var cur = byId.GetValueOrDefault(menuId);
        var guard = 0;
        while (cur is not null && cur.ParentId != 0 && guard++ < WalkGuard)
        {
            if (!byId.TryGetValue(cur.ParentId, out var parent)) break;
            cur = parent;
        }
        return cur?.ModuleId;
    }

    /// <summary>按 ParentId 把平铺(已排序)节点拼成森林;父不在集合内的节点升为根。</summary>
    private static List<MenuNode> BuildForest(List<SysMenu> nodes)
    {
        var nodeMap = nodes.ToDictionary(m => m.Id, ToNode);
        var roots = new List<MenuNode>();
        foreach (var m in nodes)
        {
            var node = nodeMap[m.Id];
            if (m.ParentId != 0 && nodeMap.TryGetValue(m.ParentId, out var parent))
                parent.Children.Add(node);
            else
                roots.Add(node);
        }
        return roots;
    }

    private static ModuleItem ToItem(SysModule m) => new()
    {
        Id = m.Id, Code = m.Code, Title = m.Title, Icon = m.Icon, DefaultRoute = m.DefaultRoute, Sort = m.Sort,
    };

    private static MenuNode ToNode(SysMenu m) => new()
    {
        Id = m.Id, ParentId = m.ParentId, Type = m.Type, Title = m.Title,
        Path = m.Path, Component = m.Component, Icon = m.Icon, Sort = m.Sort, Visible = m.Visible,
    };
}
