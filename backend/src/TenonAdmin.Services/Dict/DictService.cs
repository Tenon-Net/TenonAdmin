using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Services;

/// <summary>
/// <see cref="IDictService"/> 默认实现。<see cref="GetItemsByTypeAsync"/> 是前端下拉的热路径读,
/// 走读穿透缓存(命中直接返回,未命中查库回填);字典类型/项的任何增删改都显式失效对应类型的
/// 缓存并广播 <see cref="DictChangedEvent"/>,变更即时生效、订阅者也能感知(如跨节点场景)。
/// </summary>
public class DictService(
    IRepository<SysDictType> types,
    IRepository<SysDictItem> items,
    ICacheProvider cache,
    AdminCacheOptions cacheOptions,
    IEventBus events) : IDictService
{
    /// <inheritdoc />
    public virtual async Task<PagedList<SysDictType>> PageTypesAsync(DictTypePageInput input) =>
        await types.AsQueryable()
            .WhereIF(!string.IsNullOrEmpty(input.Code), t => t.Code.Contains(input.Code!))
            .WhereIF(!string.IsNullOrEmpty(input.Name), t => t.Name.Contains(input.Name!))
            .OrderBy(t => t.Sort)
            .OrderBy(t => t.Id)
            .ToPagedListAsync(input.Current, input.Size);

    /// <inheritdoc />
    public virtual async Task<SysDictType> GetTypeAsync(long id)
    {
        var type = await types.GetByIdAsync(id);
        AdminException.ThrowIf(type is null, ErrorCode.DictTypeNotFound);
        return type!;
    }

    /// <inheritdoc />
    public virtual async Task<long> AddTypeAsync(DictTypeInput input)
    {
        // 查重纳入软删行:唯一索引覆盖已软删行,漏检会撞库唯一约束抛原生 500(P1-10)
        AdminException.ThrowIf(
            await types.AsQueryable().ClearFilter<ISoftDelete>().AnyAsync(t => t.Code == input.Code),
            ErrorCode.DictTypeCodeExists);

        var entity = new SysDictType
        {
            Code = input.Code,
            Name = input.Name,
            Sort = input.Sort,
            Enabled = input.Enabled,
            Remark = input.Remark,
        };
        await types.InsertAsync(entity);
        return entity.Id;
    }

    /// <inheritdoc />
    public virtual async Task UpdateTypeAsync(long id, DictTypeInput input)
    {
        types.Db.EnsureAfterCommitSupported();
        // Code 创建后不可变:只改 Name/Sort/Enabled/Remark,不动 entity.Code
        var entity = await GetTypeAsync(id);
        AdminException.ThrowIf(entity.IsSystem && (entity.Code != input.Code || !input.Enabled),
            ErrorCode.SystemDictProtected);
        entity.Name = input.Name;
        entity.Sort = input.Sort;
        entity.Enabled = input.Enabled;
        entity.Remark = input.Remark;
        await types.UpdateAsync(entity);
        await InvalidateAsync(entity.Code);
    }

    /// <inheritdoc />
    public virtual async Task DeleteTypeAsync(long id)
    {
        types.Db.EnsureAfterCommitSupported();
        await types.Db.ExecuteInTransactionAsync(async () =>
        {
            var entity = await GetTypeAsync(id);
            await EnsureTypesDeletableAsync([entity]);
            await types.DeleteAsync(id);
            await SoftDeleteItemsByTypeCodeAsync(entity.Code);
            await InvalidateAsync(entity.Code);
        });
    }

    /// <inheritdoc />
    public virtual async Task DeleteTypesBatchAsync(IReadOnlyCollection<long> ids)
    {
        if (ids.Count == 0) return;
        types.Db.EnsureAfterCommitSupported();
        var idList = ids.Distinct().ToList();
        await types.Db.ExecuteInTransactionAsync(async () =>
        {
            var targets = await types.AsQueryable().Where(t => idList.Contains(t.Id)).ToListAsync();
            if (targets.Count == 0) return;
            await EnsureTypesDeletableAsync(targets);
            foreach (var t in targets)
            {
                await types.DeleteAsync(t.Id);
                await SoftDeleteItemsByTypeCodeAsync(t.Code);
                await InvalidateAsync(t.Code);
            }
        });
    }

    /// <summary>在删除任何类型前检查全部目标，避免级联删除内置项。</summary>
    protected virtual async Task EnsureTypesDeletableAsync(IReadOnlyCollection<SysDictType> targets)
    {
        if (targets.Count == 0) return;
        foreach (var type in targets)
        {
            AdminException.ThrowIf(type.Id < 1000, ErrorCode.SeedDataProtected);
            AdminException.ThrowIf(type.IsSystem, ErrorCode.SystemDictProtected);
        }

        var codes = targets.Select(t => t.Code).ToList();
        AdminException.ThrowIf(
            await items.AsQueryable().ClearFilter<ISoftDelete>()
                .AnyAsync(i => codes.Contains(i.DictTypeCode) && i.IsSystem == true),
            ErrorCode.SystemDictProtected);
    }

    /// <summary>软删除指定字典类型下所有未删除的字典项，保留历史审计记录；物理清理由回收站 Purge 执行。</summary>
    protected virtual async Task SoftDeleteItemsByTypeCodeAsync(string typeCode)
    {
        var itemIds = await items.AsQueryable()
            .Where(i => i.DictTypeCode == typeCode)
            .Select(i => i.Id)
            .ToListAsync();
        foreach (var itemId in itemIds)
            await items.DeleteAsync(itemId);
    }

    /// <inheritdoc />
    public virtual async Task<IReadOnlyList<SysDictItem>> GetItemsByTypeAsync(string typeCode)
    {
        if (types.Db.Ado.Transaction is not null)
        {
            // 事务内读取本事务写入但尚未提交的最新值时，绝不回填共享缓存，避免外层回滚后污染后续请求。
            return await QueryEnabledItemsAsync(typeCode) ?? [];
        }

        var key = CacheKeys.DictItems(typeCode);
        var cached = await cache.GetAsync<List<SysDictItem>>(key);
        if (cached is not null) return cached;

        var list = await QueryEnabledItemsAsync(typeCode);
        if (list is null) return [];

        var ttl = cacheOptions.PermissionMinutes > 0 ? TimeSpan.FromMinutes(cacheOptions.PermissionMinutes) : (TimeSpan?)null;
        await cache.SetAsync(key, list, ttl);
        return list;
    }

    /// <inheritdoc />
    public virtual async Task<PagedList<SysDictItem>> PageItemsAsync(DictItemPageInput input) =>
        await items.AsQueryable()
            .Where(i => i.DictTypeCode == input.TypeCode)
            .OrderBy(i => i.Sort)
            .OrderBy(i => i.Id)
            .ToPagedListAsync(input.Current, input.Size);

    /// <inheritdoc />
    public virtual async Task<long> AddItemAsync(DictItemInput input)
    {
        types.Db.EnsureAfterCommitSupported();
        AdminException.ThrowIf(
            !await types.AnyAsync(t => t.Code == input.DictTypeCode),
            ErrorCode.DictTypeNotFound);

        // 仅校验未删除的活跃字典项唯一性：SysDictItem 无唯一索引且未纳入回收站，保留软删行供历史审计并允许同编码重建。
        AdminException.ThrowIf(
            await items.AsQueryable()
                .AnyAsync(i => i.DictTypeCode == input.DictTypeCode && i.Value == input.Value),
            ErrorCode.DictItemValueExists);

        var entity = new SysDictItem
        {
            DictTypeCode = input.DictTypeCode,
            Label = input.Label,
            Value = input.Value,
            Sort = input.Sort,
            Enabled = input.Enabled,
        };
        await items.InsertAsync(entity);
        await InvalidateAsync(input.DictTypeCode);
        return entity.Id;
    }

    /// <inheritdoc />
    public virtual async Task UpdateItemAsync(long id, DictItemInput input)
    {
        types.Db.EnsureAfterCommitSupported();
        var entity = await items.GetByIdAsync(id);
        AdminException.ThrowIf(entity is null, ErrorCode.DictItemNotFound);

        AdminException.ThrowIf(entity!.IsSystem &&
            (entity.DictTypeCode != input.DictTypeCode || entity.Value != input.Value || !input.Enabled),
            ErrorCode.SystemDictProtected);

        AdminException.ThrowIf(
            !await types.AnyAsync(t => t.Code == input.DictTypeCode),
            ErrorCode.DictTypeNotFound);

        // 仅校验未删除的活跃字典项唯一性，避免已软删的历史项阻断同编码重建或改值。
        AdminException.ThrowIf(
            await items.AsQueryable()
                .AnyAsync(i => i.DictTypeCode == input.DictTypeCode && i.Value == input.Value && i.Id != id),
            ErrorCode.DictItemValueExists);

        var oldTypeCode = entity.DictTypeCode;
        entity.DictTypeCode = input.DictTypeCode;
        entity.Label = input.Label;
        entity.Value = input.Value;
        entity.Sort = input.Sort;
        entity.Enabled = input.Enabled;
        await items.UpdateAsync(entity);

        // 挂靠类型变了:新旧两个类型的缓存都要失效
        if (oldTypeCode != input.DictTypeCode) await InvalidateAsync(oldTypeCode);
        await InvalidateAsync(input.DictTypeCode);
    }

    /// <inheritdoc />
    public virtual async Task DeleteItemAsync(long id)
    {
        types.Db.EnsureAfterCommitSupported();
        var entity = await items.GetByIdAsync(id);
        AdminException.ThrowIf(entity is null, ErrorCode.DictItemNotFound);
        AdminException.ThrowIf(entity!.Id < 1000, ErrorCode.SeedDataProtected);
        AdminException.ThrowIf(entity.IsSystem, ErrorCode.SystemDictProtected);

        await items.DeleteAsync(id);
        await InvalidateAsync(entity.DictTypeCode);
    }

    /// <inheritdoc />
    public virtual async Task DeleteItemsBatchAsync(IReadOnlyCollection<long> ids)
    {
        if (ids.Count == 0) return;
        types.Db.EnsureAfterCommitSupported();
        var idList = ids.Distinct().ToList();
        await types.Db.ExecuteInTransactionAsync(async () =>
        {
            var targets = await items.AsQueryable().Where(i => idList.Contains(i.Id)).ToListAsync();
            if (targets.Count == 0) return;
            foreach (var it in targets)
            {
                AdminException.ThrowIf(it.Id < 1000, ErrorCode.SeedDataProtected);
                AdminException.ThrowIf(it.IsSystem, ErrorCode.SystemDictProtected);
            }
            foreach (var it in targets) await items.DeleteAsync(it.Id);
            foreach (var code in targets.Select(i => i.DictTypeCode).Distinct()) await InvalidateAsync(code);
        });
    }

    private async Task<List<SysDictItem>?> QueryEnabledItemsAsync(string typeCode)
    {
        // 类型不存在或已停用 → 下拉空(与项 Enabled 过滤同口径)。UpdateType 已 Invalidate,不会读到停用前的缓存。
        var type = await types.GetFirstAsync(t => t.Code == typeCode);
        if (type is null || !type.Enabled) return null;

        return await items.AsQueryable()
            .Where(i => i.DictTypeCode == typeCode && i.Enabled == true)
            .OrderBy(i => i.Sort)
            .OrderBy(i => i.Id)
            .ToListAsync();
    }

    /// <summary>失效某字典类型的项缓存,并广播变更事件(若在托管事务内则延后至最外层提交后独立执行),供订阅者感知。</summary>
    private Task InvalidateAsync(string typeCode) =>
        types.Db.RunAfterCommitAsync(
            () => cache.RemoveAsync(CacheKeys.DictItems(typeCode)),
            () => events.PublishAsync(new DictChangedEvent(typeCode)).AsTask());
}
