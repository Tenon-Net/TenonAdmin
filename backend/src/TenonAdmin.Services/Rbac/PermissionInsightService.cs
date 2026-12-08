using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Services;

/// <summary>
/// <see cref="IPermissionInsightService"/> 默认实现：基于现有用户/角色/菜单/机构与数据范围仓储，
/// 实时计算正向用户授权链路、反向菜单/角色溯源以及全局健康度指标，并严格遵循调用者的机构数据范围隔离。
/// </summary>
public class PermissionInsightService(
    IRepository<SysUser> users,
    IRepository<SysRole> roles,
    IRepository<SysMenu> menus,
    IRepository<SysModule> modules,
    IRepository<SysOrg> orgs,
    IRepository<SysUserRole> userRoles,
    IRepository<SysRoleMenu> roleMenus,
    IRepository<SysRoleDataScope> roleScopes,
    IMfaPolicyService? mfaPolicy = null,
    IDataScopeContext? dataScope = null,
    ICurrentUser? currentUser = null,
    TimeProvider? timeProvider = null) : IPermissionInsightService
{
    private const int WalkGuard = 64;
    private const int HolderDisplayLimit = 200;

    private DateTime NowUtc => (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;

    private ISugarQueryable<SysUserRole> ActiveUserRoles(DateTime nowUtc) =>
        userRoles.AsQueryable().Where(ur => ur.ExpiresAt == null || ur.ExpiresAt > nowUtc);

    /// <inheritdoc />
    public virtual async Task<PermissionInsightOverview> GetOverviewAsync(CancellationToken cancellationToken = default)
    {
        var nowUtc = NowUtc;
        var allModules = await modules.AsQueryable().OrderBy(m => m.Sort).OrderBy(m => m.Id).ToListAsync();
        var allMenus = await menus.AsQueryable().OrderBy(m => m.Sort).OrderBy(m => m.Id).ToListAsync();
        var allOrgs = await orgs.AsQueryable().OrderBy(o => o.Sort).OrderBy(o => o.Id).ToListAsync();
        var allRoles = await roles.AsQueryable().OrderBy(r => r.Sort).OrderBy(r => r.Id).ToListAsync();
        var allRoleMenus = await roleMenus.AsQueryable()
            .Select(rm => new RoleMenuPair { RoleId = rm.RoleId, MenuId = rm.MenuId })
            .ToListAsync();
        var allRoleScopes = await roleScopes.AsQueryable().ToListAsync();

        // 仅统计未软删用户（SysUser 带全局 ISoftDelete 过滤器），避免回收站里的历史用户虚增持有数。
        var activeUserRows = await users.AsQueryable()
            .Select(u => new ScopedUserLite
            {
                Id = u.Id,
                OrgId = u.OrgId,
                Enabled = u.Enabled,
                IsSuperAdmin = u.IsSuperAdmin,
            })
            .ToListAsync();

        var validUserIds = activeUserRows.Select(u => u.Id).ToHashSet();
        var validRoleIds = allRoles.Select(r => r.Id).ToHashSet();
        var validMenuIds = allMenus.Select(m => m.Id).ToHashSet();
        var enabledRoleIds = allRoles.Where(r => r.Enabled).Select(r => r.Id).ToHashSet();

        var allUserRoles = activeUserRows.Count == 0
            ? []
            : (await ActiveUserRoles(nowUtc)
                .Select(ur => new UserRolePair { UserId = ur.UserId, RoleId = ur.RoleId })
                .ToListAsync())
                .Where(ur => validUserIds.Contains(ur.UserId) && validRoleIds.Contains(ur.RoleId))
                .ToList();

        var highSensCodes = await ResolveHighSensitivityCodesAsync(cancellationToken);
        var menuById = allMenus.ToDictionary(m => m.Id);
        var enabledActionMenuIds = allMenus
            .Where(m => m.Enabled && m.Type != MenuType.Catalog)
            .Select(m => m.Id)
            .ToHashSet();

        var roleMenuLookup = BuildRoleMenuLookup(allRoleMenus, validMenuIds);
        var roleScopeLookup = allRoleScopes.ToDictionary(s => s.RoleId);
        var menuGrantingRoles = BuildMenuActiveGrantingCount(allRoles, roleMenuLookup, enabledActionMenuIds);

        var menuNodes = allMenus
            .Select(m => ToInsightMenuNode(
                m,
                RootModuleId(m.Id, menuById),
                highSensCodes,
                menuGrantingRoles.GetValueOrDefault(m.Id)))
            .ToList();

        var enabledUserSet = activeUserRows.Where(u => u.Enabled).Select(u => u.Id).ToHashSet();
        var roleHolderStats = allUserRoles
            .GroupBy(ur => ur.RoleId)
            .ToDictionary(
                g => g.Key,
                g => (
                    Total: g.Select(x => x.UserId).Distinct().Count(),
                    Active: g.Select(x => x.UserId).Distinct().Count(uid => enabledUserSet.Contains(uid))));

        var roleSummaries = allRoles
            .Select(r =>
            {
                var menuIds = roleMenuLookup.GetValueOrDefault(r.Id) ?? [];
                var exclusiveCount = r.Enabled
                    ? menuIds.Count(mid => enabledActionMenuIds.Contains(mid) && menuGrantingRoles.GetValueOrDefault(mid) == 1)
                    : 0;
                roleHolderStats.TryGetValue(r.Id, out var holders);
                return ToInsightRoleSummary(r, roleScopeLookup.GetValueOrDefault(r.Id), menuIds, exclusiveCount, holders.Total, holders.Active);
            })
            .ToList();

        // 用户维度健康度按调用者数据范围统计，避免越权汇总未授权分支机构人员数。
        var scopedUsers = FilterInScope(activeUserRows).ToList();
        var activeRolesByUser = allUserRoles
            .Where(ur => enabledRoleIds.Contains(ur.RoleId))
            .GroupBy(ur => ur.UserId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.RoleId).Distinct().Count());

        var usersWithoutRoleCount = scopedUsers.Count(u =>
            u.Enabled && !u.IsSuperAdmin && activeRolesByUser.GetValueOrDefault(u.Id) == 0);
        var overlapUsersCount = scopedUsers.Count(u =>
            u.Enabled && activeRolesByUser.GetValueOrDefault(u.Id) >= 3);

        var nonSuperActiveRoleGrantMenuIds = allRoles
            .Where(r => r.Enabled)
            .SelectMany(r => roleMenuLookup.GetValueOrDefault(r.Id) ?? [])
            .ToHashSet();

        var health = new InsightHealthSummary
        {
            UnusedRoleIds = roleSummaries.Where(r => r.Enabled && r.HolderCount == 0).Select(r => r.Id).ToList(),
            OrphanMenuIds = menuNodes.Where(m => m.Enabled && m.Type != MenuType.Catalog && m.GrantingRoleCount == 0).Select(m => m.Id).ToList(),
            ButtonsWithoutPermissionIds = menuNodes.Where(m => m.Enabled && m.Type == MenuType.Button && string.IsNullOrWhiteSpace(m.Permission)).Select(m => m.Id).ToList(),
            UsersWithoutRoleCount = usersWithoutRoleCount,
            OverlapUsersCount = overlapUsersCount,
            HighSensitivityMenuIds = menuNodes
                .Where(m => m.Enabled && m.IsHighSensitivity && nonSuperActiveRoleGrantMenuIds.Contains(m.Id))
                .Select(m => m.Id)
                .ToList(),
            SuperAdminCount = activeUserRows.Count(u => u.Enabled && u.IsSuperAdmin),
        };

        return new PermissionInsightOverview
        {
            Modules = allModules.Select(m => new InsightModuleNode
            {
                Id = m.Id,
                Code = m.Code,
                Title = m.Title,
                Icon = m.Icon,
                Sort = m.Sort,
                Enabled = m.Enabled,
            }).ToList(),
            Menus = menuNodes,
            Orgs = allOrgs.Select(o => new InsightOrgNode
            {
                Id = o.Id,
                ParentId = o.ParentId,
                Name = o.Name,
                Code = o.Code,
                Sort = o.Sort,
                Enabled = o.Enabled,
            }).ToList(),
            Roles = roleSummaries,
            Health = health,
        };
    }

    /// <inheritdoc />
    public virtual async Task<PagedList<InsightUserItem>> SearchUsersAsync(InsightUserQueryInput input, CancellationToken cancellationToken = default)
    {
        var nowUtc = NowUtc;
        var allRoles = await roles.AsQueryable().OrderBy(r => r.Sort).OrderBy(r => r.Id).ToListAsync();
        var enabledRoleIds = allRoles.Where(r => r.Enabled).Select(r => r.Id).ToHashSet();
        var disabledRoleIds = allRoles.Where(r => !r.Enabled).Select(r => r.Id).ToHashSet();
        var validRoleIds = allRoles.Select(r => r.Id).ToHashSet();

        var roleHolders = input.RoleId is long filterRoleId
            ? await ActiveUserRoles(nowUtc).Where(x => x.RoleId == filterRoleId).Select(x => x.UserId).ToListAsync()
            : null;
        if (roleHolders is { Count: 0 })
            return EmptyPage(input);

        var query = BuildScopedUserQuery(input, roleHolders is { Count: <= 500 } ? roleHolders : null);
        var mode = (input.Filter ?? "all").Trim();

        List<UserRowProj> pageRows;
        int total;
        var current = Math.Max(1, input.Current);
        var size = Math.Clamp(input.Size <= 0 ? 20 : input.Size, 1, 200);

        if (string.Equals(mode, "all", StringComparison.OrdinalIgnoreCase) && (roleHolders is null || roleHolders.Count <= 500))
        {
            var paged = await query.OrderBy(u => u.Id).ToPagedListAsync(current, size);
            pageRows = paged.Items.ToList();
            total = paged.Total;
            current = paged.Current;
            size = paged.Size;
        }
        else
        {
            // "noRole" / "overlap" 或超大角色持有集合走一次轻量投影并在内存精确分页，避免 4 方言 IN 列表超限或子查询差异。
            var candidateRows = await query.OrderBy(u => u.Id).ToListAsync();
            if (candidateRows.Count == 0)
                return EmptyPage(input);

            var roleSetFilter = roleHolders is { Count: > 500 } ? roleHolders.ToHashSet() : null;
            List<UserRolePair> candidateLinks;
            if (candidateRows.Count <= 500)
            {
                var candidateIds = candidateRows.Select(u => u.Id).ToList();
                candidateLinks = (await ActiveUserRoles(nowUtc)
                    .Where(ur => candidateIds.Contains(ur.UserId))
                    .Select(ur => new UserRolePair { UserId = ur.UserId, RoleId = ur.RoleId })
                    .ToListAsync())
                    .Where(ur => validRoleIds.Contains(ur.RoleId))
                    .ToList();
            }
            else
            {
                var candidateIdSet = candidateRows.Select(u => u.Id).ToHashSet();
                candidateLinks = (await ActiveUserRoles(nowUtc)
                    .Select(ur => new UserRolePair { UserId = ur.UserId, RoleId = ur.RoleId })
                    .ToListAsync())
                    .Where(ur => candidateIdSet.Contains(ur.UserId) && validRoleIds.Contains(ur.RoleId))
                    .ToList();
            }

            var activeRoleCountByUser = candidateLinks
                .Where(ur => enabledRoleIds.Contains(ur.RoleId))
                .GroupBy(ur => ur.UserId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.RoleId).Distinct().Count());

            IEnumerable<UserRowProj> filtered = candidateRows;
            if (roleSetFilter is not null)
                filtered = filtered.Where(u => roleSetFilter.Contains(u.Id));
            if (string.Equals(mode, "noRole", StringComparison.OrdinalIgnoreCase))
                filtered = filtered.Where(u => u.Enabled && !u.IsSuperAdmin && activeRoleCountByUser.GetValueOrDefault(u.Id) == 0);
            else if (string.Equals(mode, "overlap", StringComparison.OrdinalIgnoreCase))
                filtered = filtered.Where(u => u.Enabled && activeRoleCountByUser.GetValueOrDefault(u.Id) >= 3);

            var list = filtered.ToList();
            total = list.Count;
            pageRows = list.Skip((current - 1) * size).Take(size).ToList();
        }

        var items = await HydrateInsightUsersAsync(pageRows, enabledRoleIds, disabledRoleIds);
        return new PagedList<InsightUserItem>
        {
            Current = current,
            Size = size,
            Total = total,
            Items = items,
        };
    }

    /// <inheritdoc />
    public virtual async Task<UserPermissionTrace> InspectUserAsync(long userId, CancellationToken cancellationToken = default)
    {
        var user = await users.GetByIdAsync(userId);
        AdminException.ThrowIf(user is null, ErrorCode.UserNotFound);
        ValidateUserInScope(user!);

        var allRoles = await roles.AsQueryable().OrderBy(r => r.Sort).OrderBy(r => r.Id).ToListAsync();
        var allMenus = await menus.AsQueryable().ToListAsync();
        var allOrgs = await orgs.AsQueryable().ToListAsync();
        var allRoleMenus = await roleMenus.AsQueryable()
            .Select(rm => new RoleMenuPair { RoleId = rm.RoleId, MenuId = rm.MenuId })
            .ToListAsync();
        var allRoleScopes = await roleScopes.AsQueryable().ToListAsync();

        var nowUtc = NowUtc;
        var userLinks = await ActiveUserRoles(nowUtc).Where(ur => ur.UserId == userId).ToListAsync();
        var expiryByRoleId = new Dictionary<long, DateTime?>();
        foreach (var l in userLinks)
            expiryByRoleId[l.RoleId] = RoleExpiryHelper.NormalizeUtc(l.ExpiresAt);
        var roleById = allRoles.ToDictionary(r => r.Id);
        var attachedRoles = userLinks
            .Select(ur => ur.RoleId)
            .Distinct()
            .Where(roleById.ContainsKey)
            .Select(rid => roleById[rid])
            .OrderBy(r => r.Sort)
            .ThenBy(r => r.Id)
            .ToList();

        var validMenuIds = allMenus.Select(m => m.Id).ToHashSet();
        var enabledActionMenuIds = allMenus.Where(m => m.Enabled && m.Type != MenuType.Catalog).Select(m => m.Id).ToHashSet();
        var menuById = allMenus.ToDictionary(m => m.Id);
        var roleMenuLookup = BuildRoleMenuLookup(allRoleMenus, validMenuIds);
        var roleScopeLookup = allRoleScopes.ToDictionary(s => s.RoleId);

        // 统计用户身上"已启用角色"中每个生效动作菜单被几条角色覆盖，用来反推"独家贡献"菜单。
        var activeRoles = attachedRoles.Where(r => r.Enabled).ToList();
        var userMenuHitCount = new Dictionary<long, int>();
        foreach (var r in activeRoles)
        {
            foreach (var mid in (roleMenuLookup.GetValueOrDefault(r.Id) ?? []).Where(enabledActionMenuIds.Contains))
                userMenuHitCount[mid] = userMenuHitCount.GetValueOrDefault(mid) + 1;
        }

        var roleDetails = attachedRoles.Select(r =>
        {
            var granted = roleMenuLookup.GetValueOrDefault(r.Id) ?? [];
            var exclusive = r.Enabled
                ? granted.Where(mid => enabledActionMenuIds.Contains(mid) && userMenuHitCount.GetValueOrDefault(mid) == 1).ToList()
                : [];
            var scope = roleScopeLookup.GetValueOrDefault(r.Id);
            return new InsightUserRoleDetail
            {
                RoleId = r.Id,
                Name = r.Name,
                Code = r.Code,
                Enabled = r.Enabled,
                IsDelegatable = r.IsDelegatable,
                ExpiresAt = expiryByRoleId.GetValueOrDefault(r.Id),
                ScopeType = scope?.ScopeType,
                CustomOrgIds = scope is { ScopeType: DataScopeType.Custom } ? ParseOrgIds(scope.CustomOrgIds) : [],
                GrantedMenuIds = granted,
                ExclusiveMenuIds = exclusive,
            };
        }).ToList();

        var assignedMenuIds = user!.IsSuperAdmin
            ? enabledActionMenuIds.OrderBy(id => id).ToList()
            : userMenuHitCount.Keys.OrderBy(id => id).ToList();
        var effectiveMenuIds = user.Enabled ? assignedMenuIds : [];

        var secondaryOrgIds = await users.Db.Queryable<SysUserOrg>()
            .Where(uo => uo.UserId == userId)
            .Select(uo => uo.OrgId)
            .ToListAsync();

        var (isUnrestricted, includeSelf, orgHits) = ComputeOrgScopeAttribution(user, secondaryOrgIds, activeRoles, roleScopeLookup, allOrgs);

        var orgName = user.OrgId is long oid
            ? allOrgs.FirstOrDefault(o => o.Id == oid)?.Name
            : null;

        var userItem = new InsightUserItem
        {
            Id = user.Id,
            Account = user.Account,
            Name = user.Name,
            OrgId = user.OrgId,
            OrgName = orgName,
            Enabled = user.Enabled,
            IsSuperAdmin = user.IsSuperAdmin,
            ActiveRoleIds = activeRoles.Select(r => r.Id).ToList(),
            DisabledRoleIds = attachedRoles.Where(r => !r.Enabled).Select(r => r.Id).ToList(),
        };

        var diagnostics = BuildUserDiagnostics(userItem, roleDetails, assignedMenuIds, isUnrestricted, menuById);

        return new UserPermissionTrace
        {
            User = userItem,
            Roles = roleDetails,
            EffectiveMenuIds = effectiveMenuIds,
            AssignedMenuIds = assignedMenuIds,
            IsScopeUnrestricted = isUnrestricted,
            IncludeSelf = includeSelf,
            VisibleOrgIds = isUnrestricted ? [] : orgHits.Select(h => h.OrgId).ToList(),
            OrgHits = orgHits,
            Diagnostics = diagnostics,
        };
    }

    /// <inheritdoc />
    public virtual async Task<RolePermissionTrace> InspectRoleAsync(long roleId, CancellationToken cancellationToken = default)
    {
        var role = await roles.GetByIdAsync(roleId);
        AdminException.ThrowIf(role is null, ErrorCode.RoleNotFound);

        var allRoles = await roles.AsQueryable().OrderBy(r => r.Sort).OrderBy(r => r.Id).ToListAsync();
        var allMenus = await menus.AsQueryable().ToListAsync();
        var allRoleMenus = await roleMenus.AsQueryable()
            .Select(rm => new RoleMenuPair { RoleId = rm.RoleId, MenuId = rm.MenuId })
            .ToListAsync();
        var roleScope = await roleScopes.GetFirstAsync(x => x.RoleId == roleId);

        var validMenuIds = allMenus.Select(m => m.Id).ToHashSet();
        var enabledActionMenuIds = allMenus.Where(m => m.Enabled && m.Type != MenuType.Catalog).Select(m => m.Id).ToHashSet();
        var menuById = allMenus.ToDictionary(m => m.Id);
        var roleMenuLookup = BuildRoleMenuLookup(allRoleMenus, validMenuIds);
        var menuGrantingRoles = BuildMenuActiveGrantingCount(allRoles, roleMenuLookup, enabledActionMenuIds);

        var grantedIds = roleMenuLookup.GetValueOrDefault(roleId) ?? [];
        var exclusiveIds = role!.Enabled
            ? grantedIds.Where(mid => enabledActionMenuIds.Contains(mid) && menuGrantingRoles.GetValueOrDefault(mid) == 1).ToList()
            : [];

        var nowUtc = NowUtc;
        var holderIds = (await ActiveUserRoles(nowUtc)
            .Where(ur => ur.RoleId == roleId)
            .Select(ur => ur.UserId)
            .ToListAsync())
            .Distinct()
            .ToList();

        var holderRows = holderIds.Count == 0
            ? []
            : await LoadUsersByIdsAsync(holderIds);
        var totalHolders = holderRows.Count;
        var activeHolderCount = holderRows.Count(u => u.Enabled);

        var scopedHolders = FilterInScope(holderRows).ToList();
        var hiddenHolderCount = totalHolders - scopedHolders.Count;
        var visibleRows = scopedHolders.Take(HolderDisplayLimit).ToList();

        var enabledRoleIds = allRoles.Where(r => r.Enabled).Select(r => r.Id).ToHashSet();
        var disabledRoleIds = allRoles.Where(r => !r.Enabled).Select(r => r.Id).ToHashSet();
        var holders = await HydrateInsightUsersAsync(visibleRows, enabledRoleIds, disabledRoleIds);

        var summary = ToInsightRoleSummary(role, roleScope, grantedIds, exclusiveIds.Count, totalHolders, activeHolderCount);
        var diagnostics = BuildRoleDiagnostics(summary, exclusiveIds, hiddenHolderCount, menuById);

        return new RolePermissionTrace
        {
            Role = summary,
            ExclusiveMenuIds = exclusiveIds,
            Holders = holders,
            TotalHolderCount = totalHolders,
            HiddenHolderCount = hiddenHolderCount,
            Diagnostics = diagnostics,
        };
    }

    /// <inheritdoc />
    public virtual async Task<MenuPermissionTrace> InspectMenuAsync(long menuId, CancellationToken cancellationToken = default)
    {
        var target = await menus.GetByIdAsync(menuId);
        AdminException.ThrowIf(target is null, ErrorCode.MenuNotFound);

        var allModules = await modules.AsQueryable().ToListAsync();
        var allMenus = await menus.AsQueryable().ToListAsync();
        var allRoles = await roles.AsQueryable().OrderBy(r => r.Sort).OrderBy(r => r.Id).ToListAsync();
        var allRoleMenus = await roleMenus.AsQueryable()
            .Select(rm => new RoleMenuPair { RoleId = rm.RoleId, MenuId = rm.MenuId })
            .ToListAsync();
        var allRoleScopes = await roleScopes.AsQueryable().ToListAsync();

        var validRoleIds = allRoles.Select(r => r.Id).ToHashSet();
        var validMenuIds = allMenus.Select(m => m.Id).ToHashSet();
        var enabledRoleIds = allRoles.Where(r => r.Enabled).Select(r => r.Id).ToHashSet();
        var disabledRoleIds = allRoles.Where(r => !r.Enabled).Select(r => r.Id).ToHashSet();

        var grantingRoleIds = allRoleMenus
            .Where(rm => rm.MenuId == menuId && validRoleIds.Contains(rm.RoleId))
            .Select(rm => rm.RoleId)
            .ToHashSet();

        // 仅按授予该菜单的角色筛选用户关联与用户投影，避免菜单反查全表加载全库用户。
        var superAdminCount = await users.AsQueryable()
            .Where(u => u.Enabled == true && u.IsSuperAdmin == true)
            .CountAsync();

        var nowUtc = NowUtc;
        List<UserRolePair> grantingLinks;
        if (grantingRoleIds.Count == 0)
        {
            grantingLinks = [];
        }
        else if (grantingRoleIds.Count <= 500)
        {
            var grantingRoleIdList = grantingRoleIds.ToList();
            grantingLinks = await ActiveUserRoles(nowUtc)
                .Where(ur => grantingRoleIdList.Contains(ur.RoleId))
                .Select(ur => new UserRolePair { UserId = ur.UserId, RoleId = ur.RoleId })
                .ToListAsync();
        }
        else
        {
            grantingLinks = (await ActiveUserRoles(nowUtc)
                .Select(ur => new UserRolePair { UserId = ur.UserId, RoleId = ur.RoleId })
                .ToListAsync())
                .Where(ur => grantingRoleIds.Contains(ur.RoleId))
                .ToList();
        }

        var holderUserIds = grantingLinks.Select(x => x.UserId).Distinct().ToList();
        var holderRows = holderUserIds.Count == 0
            ? []
            : await LoadUsersByIdsAsync(holderUserIds);

        var validUserIds = holderRows.Select(u => u.Id).ToHashSet();
        var enabledUserIds = holderRows.Where(u => u.Enabled).Select(u => u.Id).ToHashSet();
        var allLinks = grantingLinks
            .Where(ur => validUserIds.Contains(ur.UserId))
            .ToList();

        var highSensCodes = await ResolveHighSensitivityCodesAsync(cancellationToken);
        var menuById = allMenus.ToDictionary(m => m.Id);
        var enabledActionMenuIds = allMenus.Where(m => m.Enabled && m.Type != MenuType.Catalog).Select(m => m.Id).ToHashSet();
        var roleMenuLookup = BuildRoleMenuLookup(allRoleMenus, validMenuIds);
        var roleScopeLookup = allRoleScopes.ToDictionary(s => s.RoleId);
        var menuGrantingRoles = BuildMenuActiveGrantingCount(allRoles, roleMenuLookup, enabledActionMenuIds);

        var roleHolderStats = allLinks
            .GroupBy(ur => ur.RoleId)
            .ToDictionary(
                g => g.Key,
                g => (
                    Total: g.Select(x => x.UserId).Distinct().Count(),
                    Active: g.Select(x => x.UserId).Distinct().Count(uid => enabledUserIds.Contains(uid))));

        var grantingRoles = allRoles
            .Where(r => grantingRoleIds.Contains(r.Id))
            .Select(r =>
            {
                var rMenus = roleMenuLookup.GetValueOrDefault(r.Id) ?? [];
                var exclCount = r.Enabled
                    ? rMenus.Count(mid => enabledActionMenuIds.Contains(mid) && menuGrantingRoles.GetValueOrDefault(mid) == 1)
                    : 0;
                roleHolderStats.TryGetValue(r.Id, out var holders);
                return ToInsightRoleSummary(r, roleScopeLookup.GetValueOrDefault(r.Id), rMenus, exclCount, holders.Total, holders.Active);
            })
            .ToList();

        // 有效持有用户 = 节点本身已启用且非目录 ∩ 启用中的用户 ∩ 挂靠了"已启用且授出了本节点"的角色。
        var isActionEnabled = target!.Enabled && target.Type != MenuType.Catalog;
        var activeGrantingRoleIds = isActionEnabled
            ? grantingRoles.Where(r => r.Enabled).Select(r => r.Id).ToHashSet()
            : [];
        var effectiveHolderIds = isActionEnabled
            ? allLinks
                .Where(ur => activeGrantingRoleIds.Contains(ur.RoleId))
                .Select(ur => ur.UserId)
                .Where(enabledUserIds.Contains)
                .ToHashSet()
            : [];

        var activeHoldersAll = holderRows.Where(u => effectiveHolderIds.Contains(u.Id)).OrderBy(u => u.Id).ToList();
        var scopedHolders = FilterInScope(activeHoldersAll).ToList();
        var hiddenHolderCount = activeHoldersAll.Count - scopedHolders.Count;
        var visibleRows = scopedHolders.Take(HolderDisplayLimit).ToList();
        var holders = await HydrateInsightUsersAsync(visibleRows, enabledRoleIds, disabledRoleIds);

        var rootModuleId = RootModuleId(target.Id, menuById);
        var node = ToInsightMenuNode(target, rootModuleId, highSensCodes, activeGrantingRoleIds.Count);
        var breadcrumb = BuildMenuBreadcrumb(target, menuById, allModules.ToDictionary(m => m.Id));
        var diagnostics = BuildMenuDiagnostics(node, grantingRoles, activeHoldersAll.Count, hiddenHolderCount, superAdminCount);

        return new MenuPermissionTrace
        {
            Menu = node,
            Breadcrumb = breadcrumb,
            GrantingRoles = grantingRoles,
            Holders = holders,
            TotalActiveHolderCount = activeHoldersAll.Count,
            HiddenHolderCount = hiddenHolderCount,
            SuperAdminCount = superAdminCount,
            Diagnostics = diagnostics,
        };
    }

    // ── 构造/计算辅助（受保护 virtual 留作消费方扩展点）────────────────────────

    /// <summary>校验单目标用户处于调用者的数据范围内（QA08，同 UserService）。</summary>
    protected virtual void ValidateUserInScope(SysUser user)
    {
        if (currentUser?.IsSuperAdmin == true) return;
        var scope = dataScope?.Current;
        if (scope is null || scope.IsUnrestricted) return;
        if (scope.IncludeSelf && currentUser?.UserId == user.Id) return;
        AdminException.ThrowIf(user.OrgId is not long orgId || !scope.OrgIds.Contains(orgId), ErrorCode.OrgOutOfScope);
    }

    /// <summary>获取有效高敏权限码集合（未注入 IMfaPolicyService 时降级使用内置 Default 集合）。</summary>
    protected virtual async Task<IReadOnlySet<string>> ResolveHighSensitivityCodesAsync(CancellationToken cancellationToken) =>
        mfaPolicy is not null
            ? await mfaPolicy.GetEffectiveHighSensitivityPermissionsAsync(cancellationToken)
            : HighSensitivityPermissions.Default;

    private ISugarQueryable<UserRowProj> BuildScopedUserQuery(InsightUserQueryInput input, List<long>? holders)
    {
        var scope = dataScope?.Current;
        var isSuperAdmin = currentUser?.IsSuperAdmin == true;
        var scopeOrgIds = scope is not null && !scope.IsUnrestricted && !isSuperAdmin
            ? scope.OrgIds.ToList()
            : null;
        var selfId = currentUser?.UserId ?? 0;
        var includeSelf = scope?.IncludeSelf == true;
        var kw = string.IsNullOrWhiteSpace(input.Keyword) ? null : input.Keyword.Trim();

        return users.AsQueryable()
            .WhereIF(kw != null, u => u.Account.Contains(kw!) || u.Name.Contains(kw!))
            .WhereIF(input.OrgId.HasValue, u => u.OrgId == input.OrgId!.Value)
            .WhereIF(holders != null, u => holders!.Contains(u.Id))
            // 同 UserService.BuildListQuery: 布尔标记写 `includeSelf == true` 以兼容 SQL Server 谓词上下文。
            .WhereIF(scopeOrgIds != null, u =>
                (u.OrgId != null && scopeOrgIds!.Contains(u.OrgId.Value))
                || (includeSelf == true && u.Id == selfId))
            .Select(u => new UserRowProj
            {
                Id = u.Id,
                Account = u.Account,
                Name = u.Name,
                OrgId = u.OrgId,
                Enabled = u.Enabled,
                IsSuperAdmin = u.IsSuperAdmin,
            });
    }

    private async Task<List<UserRowProj>> LoadUsersByIdsAsync(IReadOnlyCollection<long> userIds)
    {
        if (userIds.Count == 0) return [];
        if (userIds.Count <= 500)
        {
            var list = userIds.ToList();
            return await users.AsQueryable()
                .Where(u => list.Contains(u.Id))
                .OrderBy(u => u.Id)
                .Select(u => new UserRowProj
                {
                    Id = u.Id,
                    Account = u.Account,
                    Name = u.Name,
                    OrgId = u.OrgId,
                    Enabled = u.Enabled,
                    IsSuperAdmin = u.IsSuperAdmin,
                })
                .ToListAsync();
        }

        var idSet = userIds.ToHashSet();
        var all = await users.AsQueryable()
            .OrderBy(u => u.Id)
            .Select(u => new UserRowProj
            {
                Id = u.Id,
                Account = u.Account,
                Name = u.Name,
                OrgId = u.OrgId,
                Enabled = u.Enabled,
                IsSuperAdmin = u.IsSuperAdmin,
            })
            .ToListAsync();
        return all.Where(u => idSet.Contains(u.Id)).ToList();
    }

    private async Task<List<InsightUserItem>> HydrateInsightUsersAsync(
        IReadOnlyList<UserRowProj> rows,
        IReadOnlySet<long> enabledRoleIds,
        IReadOnlySet<long> disabledRoleIds)
    {
        if (rows.Count == 0) return [];
        var uids = rows.Select(r => r.Id).ToList();
        var orgIds = rows.Where(r => r.OrgId.HasValue).Select(r => r.OrgId!.Value).Distinct().ToList();

        var orgNames = orgIds.Count == 0
            ? new Dictionary<long, string>()
            : (await orgs.AsQueryable().Where(o => orgIds.Contains(o.Id)).Select(o => new { o.Id, o.Name }).ToListAsync())
                .ToDictionary(o => o.Id, o => o.Name);

        var nowUtc = NowUtc;
        var links = await ActiveUserRoles(nowUtc)
            .Where(ur => uids.Contains(ur.UserId))
            .ToListAsync();
        var roleMap = links.GroupBy(x => x.UserId).ToDictionary(g => g.Key, g => g.Select(x => x.RoleId).Distinct().ToList());

        return rows.Select(u =>
        {
            var rids = roleMap.GetValueOrDefault(u.Id) ?? [];
            return new InsightUserItem
            {
                Id = u.Id,
                Account = u.Account,
                Name = u.Name,
                OrgId = u.OrgId,
                OrgName = u.OrgId is { } oid && orgNames.TryGetValue(oid, out var on) ? on : null,
                Enabled = u.Enabled,
                IsSuperAdmin = u.IsSuperAdmin,
                ActiveRoleIds = rids.Where(enabledRoleIds.Contains).ToList(),
                DisabledRoleIds = rids.Where(disabledRoleIds.Contains).ToList(),
            };
        }).ToList();
    }

    private IEnumerable<T> FilterInScope<T>(IEnumerable<T> items) where T : IScopedUserNode
    {
        if (currentUser?.IsSuperAdmin == true) return items;
        var scope = dataScope?.Current;
        if (scope is null || scope.IsUnrestricted) return items;
        var selfId = currentUser?.UserId ?? 0;
        return items.Where(u =>
            (u.OrgId is { } oid && scope.OrgIds.Contains(oid))
            || (scope.IncludeSelf && u.Id == selfId));
    }

    private static (bool IsUnrestricted, bool IncludeSelf, List<InsightOrgScopeHit> Hits) ComputeOrgScopeAttribution(
        SysUser user,
        IReadOnlyCollection<long> secondaryOrgIds,
        List<SysRole> activeRoles,
        Dictionary<long, SysRoleDataScope> scopeByRole,
        List<SysOrg> allOrgs)
    {
        if (user.IsSuperAdmin)
            return (true, false, []);

        var activeScopes = activeRoles
            .Select(r => (Role: r, Scope: scopeByRole.GetValueOrDefault(r.Id)))
            .Where(x => x.Scope is not null)
            .ToList();

        if (activeRoles.Count == 0 || activeScopes.Count == 0)
            return (false, true, []);

        var hitMap = new Dictionary<long, (HashSet<long> RoleIds, HashSet<string> Rules)>();
        void Record(long orgId, long roleId, string rule)
        {
            if (!hitMap.TryGetValue(orgId, out var entry))
            {
                entry = ([], []);
                hitMap[orgId] = entry;
            }
            entry.RoleIds.Add(roleId);
            entry.Rules.Add(rule);
        }

        if (activeScopes.Any(x => x.Scope!.ScopeType == DataScopeType.All))
            return (true, false, []);

        var userOrgIds = new HashSet<long>(secondaryOrgIds);
        if (user.OrgId is { } primaryOrgId) userOrgIds.Add(primaryOrgId);

        var includeSelf = false;
        foreach (var (role, scope) in activeScopes)
        {
            switch (scope!.ScopeType)
            {
                case DataScopeType.Org:
                    foreach (var oid in userOrgIds)
                        Record(oid, role.Id, nameof(DataScopeType.Org));
                    break;
                case DataScopeType.OrgAndChildren:
                    foreach (var o2 in userOrgIds)
                    {
                        var descendants = new HashSet<long> { o2 };
                        CollectDescendants(o2, allOrgs, descendants);
                        foreach (var oid in descendants)
                            Record(oid, role.Id, nameof(DataScopeType.OrgAndChildren));
                    }
                    break;
                case DataScopeType.Self:
                    includeSelf = true;
                    break;
                case DataScopeType.Custom:
                    foreach (var oid in ParseOrgIds(scope.CustomOrgIds))
                        Record(oid, role.Id, nameof(DataScopeType.Custom));
                    break;
            }
        }

        var hits = hitMap
            .OrderBy(kv => kv.Key)
            .Select(kv => new InsightOrgScopeHit
            {
                OrgId = kv.Key,
                SourceRoleIds = kv.Value.RoleIds.OrderBy(id => id).ToList(),
                RuleKinds = kv.Value.Rules.OrderBy(r => r, StringComparer.Ordinal).ToList(),
            })
            .ToList();

        return (false, includeSelf, hits);
    }

    private static List<InsightDiagnosticCard> BuildUserDiagnostics(
        InsightUserItem user,
        List<InsightUserRoleDetail> roles,
        List<long> assignedMenuIds,
        bool isScopeUnrestricted,
        Dictionary<long, SysMenu> menuById)
    {
        var cards = new List<InsightDiagnosticCard>();

        if (!user.Enabled)
        {
            cards.Add(new InsightDiagnosticCard { Code = "user.disabled", Severity = "danger", Count = 1 });
        }

        if (user.IsSuperAdmin)
        {
            cards.Add(new InsightDiagnosticCard { Code = "user.superAdmin", Severity = "info", Count = assignedMenuIds.Count });
            return cards;
        }

        var activeRoles = roles.Where(r => r.Enabled).ToList();
        var disabledRoles = roles.Where(r => !r.Enabled).ToList();

        if (activeRoles.Count == 0)
        {
            cards.Add(new InsightDiagnosticCard { Code = "user.noActiveRole", Severity = "warning", Count = 0 });
        }
        else if (activeRoles.Count >= 3)
        {
            cards.Add(new InsightDiagnosticCard
            {
                Code = "user.multiRoleOverlap",
                Severity = "info",
                Count = activeRoles.Count,
                RelatedEntities = activeRoles.Select(r => new InsightEntityRef
                {
                    Kind = "role",
                    Id = r.RoleId,
                    Label = r.Name,
                    SubLabel = r.Code,
                }).ToList(),
            });
        }

        if (disabledRoles.Count > 0)
        {
            cards.Add(new InsightDiagnosticCard
            {
                Code = "user.disabledRolesAttached",
                Severity = "warning",
                Count = disabledRoles.Count,
                RelatedEntities = disabledRoles.Select(r => new InsightEntityRef
                {
                    Kind = "role",
                    Id = r.RoleId,
                    Label = r.Name,
                    SubLabel = r.Code,
                    Disabled = true,
                }).ToList(),
            });
        }

        if (isScopeUnrestricted && activeRoles.Any(r => r.ScopeType != DataScopeType.All))
        {
            var wideRoles = activeRoles.Where(r => r.ScopeType == DataScopeType.All).ToList();
            cards.Add(new InsightDiagnosticCard
            {
                Code = "user.scopeUnrestrictedOverride",
                Severity = "warning",
                Count = wideRoles.Count,
                RelatedEntities = wideRoles.Select(r => new InsightEntityRef
                {
                    Kind = "role",
                    Id = r.RoleId,
                    Label = r.Name,
                    SubLabel = r.Code,
                }).ToList(),
            });
        }

        foreach (var r in activeRoles.Where(x => x.ExclusiveMenuIds.Count > 0))
        {
            cards.Add(new InsightDiagnosticCard
            {
                Code = "user.roleExclusiveContribution",
                Severity = "info",
                Count = r.ExclusiveMenuIds.Count,
                RelatedEntities =
                [
                    new InsightEntityRef { Kind = "role", Id = r.RoleId, Label = r.Name, SubLabel = r.Code },
                    .. r.ExclusiveMenuIds.Take(5).Where(menuById.ContainsKey).Select(mid =>
                    {
                        var m = menuById[mid];
                        return new InsightEntityRef { Kind = "menu", Id = m.Id, Label = m.Title, SubLabel = m.Permission };
                    }),
                ],
            });
        }

        return cards;
    }

    private static List<InsightDiagnosticCard> BuildRoleDiagnostics(
        InsightRoleSummary role,
        List<long> exclusiveIds,
        int hiddenHolderCount,
        Dictionary<long, SysMenu> menuById)
    {
        var cards = new List<InsightDiagnosticCard>();

        if (!role.Enabled)
            cards.Add(new InsightDiagnosticCard { Code = "role.disabled", Severity = "warning", Count = role.HolderCount });

        if (role.HolderCount == 0)
            cards.Add(new InsightDiagnosticCard { Code = "role.unused", Severity = "warning", Count = 0 });

        if (exclusiveIds.Count > 0)
        {
            cards.Add(new InsightDiagnosticCard
            {
                Code = "role.exclusiveGrants",
                Severity = "warning",
                Count = exclusiveIds.Count,
                RelatedEntities = exclusiveIds.Take(8).Where(menuById.ContainsKey).Select(mid =>
                {
                    var m = menuById[mid];
                    return new InsightEntityRef { Kind = "menu", Id = m.Id, Label = m.Title, SubLabel = m.Permission, Disabled = !m.Enabled };
                }).ToList(),
            });
        }

        if (role.ScopeType is null)
            cards.Add(new InsightDiagnosticCard { Code = "role.scopeUnconfigured", Severity = "info", Count = 0 });

        if (hiddenHolderCount > 0)
            cards.Add(new InsightDiagnosticCard { Code = "scope.hiddenHolders", Severity = "info", Count = hiddenHolderCount });

        return cards;
    }

    private static List<InsightDiagnosticCard> BuildMenuDiagnostics(
        InsightMenuNode menu,
        List<InsightRoleSummary> grantingRoles,
        int totalActiveHolders,
        int hiddenHolderCount,
        int superAdminCount)
    {
        var cards = new List<InsightDiagnosticCard>();

        if (!menu.Enabled)
            cards.Add(new InsightDiagnosticCard { Code = "menu.disabled", Severity = "danger", Count = 1 });

        if (menu.Type != MenuType.Catalog && menu.GrantingRoleCount == 0)
            cards.Add(new InsightDiagnosticCard { Code = "menu.orphan", Severity = "warning", Count = superAdminCount });

        if (menu.Type == MenuType.Button && string.IsNullOrWhiteSpace(menu.Permission))
            cards.Add(new InsightDiagnosticCard { Code = "menu.buttonMissingPermission", Severity = "warning", Count = 1 });

        if (menu.Type == MenuType.Menu && !menu.Visible)
            cards.Add(new InsightDiagnosticCard { Code = "menu.hidden", Severity = "info", Count = 1 });

        if (menu.Enabled && menu.IsHighSensitivity && grantingRoles.Any(r => r.Enabled))
        {
            cards.Add(new InsightDiagnosticCard
            {
                Code = "menu.highSensitivityExposure",
                Severity = "warning",
                Count = totalActiveHolders,
                RelatedEntities = grantingRoles.Select(r => new InsightEntityRef
                {
                    Kind = "role",
                    Id = r.Id,
                    Label = r.Name,
                    SubLabel = r.Code,
                    Disabled = !r.Enabled,
                }).ToList(),
            });
        }

        if (hiddenHolderCount > 0)
            cards.Add(new InsightDiagnosticCard { Code = "scope.hiddenHolders", Severity = "info", Count = hiddenHolderCount });

        return cards;
    }

    private static Dictionary<long, List<long>> BuildRoleMenuLookup(IEnumerable<RoleMenuPair> links, IReadOnlySet<long> validMenuIds) =>
        links.Where(rm => validMenuIds.Contains(rm.MenuId))
            .GroupBy(rm => rm.RoleId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.MenuId).Distinct().OrderBy(id => id).ToList());

    private static Dictionary<long, int> BuildMenuActiveGrantingCount(
        IEnumerable<SysRole> allRoles,
        Dictionary<long, List<long>> roleMenuLookup,
        IReadOnlySet<long> enabledActionMenuIds)
    {
        var counts = new Dictionary<long, int>();
        foreach (var r in allRoles.Where(r => r.Enabled))
        {
            foreach (var mid in (roleMenuLookup.GetValueOrDefault(r.Id) ?? []).Where(enabledActionMenuIds.Contains))
                counts[mid] = counts.GetValueOrDefault(mid) + 1;
        }
        return counts;
    }

    private static InsightMenuNode ToInsightMenuNode(
        SysMenu m,
        long? moduleId,
        IReadOnlySet<string> highSensCodes,
        int grantingRoleCount) => new()
        {
            Id = m.Id,
            ParentId = m.ParentId,
            ModuleId = moduleId,
            Type = m.Type,
            Title = m.Title,
            Permission = m.Permission,
            Path = m.Path,
            Icon = m.Icon,
            Sort = m.Sort,
            Enabled = m.Enabled,
            Visible = m.Visible,
            IsHighSensitivity = !string.IsNullOrWhiteSpace(m.Permission) && highSensCodes.Contains(m.Permission.Trim()),
            GrantingRoleCount = grantingRoleCount,
        };

    private static InsightRoleSummary ToInsightRoleSummary(
        SysRole r,
        SysRoleDataScope? scope,
        IReadOnlyList<long> menuIds,
        int exclusiveCount,
        int totalHolders,
        int activeHolders) => new()
        {
            Id = r.Id,
            Name = r.Name,
            Code = r.Code,
            Sort = r.Sort,
            Enabled = r.Enabled,
            IsDelegatable = r.IsDelegatable,
            Remark = r.Remark,
            ScopeType = scope?.ScopeType,
            CustomOrgIds = scope is { ScopeType: DataScopeType.Custom } ? ParseOrgIds(scope.CustomOrgIds) : [],
            MenuIds = menuIds,
            ExclusiveMenuCount = exclusiveCount,
            HolderCount = totalHolders,
            ActiveHolderCount = activeHolders,
        };

    private static List<string> BuildMenuBreadcrumb(
        SysMenu target,
        Dictionary<long, SysMenu> menuById,
        Dictionary<long, SysModule> moduleById)
    {
        var chain = new List<string>();
        var cur = target;
        var guard = 0;
        long? rootModuleId = null;
        while (cur is not null && guard++ < WalkGuard)
        {
            chain.Add(cur.Title);
            if (cur.ParentId == 0)
            {
                rootModuleId = cur.ModuleId;
                break;
            }
            cur = menuById.GetValueOrDefault(cur.ParentId);
        }
        chain.Reverse();
        if (rootModuleId is { } modId && moduleById.TryGetValue(modId, out var mod))
            chain.Insert(0, mod.Title);
        return chain;
    }

    private static long? RootModuleId(long menuId, Dictionary<long, SysMenu> byId)
    {
        var cur = byId.GetValueOrDefault(menuId);
        var guard = 0;
        while (cur is not null && guard++ < WalkGuard)
        {
            if (cur.ParentId == 0) return cur.ModuleId;
            cur = byId.GetValueOrDefault(cur.ParentId);
        }
        return null;
    }

    private static void CollectDescendants(long root, List<SysOrg> allOrgs, HashSet<long> into)
    {
        var queue = new Queue<long>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var parent = queue.Dequeue();
            foreach (var child in allOrgs.Where(o => o.ParentId == parent))
                if (into.Add(child.Id)) queue.Enqueue(child.Id);
        }
    }

    private static List<long> ParseOrgIds(string csv) =>
        string.IsNullOrWhiteSpace(csv)
            ? []
            : csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => long.TryParse(s, out var id) ? id : (long?)null)
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .Distinct()
                .ToList();

    private static PagedList<InsightUserItem> EmptyPage(InsightUserQueryInput input) => new()
    {
        Current = Math.Max(1, input.Current),
        Size = Math.Clamp(input.Size <= 0 ? 20 : input.Size, 1, 200),
        Total = 0,
        Items = [],
    };

    private interface IScopedUserNode
    {
        long Id { get; }
        long? OrgId { get; }
    }

    private sealed class ScopedUserLite : IScopedUserNode
    {
        public long Id { get; init; }
        public long? OrgId { get; init; }
        public bool Enabled { get; init; }
        public bool IsSuperAdmin { get; init; }
    }

    private sealed class UserRowProj : IScopedUserNode
    {
        public long Id { get; init; }
        public string Account { get; init; } = "";
        public string Name { get; init; } = "";
        public long? OrgId { get; init; }
        public bool Enabled { get; init; }
        public bool IsSuperAdmin { get; init; }
    }

    private sealed class UserRolePair
    {
        public long UserId { get; init; }
        public long RoleId { get; init; }
    }

    private sealed class RoleMenuPair
    {
        public long RoleId { get; init; }
        public long MenuId { get; init; }
    }
}
