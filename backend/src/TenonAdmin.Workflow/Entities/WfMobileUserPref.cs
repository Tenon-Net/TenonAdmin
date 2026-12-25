using SqlSugar;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Workflow;

/// <summary>
/// 用户手机免登审批个人开关偏好（<c>wf_mobile_user_pref</c>）。
/// 与节点级 <see cref="WfNodeProps.AllowMobileApproval"/> 共同构成两层控制；
/// 继承 <see cref="BaseEntity"/>（非 <c>DataEntity</c>），确保匿名 H5 与跨机构通知链路均能按 UserId 读取。
/// </summary>
[SugarTable("wf_mobile_user_pref", TableDescription = "工作流手机免登审批个人偏好")]
[SugarIndex("uk_wf_mobile_pref_user", nameof(UserId), OrderByType.Asc, IsUnique = true)]
public class WfMobileUserPref : BaseEntity
{
    [SugarColumn(ColumnDescription = "用户 Id")]
    public long UserId { get; set; }

    [SugarColumn(ColumnDescription = "是否允许签发手机免登审批链接与提取码")]
    public bool Enabled { get; set; }
}
