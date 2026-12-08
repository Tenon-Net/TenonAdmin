using TenonAdmin.Core;

namespace TenonAdmin.Services;

/// <summary>诊断或链路视图中可点击跳转的实体摘要。</summary>
public record InsightEntityRef
{
    /// <summary>实体类别：<c>user</c> / <c>role</c> / <c>menu</c></summary>
    public string Kind { get; init; } = "";

    /// <summary>实体主键 Id</summary>
    public long Id { get; init; }

    /// <summary>主展示标题（姓名、角色名、菜单标题）</summary>
    public string Label { get; init; } = "";

    /// <summary>副展示信息（账号、角色编码、权限码或路径）</summary>
    public string? SubLabel { get; init; }

    /// <summary>目标当前是否停用</summary>
    public bool Disabled { get; init; }
}

/// <summary>
/// 权限诊断卡片（纯结构化数据）。
/// <b>不返回硬编码中文文案</b>：前端按 <see cref="Code"/> 与 <see cref="Count"/> / <see cref="RelatedEntities"/> 本地化渲染。
/// </summary>
public record InsightDiagnosticCard
{
    /// <summary>诊断规则编码（如 <c>user.multiRoleOverlap</c> / <c>role.exclusiveGrants</c> / <c>menu.orphan</c>）</summary>
    public string Code { get; init; } = "";

    /// <summary>严重等级：<c>info</c> / <c>warning</c> / <c>danger</c> / <c>success</c></summary>
    public string Severity { get; init; } = "info";

    /// <summary>命中数量（由各编码语义解释）</summary>
    public int Count { get; init; }

    /// <summary>关联的可交互跳转实体列表</summary>
    public IReadOnlyList<InsightEntityRef> RelatedEntities { get; init; } = [];
}

/// <summary>洞察视图中的模块摘要</summary>
public record InsightModuleNode
{
    /// <summary>模块 Id</summary>
    public long Id { get; init; }

    /// <summary>模块编码</summary>
    public string Code { get; init; } = "";

    /// <summary>模块标题</summary>
    public string Title { get; init; } = "";

    /// <summary>图标</summary>
    public string? Icon { get; init; }

    /// <summary>排序</summary>
    public int Sort { get; init; }

    /// <summary>是否启用</summary>
    public bool Enabled { get; init; }
}

/// <summary>洞察视图中的菜单/按钮节点（已解析有效所属模块 Id 与高敏/授权计数）</summary>
public record InsightMenuNode
{
    /// <summary>菜单 Id</summary>
    public long Id { get; init; }

    /// <summary>父菜单 Id（0 表示顶级节点）</summary>
    public long ParentId { get; init; }

    /// <summary>沿父链上溯解析后的有效模块 Id</summary>
    public long? ModuleId { get; init; }

    /// <summary>节点类型（目录 / 页面 / 按钮）</summary>
    public MenuType Type { get; init; }

    /// <summary>标题</summary>
    public string Title { get; init; } = "";

    /// <summary>规范化路由权限码</summary>
    public string Permission { get; init; } = "";

    /// <summary>前端路由路径</summary>
    public string? Path { get; init; }

    /// <summary>图标</summary>
    public string? Icon { get; init; }

    /// <summary>排序</summary>
    public int Sort { get; init; }

    /// <summary>是否启用</summary>
    public bool Enabled { get; init; }

    /// <summary>侧边栏是否可见</summary>
    public bool Visible { get; init; }

    /// <summary>是否命中有效高敏权限码集合</summary>
    public bool IsHighSensitivity { get; init; }

    /// <summary>授予该节点的已启用角色数量</summary>
    public int GrantingRoleCount { get; init; }
}

/// <summary>洞察视图中的机构节点</summary>
public record InsightOrgNode
{
    /// <summary>机构 Id</summary>
    public long Id { get; init; }

    /// <summary>父机构 Id（0 表示根）</summary>
    public long ParentId { get; init; }

    /// <summary>机构名称</summary>
    public string Name { get; init; } = "";

    /// <summary>机构编码</summary>
    public string Code { get; init; } = "";

    /// <summary>排序</summary>
    public int Sort { get; init; }

    /// <summary>是否启用</summary>
    public bool Enabled { get; init; }
}

/// <summary>洞察视图中的角色摘要（附带数据范围、授予菜单 Id、独占菜单数与持有者统计）</summary>
public record InsightRoleSummary
{
    /// <summary>角色 Id</summary>
    public long Id { get; init; }

    /// <summary>角色名称</summary>
    public string Name { get; init; } = "";

    /// <summary>角色编码</summary>
    public string Code { get; init; } = "";

    /// <summary>排序</summary>
    public int Sort { get; init; }

    /// <summary>是否启用</summary>
    public bool Enabled { get; init; }

    /// <summary>是否允许非超管转授</summary>
    public bool? IsDelegatable { get; init; }

    /// <summary>备注</summary>
    public string? Remark { get; init; }

    /// <summary>配置的数据范围类型（未配置返回 null）</summary>
    public DataScopeType? ScopeType { get; init; }

    /// <summary>自定义机构 Id 列表（仅 Custom 有值）</summary>
    public IReadOnlyList<long> CustomOrgIds { get; init; } = [];

    /// <summary>当前授予的菜单/按钮 Id 列表</summary>
    public IReadOnlyList<long> MenuIds { get; init; } = [];

    /// <summary>仅由该启用角色独家授予的启用菜单/按钮数量</summary>
    public int ExclusiveMenuCount { get; init; }

    /// <summary>关联的有效用户总数（不含软删用户）</summary>
    public int HolderCount { get; init; }

    /// <summary>关联且启用中的用户数</summary>
    public int ActiveHolderCount { get; init; }
}

/// <summary>全局权限健康度摘要</summary>
public record InsightHealthSummary
{
    /// <summary>已启用但未绑定任何有效用户的闲置角色 Id 列表</summary>
    public IReadOnlyList<long> UnusedRoleIds { get; init; } = [];

    /// <summary>已启用且非纯目录，但无任何启用角色授予的孤立菜单/按钮 Id 列表</summary>
    public IReadOnlyList<long> OrphanMenuIds { get; init; } = [];

    /// <summary>已启用但未填写权限码的按钮 Id 列表</summary>
    public IReadOnlyList<long> ButtonsWithoutPermissionIds { get; init; } = [];

    /// <summary>调用者可见范围内，已启用且非超管但无任何启用角色的用户数</summary>
    public int UsersWithoutRoleCount { get; init; }

    /// <summary>调用者可见范围内，持有至少 3 个启用角色的用户数</summary>
    public int OverlapUsersCount { get; init; }

    /// <summary>命中高敏权限码且至少被 1 个普通角色持有的菜单按钮 Id 列表</summary>
    public IReadOnlyList<long> HighSensitivityMenuIds { get; init; } = [];

    /// <summary>全库已启用超级管理员用户数</summary>
    public int SuperAdminCount { get; init; }
}

/// <summary>权限洞察总览与对比矩阵共用底座数据</summary>
public record PermissionInsightOverview
{
    /// <summary>全部模块</summary>
    public IReadOnlyList<InsightModuleNode> Modules { get; init; } = [];

    /// <summary>全部菜单/按钮节点（已解析模块归属与高敏标记）</summary>
    public IReadOnlyList<InsightMenuNode> Menus { get; init; } = [];

    /// <summary>全部机构节点</summary>
    public IReadOnlyList<InsightOrgNode> Orgs { get; init; } = [];

    /// <summary>全部角色及授权摘要</summary>
    public IReadOnlyList<InsightRoleSummary> Roles { get; init; } = [];

    /// <summary>全局健康体检指标</summary>
    public InsightHealthSummary Health { get; init; } = new();
}

/// <summary>权限洞察用户检索入参（受调用者机构数据范围约束）</summary>
public record InsightUserQueryInput : PageInputBase
{
    /// <summary>账号/姓名/昵称模糊关键词</summary>
    public string? Keyword { get; init; }

    /// <summary>按主属机构 Id 筛选</summary>
    public long? OrgId { get; init; }

    /// <summary>按关联角色 Id 筛选</summary>
    public long? RoleId { get; init; }

    /// <summary>体检预设过滤：<c>all</c>（默认） / <c>noRole</c>（启用非超管无活跃角色） / <c>overlap</c>（>=3 活跃角色）</summary>
    public string? Filter { get; init; }
}

/// <summary>洞察视图中的用户摘要</summary>
public record InsightUserItem
{
    /// <summary>用户 Id</summary>
    public long Id { get; init; }

    /// <summary>登录账号</summary>
    public string Account { get; init; } = "";

    /// <summary>姓名</summary>
    public string Name { get; init; } = "";

    /// <summary>主属机构 Id</summary>
    public long? OrgId { get; init; }

    /// <summary>主属机构名称</summary>
    public string? OrgName { get; init; }

    /// <summary>是否启用</summary>
    public bool Enabled { get; init; }

    /// <summary>是否超级管理员</summary>
    public bool IsSuperAdmin { get; init; }

    /// <summary>当前持有且启用中的角色 Id 列表</summary>
    public IReadOnlyList<long> ActiveRoleIds { get; init; } = [];

    /// <summary>当前持有但已停用的角色 Id 列表</summary>
    public IReadOnlyList<long> DisabledRoleIds { get; init; } = [];
}

/// <summary>某用户在单个挂载角色上的权限贡献明细</summary>
public record InsightUserRoleDetail
{
    /// <summary>角色 Id</summary>
    public long RoleId { get; init; }

    /// <summary>角色名称</summary>
    public string Name { get; init; } = "";

    /// <summary>角色编码</summary>
    public string Code { get; init; } = "";

    /// <summary>该角色是否启用</summary>
    public bool Enabled { get; init; }

    /// <summary>是否可转授</summary>
    public bool? IsDelegatable { get; init; }

    /// <summary>授权到期时间（UTC，可空；null 表示永久有效）</summary>
    public DateTime? ExpiresAt { get; init; }

    /// <summary>该角色的数据范围类型</summary>
    public DataScopeType? ScopeType { get; init; }

    /// <summary>该角色配置的自定义机构 Id</summary>
    public IReadOnlyList<long> CustomOrgIds { get; init; } = [];

    /// <summary>该角色授予的菜单/按钮 Id</summary>
    public IReadOnlyList<long> GrantedMenuIds { get; init; } = [];

    /// <summary>仅由该启用角色独家贡献给当前用户的菜单/按钮 Id（卸载此角色即失效）</summary>
    public IReadOnlyList<long> ExclusiveMenuIds { get; init; } = [];
}

/// <summary>某机构在用户生效数据范围中的点亮溯源</summary>
public record InsightOrgScopeHit
{
    /// <summary>命中的机构 Id</summary>
    public long OrgId { get; init; }

    /// <summary>点亮该机构的启用角色 Id 列表</summary>
    public IReadOnlyList<long> SourceRoleIds { get; init; } = [];

    /// <summary>点亮该机构的规则类型集合：<c>All</c> / <c>Org</c> / <c>OrgAndChildren</c> / <c>Custom</c></summary>
    public IReadOnlyList<string> RuleKinds { get; init; } = [];
}

/// <summary>单个用户的完整正向权限透视结果</summary>
public record UserPermissionTrace
{
    /// <summary>目标用户摘要</summary>
    public InsightUserItem User { get; init; } = new();

    /// <summary>挂载角色列表（含停用角色）及每角色贡献明细</summary>
    public IReadOnlyList<InsightUserRoleDetail> Roles { get; init; } = [];

    /// <summary>当前实际生效的启用菜单/按钮 Id（若用户已停用则为空）</summary>
    public IReadOnlyList<long> EffectiveMenuIds { get; init; } = [];

    /// <summary>按已启用角色合并出的菜单/按钮 Id（即使用户被停用仍保留理论合集供排障对比）</summary>
    public IReadOnlyList<long> AssignedMenuIds { get; init; } = [];

    /// <summary>机构数据范围是否不受限（超管或任一启用角色配置为 All）</summary>
    public bool IsScopeUnrestricted { get; init; }

    /// <summary>是否命中“仅本人”策略</summary>
    public bool IncludeSelf { get; init; }

    /// <summary>受限模式下最终可见机构 Id 列表</summary>
    public IReadOnlyList<long> VisibleOrgIds { get; init; } = [];

    /// <summary>每个可见机构的角色与规则来源</summary>
    public IReadOnlyList<InsightOrgScopeHit> OrgHits { get; init; } = [];

    /// <summary>结构化诊断建议列表</summary>
    public IReadOnlyList<InsightDiagnosticCard> Diagnostics { get; init; } = [];
}

/// <summary>单个角色的授权辐射范围透视结果</summary>
public record RolePermissionTrace
{
    /// <summary>目标角色摘要</summary>
    public InsightRoleSummary Role { get; init; } = new();

    /// <summary>仅由该启用角色单独授予的启用菜单/按钮 Id</summary>
    public IReadOnlyList<long> ExclusiveMenuIds { get; init; } = [];

    /// <summary>调用者数据范围内可见的持有用户</summary>
    public IReadOnlyList<InsightUserItem> Holders { get; init; } = [];

    /// <summary>全库关联该角色的有效用户总数</summary>
    public int TotalHolderCount { get; init; }

    /// <summary>因超出调用者数据范围而被隐藏未展示的持有者数</summary>
    public int HiddenHolderCount { get; init; }

    /// <summary>结构化诊断建议列表</summary>
    public IReadOnlyList<InsightDiagnosticCard> Diagnostics { get; init; } = [];
}

/// <summary>单个菜单/按钮的反向权限溯源结果</summary>
public record MenuPermissionTrace
{
    /// <summary>目标菜单/按钮节点</summary>
    public InsightMenuNode Menu { get; init; } = new();

    /// <summary>所属模块 + 祖先目录/页面标题链路</summary>
    public IReadOnlyList<string> Breadcrumb { get; init; } = [];

    /// <summary>直接授予该节点的全部角色（含停用角色）</summary>
    public IReadOnlyList<InsightRoleSummary> GrantingRoles { get; init; } = [];

    /// <summary>经由已启用角色间接拥有该节点、且在调用者数据范围内的有效用户</summary>
    public IReadOnlyList<InsightUserItem> Holders { get; init; } = [];

    /// <summary>经由已启用角色间接拥有该节点的启用用户总数（全库）</summary>
    public int TotalActiveHolderCount { get; init; }

    /// <summary>因超出调用者数据范围而被隐藏未展示的持有者数</summary>
    public int HiddenHolderCount { get; init; }

    /// <summary>绕过角色表自动拥有该权限的已启用超级管理员总数</summary>
    public int SuperAdminCount { get; init; }

    /// <summary>结构化诊断建议列表</summary>
    public IReadOnlyList<InsightDiagnosticCard> Diagnostics { get; init; } = [];
}
