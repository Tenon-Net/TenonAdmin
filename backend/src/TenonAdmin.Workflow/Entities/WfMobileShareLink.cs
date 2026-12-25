using SqlSugar;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Workflow;

/// <summary>
/// 移动端免登分享审批凭证（<c>wf_mobile_share_link</c>）。
/// 一单一链绑定 <c>(InstanceId, TaskId, ActorId, UserId)</c>；对外 URL 凭证与 4 位提取码仅存 SHA-256 哈希，不落明文。
/// 继承 <see cref="BaseEntity"/> 而非 <c>DataEntity</c>：匿名 H5 读取与跨机构办理人访问不能被 <c>IOrgScoped</c> 拦截；
/// 管理端分页与撤销改为显式 inner join <see cref="WfInstance"/> 继承机构数据范围。
/// </summary>
[SugarTable("wf_mobile_share_link", TableDescription = "工作流移动端分享审批凭证")]
[SugarIndex("uk_wf_mobile_share_token", nameof(TokenHash), OrderByType.Asc, IsUnique = true)]
[SugarIndex("idx_wf_mobile_share_task_user", nameof(TaskId), OrderByType.Asc, nameof(UserId), OrderByType.Asc)]
[SugarIndex("idx_wf_mobile_share_instance", nameof(InstanceId), OrderByType.Asc)]
public class WfMobileShareLink : BaseEntity
{
    [SugarColumn(ColumnDescription = "凭证作用域(1 单任务)")]
    public WfMobileShareScope Scope { get; set; } = WfMobileShareScope.SingleTask;

    /// <summary>对外高熵随机 URL 凭证的 SHA-256 小写 hex。</summary>
    [SugarColumn(Length = 64, ColumnDescription = "URL 凭证 SHA-256 哈希")]
    public string TokenHash { get; set; } = "";

    /// <summary>提取码随机盐（Base64Url / hex）。</summary>
    [SugarColumn(Length = 32, ColumnDescription = "提取码盐")]
    public string CodeSalt { get; set; } = "";

    /// <summary>4 位数字提取码加盐 SHA-256 小写 hex。</summary>
    [SugarColumn(Length = 64, ColumnDescription = "提取码 SHA-256 哈希")]
    public string CodeHash { get; set; } = "";

    /// <summary>解锁后签发的浏览器会话票据哈希；为空表示未解锁。</summary>
    [SugarColumn(Length = 64, IsNullable = true, ColumnDescription = "解锁票据 SHA-256 哈希")]
    public string? UnlockTicketHash { get; set; }

    [SugarColumn(IsNullable = true, ColumnDescription = "解锁票据过期时间(UTC)")]
    public DateTime? UnlockExpiresAtUtc { get; set; }

    [SugarColumn(ColumnDescription = "流程实例 Id")]
    public long InstanceId { get; set; }

    [SugarColumn(ColumnDescription = "审批任务 Id")]
    public long TaskId { get; set; }

    [SugarColumn(ColumnDescription = "任务办理人分配行 Id")]
    public long ActorId { get; set; }

    [SugarColumn(ColumnDescription = "绑定的办理人用户 Id")]
    public long UserId { get; set; }

    [SugarColumn(Length = 64, ColumnDescription = "审批节点 Id")]
    public string NodeId { get; set; } = "";

    [SugarColumn(ColumnDescription = "凭证状态(1 有效 / 2 锁定 / 3 已撤销 / 4 已替换)")]
    public WfMobileShareStatus Status { get; set; } = WfMobileShareStatus.Active;

    [SugarColumn(ColumnDescription = "连续输错提取码次数")]
    public int FailedVerifyCount { get; set; }

    [SugarColumn(ColumnDescription = "链接过期时间(UTC)")]
    public DateTime ExpiresAtUtc { get; set; }

    [SugarColumn(IsNullable = true, ColumnDescription = "首次解锁时间(UTC)")]
    public DateTime? UnlockedAtUtc { get; set; }

    [SugarColumn(IsNullable = true, ColumnDescription = "写决断消费时间(UTC)")]
    public DateTime? ConsumedAtUtc { get; set; }

    [SugarColumn(IsNullable = true, ColumnDescription = "已消费动作")]
    public WfTaskAction? ConsumedAction { get; set; }

    [SugarColumn(IsNullable = true, ColumnDescription = "撤销时间(UTC)")]
    public DateTime? RevokedAtUtc { get; set; }

    [SugarColumn(IsNullable = true, ColumnDescription = "撤销人用户 Id")]
    public long? RevokedByUserId { get; set; }

    [SugarColumn(IsNullable = true, ColumnDescription = "签发触发人用户 Id(自动签发为空)")]
    public long? IssuedByUserId { get; set; }
}
