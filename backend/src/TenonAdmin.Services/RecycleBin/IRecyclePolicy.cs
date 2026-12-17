using TenonAdmin.Core;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Services;

/// <summary>
/// 按实体泛型的回收站生命周期策略守卫接口（零具体业务耦合扩展接缝）。
/// <para>
/// 支持通过 <c>IEnumerable&lt;IRecyclePolicy&lt;TEntity&gt;&gt;</c> 多重注册并按注册顺序依次调用；
/// 无任何注册时保持默认兼容行为。
/// </para>
/// </summary>
/// <typeparam name="TEntity">软删除实体类型（继承 <see cref="BaseEntity"/>）</typeparam>
public interface IRecyclePolicy<TEntity> where TEntity : BaseEntity
{
    /// <summary>
    /// 在恢复事务内、执行 <c>IRepository&lt;TEntity&gt;.RestoreAsync</c> 之前调用。
    /// <para>此时 <paramref name="deletedEntity"/> 的 <c>IsDelete == true</c>，受唯一索引约束的字符串列仍带有 <c>_del_{id}</c> 后缀；允许抛出 <see cref="AdminException"/> 拒绝恢复。</para>
    /// </summary>
    Task BeforeRestoreAsync(TEntity deletedEntity, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    /// <summary>
    /// 在同一恢复事务内、<c>IsDelete</c> 已置回 <c>false</c> 且唯一列后缀已还原之后调用。
    /// <para>便于下游消费方复用基于当前可见表的完整性校验器做写后不变量复验；抛出异常时整笔恢复事务原子回滚，且提交后缓存失效回调不会触发。</para>
    /// </summary>
    Task AfterRestoreAsync(TEntity restoredEntity, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    /// <summary>
    /// 在彻底删除事务内、清理关联表及执行物理硬删之前调用。
    /// <para>允许抛出 <see cref="AdminException"/> 拒绝彻底删除并原子回滚事务。</para>
    /// </summary>
    Task BeforePurgeAsync(TEntity deletedEntity, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
