using TenonAdmin.Core;

namespace TenonAdmin.Services;

/// <summary>角色新增/编辑入参(增改共用同一份字段)。</summary>
public record RoleInput
{
    /// <summary>角色名称</summary>
    public string Name { get; init; } = "";

    /// <summary>角色编码(唯一)</summary>
    public string Code { get; init; } = "";

    /// <summary>排序(小在前)</summary>
    public int Sort { get; init; }

    /// <summary>是否启用</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>备注</summary>
    public string? Remark { get; init; }

    /// <summary>
    /// 是否可被非超管转授给他人(QA36)。角色定义本身即超管专属操作(见 <see cref="RoleService"/>),
    /// 故此处不加额外访问控制;留空/false 与显式声明"不可转授"同义(安全默认)。
    /// </summary>
    public bool? IsDelegatable { get; init; }
}

/// <summary>角色分页查询入参:在通用分页基础上加角色名称模糊过滤。</summary>
public record RolePageInput : PageInputBase
{
    /// <summary>角色名称(模糊匹配,可选)</summary>
    public string? Name { get; init; }
}

/// <summary>复制角色入参：保留源角色定义，并可按需克隆菜单权限与机构数据范围配置。</summary>
public record RoleCopyInput
{
    /// <summary>新角色名称（留空自动追加“-副本”后缀）</summary>
    public string? Name { get; init; }

    /// <summary>新角色编码（留空基于源编码自动生成唯一编码）</summary>
    public string? Code { get; init; }

    /// <summary>是否同时复制源角色的菜单与按钮授权（默认 true）</summary>
    public bool CopyMenus { get; init; } = true;

    /// <summary>是否同时复制源角色的数据范围配置（默认 true）</summary>
    public bool CopyDataScope { get; init; } = true;
}
