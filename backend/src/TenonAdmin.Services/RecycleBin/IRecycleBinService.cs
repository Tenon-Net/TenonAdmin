using TenonAdmin.Core;

namespace TenonAdmin.Services;

/// <summary>
/// 全局回收站领域服务契约——按实体类型分页查看已软删记录、恢复或彻底删除。
/// </summary>
public interface IRecycleBinService
{
    /// <summary>分页列出指定类型的已软删记录；不支持的类型抛 <see cref="ErrorCode.RecycleInvalidType"/>。</summary>
    Task<PagedList<RecycleBinItem>> PageAsync(
        string type,
        RecycleBinPageInput input,
        CancellationToken cancellationToken = default);

    /// <summary>恢复指定类型的已软删记录；目标不存在或未处于软删态抛 <see cref="ErrorCode.RecycleNotFound"/>。</summary>
    Task RestoreAsync(
        string type,
        long id,
        CancellationToken cancellationToken = default);

    /// <summary>彻底物理删除指定类型的已软删记录并清理关联数据；目标不存在或未处于软删态抛 <see cref="ErrorCode.RecycleNotFound"/>。</summary>
    Task PurgeAsync(
        string type,
        long id,
        CancellationToken cancellationToken = default);
}
