using TenonAdmin.Core;

namespace TenonAdmin.Workflow;

/// <summary>
/// 流程定义 CRUD + 发布/停用 + 版本历史。方法全 <c>virtual</c>;
/// 消费者可继承覆写单步或前置 <c>TryAdd</c> 整体替换。
/// </summary>
public interface IWfDefinitionService
{
    /// <summary>分页查询定义(不含草稿模型)。</summary>
    Task<PagedList<WfDefinition>> PageAsync(
        WfDefinitionPageInput input,
        CancellationToken cancellationToken = default);

    /// <summary>取定义详情(含草稿模型)。</summary>
    Task<WfDefinitionDetailOutput> GetAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>新增定义 + 草稿版本 0;返回定义 Id。</summary>
    Task<long> AddAsync(WfDefinitionInput input, CancellationToken cancellationToken = default);

    /// <summary>更新元数据与草稿模型(不改已发布快照 / 不改 Status)。</summary>
    Task UpdateAsync(WfDefinitionInput input, CancellationToken cancellationToken = default);

    /// <summary>
    /// 发布:校验草稿 → 写入不可变版本快照 → <c>CurrentVersion++</c> → Status=Published。
    /// 返回新版本号。
    /// </summary>
    Task<int> PublishAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>停用:不可新发起;在途实例不受影响。</summary>
    Task DisableAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>软删定义。有在途实例则拒绝;已完结单据仍可按版本快照看详情。</summary>
    Task DeleteAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>已发布版本列表(Version≥1,按版本号降序)。</summary>
    Task<IReadOnlyList<WfDefinitionVersionOutput>> ListVersionsAsync(
        long definitionId,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// 面向业务发起方的已发布流程定义只读解析边界。独立于 <see cref="IWfDefinitionService"/> 替换，
/// 避免给管理端接口加方法破坏既有消费方实现；仅解析未软删的已发布定义（<c>Status == Published</c> 且 <c>CurrentVersion &gt;= 1</c>），
/// 可见范围限定为：当前 <c>IOrgScoped</c> 数据范围、调用方所属机构（<c>CreateOrgId == currentUser.OrgId</c>）或全局共享定义（<c>CreateOrgId == null</c>），
/// 不会泄露其他未授权机构的流程定义。
/// </summary>
public interface IWfPublishedDefinitionReader
{
    /// <summary>按定义 Id 解析可见的当前已发布版本；不存在、未发布、已停用、已软删、版本缺失或超出可见范围时返回 <see langword="null"/>。</summary>
    Task<WfPublishedDefinitionOutput?> GetPublishedAsync(
        long definitionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 按去空白后的精确流程名称解析可见的当前已发布版本。
    /// 若存在多条可见的同名已发布定义，优先匹配当前用户机构（<c>CreateOrgId == currentUser.OrgId</c>）唯一记录，
    /// 其次匹配全局共享定义（<c>CreateOrgId == null</c>）唯一记录；仍无法唯一消歧时抛出
    /// <see cref="WorkflowErrorCode.DefinitionNameAmbiguous"/>。
    /// </summary>
    Task<WfPublishedDefinitionOutput?> GetPublishedByNameAsync(
        string name,
        CancellationToken cancellationToken = default);
}
