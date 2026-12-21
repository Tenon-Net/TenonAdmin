namespace TenonAdmin.Core;

/// <summary>
/// 雪花 ID 配置(对应 <c>TenonAdmin:Id</c> 节,设计 §12)。
/// </summary>
public class AdminIdOptions
{
    /// <summary>
    /// 机器号(0–63)。<b>单机部署不配即可</b>:同机多进程由 <see cref="WorkerIdLease"/> 用文件锁自动错开;
    /// <b>跨机器/跨容器必须为每个实例配置不同值</b>,否则不同实例同毫秒发号会撞 Id。
    /// 对应 <c>TenonAdmin:Id:WorkerId</c>。
    /// <para><c>null</c> = 未显式配置：同机抢文件锁，共享库则在 <c>sys_worker_lease</c> 上从 0 试到 63
    /// 谁插入成功谁用谁。显式写 <c>0</c> 不再自动换号，只登记该号；与另一个活实例撞号则启动失败。</para>
    /// </summary>
    public int? WorkerId { get; set; }

    /// <summary>
    /// 同机文件锁目录,对应 <c>TenonAdmin:Id:WorkerIdLockDir</c>。
    /// 空则用 <see cref="WorkerIdLease.PreferredLockDir"/>,写不进去再退
    /// <see cref="WorkerIdLease.FallbackLockDir"/>。
    /// </summary>
    public string? WorkerIdLockDir { get; set; }

    /// <summary>
    /// 雪花 ID 纪元(基准 UTC 时间),对应 <c>TenonAdmin:Id:Epoch</c>。
    /// <para><c>null</c> = 使用默认纪元 <see cref="SnowflakeIdGenerator.DefaultEpoch"/>
    /// (<c>2020-02-20T02:20:02Z</c>,对齐 Yitter 默认纪元)。</para>
    /// <para>在配置文件中建议使用带 <c>Z</c> 或显式时区偏移的 ISO-8601 字符串(如
    /// <c>"2025-03-04T00:00:00Z"</c>),避免容器与本机时区不同导致纪元漂移。</para>
    /// <para><b>警示:</b>仅适用于全新库或已确认号段不重叠的老平台迁移对齐。对已发号的生产库修改纪元
    /// (尤其是往后挪)可能导致新 ID 与历史 ID 冲突、破坏按 Id 排序的时间序,并缩小启动期动态种子地板
    /// (<see cref="SnowflakeIdGenerator.CurrentFloor(DateTimeOffset, TimeProvider?)"/>)。</para>
    /// </summary>
    public DateTimeOffset? Epoch { get; set; }
}
