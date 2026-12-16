namespace TenonAdmin.Core;

/// <summary>
/// 已落盘的存储对象元数据条目，供后台孤儿清理等扫描任务读取。
/// </summary>
/// <param name="RelativePath">相对于存储根的路径（统一以正斜杠分隔）。</param>
/// <param name="LastModifiedUtc">物理对象的最后修改时间（UTC）。</param>
public sealed record StoredFileEntry(string RelativePath, DateTimeOffset LastModifiedUtc);

/// <summary>
/// 可选的文件存储枚举扩展点：支持列出存储根下已存在的物理文件，
/// 供 <c>FileGcService</c> 在宽限期后清扫无 <c>sys_file</c> 引用的孤儿文件。
/// <para>刻意独立于 <see cref="IFileStorage"/>，避免破坏既有的消费方自定义存储实现。</para>
/// </summary>
public interface IEnumerableFileStorage
{
    /// <summary>异步枚举存储根下的所有正式文件条目（不包含临时分片目录）。</summary>
    IAsyncEnumerable<StoredFileEntry> ListFilesAsync(CancellationToken cancellationToken = default);
}
