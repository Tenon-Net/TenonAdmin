using TenonAdmin.Core;

namespace TenonAdmin.Services;

/// <summary>角色授权入参:把一组菜单(权限码)全量授予某角色</summary>
public record SetRoleMenusInput
{
    /// <summary>目标角色 Id</summary>
    public long RoleId { get; init; }

    /// <summary>授予的菜单 Id 列表(全量替换该角色现有授权;空列表 = 收回全部)</summary>
    public IReadOnlyCollection<long> MenuIds { get; init; } = [];
}

/// <summary>批量角色菜单授权入参(对比矩阵视图跨角色一次事务提交)</summary>
public record SetRoleMenusBatchInput
{
    /// <summary>待全量替换授权的角色条目列表(按 RoleId 去重,后项覆盖前项)</summary>
    public IReadOnlyCollection<SetRoleMenusInput> Items { get; init; } = [];
}

/// <summary>用户-角色分配条目（支持可选 UTC 过期时间，null 表示永久有效）</summary>
public record UserRoleAssignment
{
    /// <summary>角色 Id</summary>
    public long RoleId { get; init; }

    /// <summary>授权到期时间（UTC，可空；null 表示永久有效）</summary>
    public DateTime? ExpiresAt { get; init; }
}

/// <summary>角色-用户分配条目（支持可选 UTC 过期时间，null 表示永久有效）</summary>
public record RoleUserAssignment
{
    /// <summary>用户 Id</summary>
    public long UserId { get; init; }

    /// <summary>授权到期时间（UTC，可空；null 表示永久有效）</summary>
    public DateTime? ExpiresAt { get; init; }
}

/// <summary>角色授权用户入参:把一组用户全量关联到某角色</summary>
public record SetRoleUsersInput
{
    /// <summary>目标角色 Id</summary>
    public long RoleId { get; init; }

    /// <summary>关联的用户 Id 列表(全量替换;空列表 = 收回全部)</summary>
    public IReadOnlyCollection<long> UserIds { get; init; } = [];

    /// <summary>可选带有效期分配列表；提供时优先于 <see cref="UserIds"/> 生效，否则保留已有未过期项的到期时间。</summary>
    public IReadOnlyCollection<RoleUserAssignment>? Assignments { get; init; }

    /// <summary>搭配 <see cref="UserIds"/> 使用时，标记管理员新显式勾选的用户 Id（允许重新授予曾过期项，未列出但已过期的陈旧项仍拒绝）。</summary>
    public IReadOnlyCollection<long>? ExplicitUserIds { get; init; }
}

/// <summary>角色数据范围入参</summary>
public record SetRoleDataScopeInput
{
    /// <summary>目标角色 Id</summary>
    public long RoleId { get; init; }

    /// <summary>范围类型(全部/本机构/本机构及以下/仅本人/自定义)</summary>
    public DataScopeType ScopeType { get; init; }

    /// <summary>自定义机构 Id 列表,仅 ScopeType=Custom 时有意义</summary>
    public IReadOnlyCollection<long>? CustomOrgIds { get; init; }
}
