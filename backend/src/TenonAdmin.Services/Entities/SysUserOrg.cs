using SqlSugar;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Services;

/// <summary>
/// 用户兼职机构关联（主属机构仍存于 <see cref="SysUser.OrgId"/>）。
/// 用于兼职数据范围合并、按机构筛选用户列表与工作流部门/岗位审批人解析；
/// 软删用户时暂保留记录以便回收站恢复，彻底删除（Purge）时物理清理。
/// </summary>
[SugarTable("sys_user_org", TableDescription = "用户兼职机构关联")]
[SugarIndex("idx_sys_user_org", nameof(UserId), OrderByType.Asc, nameof(OrgId), OrderByType.Asc, IsUnique = true)]
public class SysUserOrg : BaseEntity
{
    [SugarColumn(ColumnDescription = "用户 Id")]
    public long UserId { get; set; }

    [SugarColumn(ColumnDescription = "兼职机构 Id")]
    public long OrgId { get; set; }

    /// <summary>兼职机构下的岗位 Id（可空，空则只表示兼职隶属该机构）。</summary>
    [SugarColumn(IsNullable = true, ColumnDescription = "兼职职位 Id")]
    public long? PositionId { get; set; }
}
