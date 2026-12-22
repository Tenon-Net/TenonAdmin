using TenonAdmin.Core;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Workflow;

/// <summary>
/// 工作流服务共用的按定义收窄版本/实例查询辅助。
/// 各服务仍保留自身 <c>protected virtual</c> 入口以维持可替换性，默认实现委托到此避免重复查询代码。
/// </summary>
internal static class WfDefinitionQueryHelper
{
    /// <summary>按定义 Id 查询已发布版本 Id 列表；未指定定义返回 <see langword="null"/>（不过滤）。</summary>
    public static async Task<List<long>?> ResolvePublishedVersionIdsAsync(
        IRepository<WfDefinitionVersion> versions,
        long? definitionId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (definitionId is not > 0)
            return null;

        return await versions.AsQueryable()
            .Where(v => v.DefinitionId == definitionId.Value && v.Version >= 1)
            .Select(v => v.Id)
            .ToListAsync();
    }

    /// <summary>按定义 Id 收窄实例 Id 列表；未指定定义返回 <see langword="null"/>（不过滤）。</summary>
    public static async Task<List<long>?> ResolveInstanceIdsByDefinitionAsync(
        IRepository<WfDefinitionVersion> versions,
        IRepository<WfInstance> instances,
        long? definitionId,
        CancellationToken cancellationToken)
    {
        var versionIds = await ResolvePublishedVersionIdsAsync(versions, definitionId, cancellationToken);
        if (versionIds is null)
            return null;
        if (versionIds.Count == 0)
            return [];

        return await instances.AsQueryable()
            .ClearFilter<IOrgScoped>()
            .Where(i => versionIds.Contains(i.DefinitionVersionId))
            .Select(i => i.Id)
            .ToListAsync();
    }

    /// <summary>构造标准化空分页结果。</summary>
    public static PagedList<T> EmptyPage<T>(PageInputBase input) => new()
    {
        Current = input.Current <= 0 ? 1 : input.Current,
        Size = input.Size <= 0 ? 20 : input.Size,
        Total = 0,
        Items = [],
    };
}
