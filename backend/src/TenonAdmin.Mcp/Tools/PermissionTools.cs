using System.Text.Json;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Mcp;

internal abstract class PermissionTool : IMcpTool
{
    protected const int MaxUsers = 32;
    protected const int MaxRoles = 32;
    protected const int MaxMenus = 64;
    protected const int MaxOrganizations = 64;

    public abstract string Name { get; }
    public abstract string Description { get; }
    public abstract string? Permission { get; }
    public bool RequiresSession => false;
    public bool RequiresUnrestrictedScope => false;
    public abstract object InputSchema { get; }
    public abstract Task<object> ExecuteAsync(JsonElement arguments, McpToolContext context, CancellationToken cancellationToken);

    protected static object UserSummary(InsightUserItem user) => new
    {
        id = ToolArguments.OutputId(user.Id),
        user.Name,
        orgId = ToolArguments.OutputId(user.OrgId),
        user.Enabled,
    };

    protected static object RoleSummary(InsightRoleSummary role) => new
    {
        id = ToolArguments.OutputId(role.Id),
        role.Name,
        role.Code,
        role.Enabled,
        role.ScopeType,
    };

    protected static bool IsVisible(InsightUserItem user, DataScopeResult scope, long callerId) =>
        scope.IsUnrestricted || (scope.IncludeSelf && user.Id == callerId)
        || (user.OrgId is long orgId && scope.OrgIds.Contains(orgId));

    protected static object[] Ids(IReadOnlyList<long> ids, int max) =>
        ids.Take(max).Select(ToolArguments.OutputId).ToArray();
}

internal sealed class CurrentUserTool(IPersonalService personal, IRbacService rbac, IRepository<SysRole> roles)
    : PermissionTool
{
    public override string Name => "get_current_user";
    public override string Description => "查看本人身份摘要、生效角色及本次 MCP 授权允许的权限。";
    public override string? Permission => null;
    public override object InputSchema { get; } = ToolArguments.Schema([]);

    public override async Task<object> ExecuteAsync(JsonElement arguments, McpToolContext context, CancellationToken cancellationToken)
    {
        ToolArguments.Validate(arguments);
        cancellationToken.ThrowIfCancellationRequested();
        // 本人资料沿用个人中心语义。用户只获准查看别的机构时，仍能查询自己的身份摘要。
        var profile = await personal.GetProfileAsync(context.UserId);
        var roleIds = await rbac.GetUserRoleIdsAsync(context.UserId);
        var activeRoles = roleIds.Count == 0 ? [] : await roles.AsQueryable()
            .Where(role => role.Enabled && roleIds.Contains(role.Id))
            .OrderBy(role => role.Sort).OrderBy(role => role.Id)
            .Take(MaxRoles + 1).ToListAsync();
        return new
        {
            user = new { id = ToolArguments.OutputId(profile.Id), profile.Name, orgId = ToolArguments.OutputId(profile.OrgId) },
            context.IsSuperAdmin,
            roles = activeRoles.Take(MaxRoles).Select(role => new
            {
                id = ToolArguments.OutputId(role.Id),
                role.Name,
                role.Code,
            }).ToArray(),
            rolesTruncated = activeRoles.Count > MaxRoles,
            permissions = context.Permissions.Order(StringComparer.Ordinal).ToArray(),
        };
    }
}

internal sealed class InspectUserPermissionsTool(IPermissionInsightService insight,
    IRepository<SysMenu> menus, IDataScopeContext scopeContext) : PermissionTool
{
    public override string Name => "inspect_user_permissions";
    public override string Description => "查看可见用户的权限来源。可指定菜单 Id 或规范化权限码，解释该用户为何拥有或缺少权限。";
    public override string Permission => "GET:/api/v1/sys/rbac/insight/user/{id}";
    public override object InputSchema { get; } = ToolArguments.Schema(new()
    {
        ["userId"] = ToolArguments.IdSchema,
        ["menuId"] = ToolArguments.IdSchema,
        ["permission"] = new { type = "string", minLength = 1, maxLength = 256 },
    }, "userId");

    public override async Task<object> ExecuteAsync(JsonElement arguments, McpToolContext context, CancellationToken cancellationToken)
    {
        ToolArguments.Validate(arguments, "userId", "menuId", "permission");
        var userId = ToolArguments.ReadId(arguments, "userId");
        var menuId = ToolArguments.ReadOptionalId(arguments, "menuId");
        var permission = ToolArguments.ReadText(arguments, "permission", 256);
        AdminException.ThrowIf(menuId.HasValue && permission is not null, McpErrors.InvalidArguments);

        var trace = await insight.InspectUserAsync(userId, cancellationToken);
        var scope = scopeContext.Current;
        AdminException.ThrowIf(!IsVisible(trace.User, scope, context.UserId), ErrorCode.OrgOutOfScope);

        var matches = await FindMenusAsync(menuId, permission);
        AdminException.ThrowIf((menuId.HasValue || permission is not null) && matches.Length == 0, ErrorCode.MenuNotFound);
        var matchingIds = matches.Select(row => row.Id).ToHashSet();
        var menu = matches.FirstOrDefault();

        return new
        {
            user = UserSummary(trace.User),
            trace.User.IsSuperAdmin,
            target = menu is null ? null : new
            {
                id = ToolArguments.OutputId(menuId),
                matchingMenuIds = matches.Take(MaxMenus).Select(row => ToolArguments.OutputId(row.Id)).ToArray(),
                menu.Permission,
                menu.Enabled,
                hasPermission = trace.EffectiveMenuIds.Any(matchingIds.Contains),
                sourceRoleIds = trace.Roles.Where(role => role.Enabled && role.GrantedMenuIds.Any(matchingIds.Contains))
                    .Take(MaxRoles).Select(role => ToolArguments.OutputId(role.RoleId)).ToArray(),
            },
            roles = trace.Roles.Take(MaxRoles).Select(role => new
            {
                id = ToolArguments.OutputId(role.RoleId),
                role.Name,
                role.Enabled,
                role.ScopeType,
                grantedMenuIds = menu is null ? Ids(role.GrantedMenuIds, MaxMenus) : [],
                menusTruncated = menu is null && role.GrantedMenuIds.Count > MaxMenus,
            }).ToArray(),
            rolesTruncated = trace.Roles.Count > MaxRoles,
            effectiveMenuIds = menu is null ? Ids(trace.EffectiveMenuIds, MaxMenus) : [],
            menusTruncated = menu is null && trace.EffectiveMenuIds.Count > MaxMenus,
            dataScope = new
            {
                trace.IsScopeUnrestricted,
                trace.IncludeSelf,
                visibleOrgIds = trace.VisibleOrgIds.Where(id => scope.IsUnrestricted || scope.OrgIds.Contains(id))
                    .Take(MaxOrganizations).Select(ToolArguments.OutputId).ToArray(),
            },
        };
    }

    private async Task<SysMenu[]> FindMenusAsync(long? menuId, string? permission)
    {
        if (menuId is long id)
            return await menus.GetByIdAsync(id) is { } menu ? [menu] : [];
        if (permission is null)
            return [];

        // 多个已启用的菜单可能绑定同一权限码。用户由其中任意一项获权即满足该权限。
        var matches = await menus.AsQueryable().Where(menu => menu.Permission == permission && menu.Enabled == true).ToListAsync();
        return matches.Where(menu => string.Equals(menu.Permission, permission, StringComparison.Ordinal))
            .OrderBy(menu => menu.Id).ToArray();
    }
}

internal sealed class InspectRolePermissionsTool(IPermissionInsightService insight, IDataScopeContext scopeContext)
    : PermissionTool
{
    public override string Name => "inspect_role_permissions";
    public override string Description => "查看角色授权项、数据范围规则和调用者范围内的持有者。";
    public override string Permission => "GET:/api/v1/sys/rbac/insight/role/{id}";
    public override object InputSchema { get; } = ToolArguments.IdSchemaFor("roleId");

    public override async Task<object> ExecuteAsync(JsonElement arguments, McpToolContext context, CancellationToken cancellationToken)
    {
        ToolArguments.Validate(arguments, "roleId");
        var trace = await insight.InspectRoleAsync(ToolArguments.ReadId(arguments, "roleId"), cancellationToken);
        var scope = scopeContext.Current;
        return new
        {
            role = RoleSummary(trace.Role),
            menuIds = Ids(trace.Role.MenuIds, MaxMenus),
            exclusiveMenuIds = Ids(trace.ExclusiveMenuIds, MaxMenus),
            menusTruncated = trace.Role.MenuIds.Count > MaxMenus || trace.ExclusiveMenuIds.Count > MaxMenus,
            customOrgIds = trace.Role.CustomOrgIds.Where(id => scope.IsUnrestricted || scope.OrgIds.Contains(id))
                .Take(MaxOrganizations).Select(ToolArguments.OutputId).ToArray(),
            holders = trace.Holders.Where(user => IsVisible(user, scope, context.UserId))
                .Take(MaxUsers).Select(UserSummary).ToArray(),
        };
    }
}

internal sealed class TraceMenuPermissionsTool(IPermissionInsightService insight, IDataScopeContext scopeContext)
    : PermissionTool
{
    public override string Name => "trace_menu_permissions";
    public override string Description => "反查指定菜单或按钮的授权来源和调用者范围内的生效用户。";
    public override string Permission => "GET:/api/v1/sys/rbac/insight/menu/{id}";
    public override object InputSchema { get; } = ToolArguments.IdSchemaFor("menuId");

    public override async Task<object> ExecuteAsync(JsonElement arguments, McpToolContext context, CancellationToken cancellationToken)
    {
        ToolArguments.Validate(arguments, "menuId");
        var trace = await insight.InspectMenuAsync(ToolArguments.ReadId(arguments, "menuId"), cancellationToken);
        var scope = scopeContext.Current;
        return new
        {
            menu = new
            {
                id = ToolArguments.OutputId(trace.Menu.Id),
                trace.Menu.Title,
                trace.Menu.Permission,
                trace.Menu.Enabled,
            },
            grantingRoles = trace.GrantingRoles.Take(MaxRoles).Select(RoleSummary).ToArray(),
            rolesTruncated = trace.GrantingRoles.Count > MaxRoles,
            holders = trace.Holders.Where(user => IsVisible(user, scope, context.UserId))
                .Take(MaxUsers).Select(UserSummary).ToArray(),
        };
    }
}
