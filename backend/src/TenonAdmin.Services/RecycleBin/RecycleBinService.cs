using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Services;

/// <summary>
/// <see cref="IRecycleBinService"/> 默认实现。
/// <para>
/// 核心保证：
/// <list type="number">
///   <item><description>彻底删除（<see cref="PurgeAsync"/>）对全部类型统一核验内置保护与 <c>IsDelete == true</c> 已软删态，未软删记录绝不提前清理关联表或执行物理硬删；关联清理、<see cref="IRecyclePolicy{TEntity}.BeforePurgeAsync"/> 与 <c>HardDeleteAsync</c> 在同一事务内原子执行。</description></item>
///   <item><description>恢复（<see cref="RestoreAsync"/>）在同一事务内统一完成软删态确认、内置引用一致性校验、<see cref="IRecyclePolicy{TEntity}.BeforeRestoreAsync"/>、唯一列还原与 <c>IsDelete = false</c>、重读实体执行 <see cref="IRecyclePolicy{TEntity}.AfterRestoreAsync"/>；所有缓存失效与变更事件统一经 <c>RunAfterCommitAsync</c> 在最外层事务提交后触发。</description></item>
///   <item><description>全部公开方法与各实体子步骤均为 <c>virtual</c>，支持前置注册替换、子类单步覆写及多重 <see cref="IRecyclePolicy{TEntity}"/> 策略注入。</description></item>
/// </list>
/// </para>
/// </summary>
public class RecycleBinService(
    ISqlSugarClient db,
    IServiceProvider sp,
    IRbacService rbac,
    ICacheProvider cache,
    IEventBus? events = null) : IRecycleBinService
{
    /// <inheritdoc />
    public virtual Task<PagedList<RecycleBinItem>> PageAsync(
        string type,
        RecycleBinPageInput input,
        CancellationToken cancellationToken = default) => type switch
    {
        "user" => ListAsync<SysUser>(input, e => e.Account + " / " + e.Name, null, cancellationToken),
        "role" => ListAsync<SysRole>(input, e => e.Name, e => e.Code, cancellationToken),
        "org" => ListAsync<SysOrg>(input, e => e.Name, e => e.Code, cancellationToken),
        "position" => ListAsync<SysPosition>(input, e => e.Name, e => e.Code, cancellationToken),
        "module" => ListAsync<SysModule>(input, e => e.Title, e => e.Code, cancellationToken),
        "config" => ListAsync<SysConfig>(input, e => e.Name, e => e.ConfigKey, cancellationToken),
        "dict" => ListAsync<SysDictType>(input, e => e.Name, e => e.Code, cancellationToken),
        "menu" => ListAsync<SysMenu>(input, e => e.Title, e => e.Permission, cancellationToken),
        "job" => ListAsync<SysJob>(input, e => e.Name, e => e.Code, cancellationToken),
        _ => throw new AdminException(ErrorCode.RecycleInvalidType),
    };

    /// <inheritdoc />
    public virtual Task RestoreAsync(
        string type,
        long id,
        CancellationToken cancellationToken = default) => type switch
    {
        "user" => RestoreUserAsync(id, cancellationToken),
        "role" => RestoreRoleAsync(id, cancellationToken),
        "org" => RestoreOrgAsync(id, cancellationToken),
        "position" => RestorePositionAsync(id, cancellationToken),
        "module" => RestoreModuleAsync(id, cancellationToken),
        "config" => RestoreConfigAsync(id, cancellationToken),
        "dict" => RestoreDictTypeAsync(id, cancellationToken),
        "menu" => RestoreMenuAsync(id, cancellationToken),
        "job" => RestoreJobAsync(id, cancellationToken),
        _ => throw new AdminException(ErrorCode.RecycleInvalidType),
    };

    /// <inheritdoc />
    public virtual Task PurgeAsync(
        string type,
        long id,
        CancellationToken cancellationToken = default) => type switch
    {
        "user" => PurgeUserAsync(id, cancellationToken),
        "role" => PurgeRoleAsync(id, cancellationToken),
        "org" => PurgeOrgAsync(id, cancellationToken),
        "position" => PurgePositionAsync(id, cancellationToken),
        "module" => PurgeModuleAsync(id, cancellationToken),
        "config" => PurgeConfigAsync(id, cancellationToken),
        "dict" => PurgeDictTypeAsync(id, cancellationToken),
        "menu" => PurgeMenuAsync(id, cancellationToken),
        "job" => PurgeJobAsync(id, cancellationToken),
        _ => throw new AdminException(ErrorCode.RecycleInvalidType),
    };

    // ── Restore 子步骤 ───────────────────────────────────────────────────

    protected virtual Task RestoreUserAsync(long id, CancellationToken cancellationToken = default) =>
        ExecuteRestoreAsync<SysUser>(
            id,
            validateReferencesAsync: ValidateUserReferencesAsync,
            afterRepoRestoreInTxAsync: null,
            registerAfterCommitAsync: restored => db.RunAfterCommitAsync(
                () => cache.RemoveAsync(CacheKeys.UserPermissions(restored.Id)),
                () => cache.RemoveAsync(CacheKeys.UserDataScope(restored.Id)),
                () => cache.IncrementAsync(CacheKeys.PortalGeneration)),
            cancellationToken: cancellationToken);

    protected virtual Task RestoreRoleAsync(long id, CancellationToken cancellationToken = default) =>
        ExecuteRestoreAsync<SysRole>(
            id,
            validateReferencesAsync: null,
            afterRepoRestoreInTxAsync: null,
            registerAfterCommitAsync: restored => db.RunAfterCommitAsync(
                () => rbac.InvalidateByRoleAsync(restored.Id)),
            cancellationToken: cancellationToken);

    protected virtual Task RestoreOrgAsync(long id, CancellationToken cancellationToken = default) =>
        ExecuteRestoreAsync<SysOrg>(
            id,
            validateReferencesAsync: ValidateOrgReferencesAsync,
            afterRepoRestoreInTxAsync: null,
            registerAfterCommitAsync: _ => db.RunAfterCommitAsync(
                () => rbac.InvalidateAllScopesAsync()),
            cancellationToken: cancellationToken);

    protected virtual Task RestorePositionAsync(long id, CancellationToken cancellationToken = default) =>
        ExecuteRestoreAsync<SysPosition>(
            id,
            validateReferencesAsync: null,
            afterRepoRestoreInTxAsync: null,
            registerAfterCommitAsync: null,
            cancellationToken: cancellationToken);

    protected virtual Task RestoreModuleAsync(long id, CancellationToken cancellationToken = default) =>
        ExecuteRestoreAsync<SysModule>(
            id,
            validateReferencesAsync: null,
            afterRepoRestoreInTxAsync: null,
            registerAfterCommitAsync: _ => db.RunAfterCommitAsync(
                () => cache.IncrementAsync(CacheKeys.PortalGeneration)),
            cancellationToken: cancellationToken);

    protected virtual Task RestoreConfigAsync(long id, CancellationToken cancellationToken = default) =>
        ExecuteRestoreAsync<SysConfig>(
            id,
            validateReferencesAsync: null,
            afterRepoRestoreInTxAsync: null,
            registerAfterCommitAsync: restored => db.RunAfterCommitAsync(
                () => cache.RemoveAsync(CacheKeys.Config(restored.ConfigKey)),
                () => PublishEventAsync(new ConfigChangedEvent(restored.ConfigKey))),
            cancellationToken: cancellationToken);

    protected virtual Task RestoreDictTypeAsync(long id, CancellationToken cancellationToken = default) =>
        ExecuteRestoreAsync<SysDictType>(
            id,
            validateReferencesAsync: null,
            afterRepoRestoreInTxAsync: null,
            registerAfterCommitAsync: restored => db.RunAfterCommitAsync(
                () => cache.RemoveAsync(CacheKeys.DictItems(restored.Code)),
                () => PublishEventAsync(new DictChangedEvent(restored.Code))),
            cancellationToken: cancellationToken);

    protected virtual Task RestoreMenuAsync(long id, CancellationToken cancellationToken = default) =>
        ExecuteRestoreAsync<SysMenu>(
            id,
            validateReferencesAsync: ValidateMenuReferencesAsync,
            afterRepoRestoreInTxAsync: null,
            registerAfterCommitAsync: restored => db.RunAfterCommitAsync(
                () => rbac.InvalidatePermissionsByMenuAsync(restored.Id),
                () => cache.IncrementAsync(CacheKeys.PortalGeneration)),
            cancellationToken: cancellationToken);

    /// <summary>
    /// 恢复定时任务：强制置 <see cref="JobStatus.Paused"/> 并清空 <see cref="SysJob.NextRunTime"/>，
    /// 避免删除前的过去触发时刻在恢复瞬间被当成 misfire 立刻触发（人工在任务页重新启用时再重算下次时刻）。
    /// </summary>
    protected virtual Task RestoreJobAsync(long id, CancellationToken cancellationToken = default) =>
        ExecuteRestoreAsync<SysJob>(
            id,
            validateReferencesAsync: null,
            afterRepoRestoreInTxAsync: async (jobId, ct) =>
            {
                var paused = JobStatus.Paused;
                DateTime? clearNext = null;
                await db.Updateable<SysJob>()
                    .SetColumns(j => j.Status == paused)
                    .SetColumns(j => j.NextRunTime == clearNext)
                    .Where(j => j.Id == jobId)
                    .ExecuteCommandAsync(ct);
            },
            registerAfterCommitAsync: restored => db.RunAfterCommitAsync(
                () => PublishEventAsync(new JobChangedEvent(restored.Id))),
            cancellationToken: cancellationToken);

    // ── Restore 内置引用一致性校验 ───────────────────────────────────────

    protected virtual async Task ValidateOrgReferencesAsync(SysOrg deleted, CancellationToken cancellationToken)
    {
        if (deleted.ParentId == 0) return;
        var parentExists = await db.Queryable<SysOrg>()
            .Where(o => o.Id == deleted.ParentId)
            .AnyAsync(cancellationToken);
        AdminException.ThrowIf(!parentExists, ErrorCode.OrgNotFound);
    }

    protected virtual async Task ValidateUserReferencesAsync(SysUser deleted, CancellationToken cancellationToken)
    {
        if (deleted.OrgId is > 0)
        {
            var orgExists = await db.Queryable<SysOrg>()
                .Where(o => o.Id == deleted.OrgId.Value)
                .AnyAsync(cancellationToken);
            AdminException.ThrowIf(!orgExists, ErrorCode.OrgNotFound);
        }

        if (deleted.PositionId is > 0)
        {
            var posExists = await db.Queryable<SysPosition>()
                .Where(p => p.Id == deleted.PositionId.Value)
                .AnyAsync(cancellationToken);
            AdminException.ThrowIf(!posExists, ErrorCode.PositionNotFound);
        }

        // 兼职机构/岗位在软删期间保留于 sys_user_org；恢复前一并核验其目标仍存在且未软删。
        var secRows = await db.Queryable<SysUserOrg>()
            .Where(uo => uo.UserId == deleted.Id)
            .ToListAsync(cancellationToken);
        if (secRows.Count == 0) return;

        var secOrgIds = secRows.Select(x => x.OrgId).Distinct().ToList();
        var existingOrgCount = await db.Queryable<SysOrg>()
            .Where(o => secOrgIds.Contains(o.Id))
            .CountAsync(cancellationToken);
        AdminException.ThrowIf(existingOrgCount != secOrgIds.Count, ErrorCode.OrgNotFound);

        var secPosIds = secRows
            .Where(x => x.PositionId is > 0)
            .Select(x => x.PositionId!.Value)
            .Distinct()
            .ToList();
        if (secPosIds.Count > 0)
        {
            var existingPosCount = await db.Queryable<SysPosition>()
                .Where(p => secPosIds.Contains(p.Id))
                .CountAsync(cancellationToken);
            AdminException.ThrowIf(existingPosCount != secPosIds.Count, ErrorCode.PositionNotFound);
        }
    }

    protected virtual async Task ValidateMenuReferencesAsync(SysMenu deleted, CancellationToken cancellationToken)
    {
        // ModuleId 仅顶级目录可选设置（子节点恒为 null，未分配顶级目录也可为 null）。
        if (deleted.ModuleId is > 0)
        {
            var moduleExists = await db.Queryable<SysModule>()
                .Where(m => m.Id == deleted.ModuleId.Value)
                .AnyAsync(cancellationToken);
            AdminException.ThrowIf(!moduleExists, ErrorCode.ModuleNotFound);
        }

        if (deleted.ParentId != 0)
        {
            var parentExists = await db.Queryable<SysMenu>()
                .Where(m => m.Id == deleted.ParentId)
                .AnyAsync(cancellationToken);
            AdminException.ThrowIf(!parentExists, ErrorCode.MenuInvalidParent);
        }
    }

    // ── Purge 子步骤 ─────────────────────────────────────────────────────

    protected virtual Task PurgeUserAsync(long id, CancellationToken cancellationToken = default) =>
        ExecutePurgeAsync<SysUser>(
            id,
            ensureNotProtectedAsync: (entity, _) =>
            {
                AdminException.ThrowIf(
                    entity.IsSuperAdmin || entity.Id == SuperAdminSeed.SUPER_ADMIN_ID,
                    ErrorCode.SuperAdminProtected);
                return Task.CompletedTask;
            },
            cleanAssociationsInTxAsync: async (entity, ct) =>
            {
                await db.Deleteable<SysUserRole>().Where(ur => ur.UserId == entity.Id).ExecuteCommandAsync(ct);
                await db.Deleteable<SysUserOrg>().Where(uo => uo.UserId == entity.Id).ExecuteCommandAsync(ct);
                var externalBindings = sp.GetService<ISysUserExternalService>();
                if (externalBindings is not null)
                    await externalBindings.UnbindAllAsync(entity.Id);
            },
            cancellationToken: cancellationToken);

    protected virtual Task PurgeRoleAsync(long id, CancellationToken cancellationToken = default) =>
        ExecutePurgeAsync<SysRole>(
            id,
            ensureNotProtectedAsync: null,
            cleanAssociationsInTxAsync: (entity, _) => rbac.OnRoleDeletedAsync(entity.Id),
            cancellationToken: cancellationToken);

    protected virtual Task PurgeOrgAsync(long id, CancellationToken cancellationToken = default) =>
        ExecutePurgeAsync<SysOrg>(
            id,
            ensureNotProtectedAsync: null,
            cleanAssociationsInTxAsync: null,
            cancellationToken: cancellationToken);

    protected virtual Task PurgePositionAsync(long id, CancellationToken cancellationToken = default) =>
        ExecutePurgeAsync<SysPosition>(
            id,
            ensureNotProtectedAsync: null,
            cleanAssociationsInTxAsync: null,
            cancellationToken: cancellationToken);

    protected virtual Task PurgeModuleAsync(long id, CancellationToken cancellationToken = default) =>
        ExecutePurgeAsync<SysModule>(
            id,
            ensureNotProtectedAsync: (entity, _) =>
            {
                AdminException.ThrowIf(entity.Id == DefaultModuleSeed.BUILTIN_MODULE_ID, ErrorCode.ModuleProtected);
                return Task.CompletedTask;
            },
            cleanAssociationsInTxAsync: null,
            cancellationToken: cancellationToken);

    protected virtual Task PurgeConfigAsync(long id, CancellationToken cancellationToken = default) =>
        ExecutePurgeAsync<SysConfig>(
            id,
            ensureNotProtectedAsync: (entity, _) =>
            {
                AdminException.ThrowIf(entity.Id < 1000, ErrorCode.SeedDataProtected);
                return Task.CompletedTask;
            },
            cleanAssociationsInTxAsync: null,
            cancellationToken: cancellationToken);

    protected virtual Task PurgeDictTypeAsync(long id, CancellationToken cancellationToken = default) =>
        ExecutePurgeAsync<SysDictType>(
            id,
            ensureNotProtectedAsync: async (entity, ct) =>
            {
                AdminException.ThrowIf(entity.Id < 1000, ErrorCode.SeedDataProtected);
                AdminException.ThrowIf(entity.IsSystem, ErrorCode.SystemDictProtected);

                var originalCode = StripDeletedUniqueSuffix(entity.Code, entity.Id, entity.IsDelete);
                var hasActiveSibling = originalCode != entity.Code && await db.Queryable<SysDictType>()
                    .AnyAsync(t => t.Code == originalCode && t.Id != entity.Id, ct);
                var hasSystemItem = hasActiveSibling
                    ? await db.Queryable<SysDictItem>()
                        .ClearFilter<ISoftDelete>()
                        .AnyAsync(
                            i => (i.DictTypeCode == entity.Code || (i.DictTypeCode == originalCode && i.IsDelete == true)) && i.IsSystem == true,
                            ct)
                    : await db.Queryable<SysDictItem>()
                        .ClearFilter<ISoftDelete>()
                        .AnyAsync(
                            i => (i.DictTypeCode == originalCode || i.DictTypeCode == entity.Code) && i.IsSystem == true,
                            ct);
                AdminException.ThrowIf(hasSystemItem, ErrorCode.SystemDictProtected);
            },
            cleanAssociationsInTxAsync: async (entity, ct) =>
            {
                var originalCode = StripDeletedUniqueSuffix(entity.Code, entity.Id, entity.IsDelete);
                var hasActiveSibling = originalCode != entity.Code && await db.Queryable<SysDictType>()
                    .AnyAsync(t => t.Code == originalCode && t.Id != entity.Id, ct);
                if (hasActiveSibling)
                {
                    // 已存在同原编码的新建活跃字典类型时，只物理清理该编码下已软删的旧子项，绝不误删新类型的活跃字典项。
                    await db.Deleteable<SysDictItem>()
                        .Where(i => i.DictTypeCode == entity.Code || (i.DictTypeCode == originalCode && i.IsDelete == true))
                        .ExecuteCommandAsync(ct);
                }
                else
                {
                    await db.Deleteable<SysDictItem>()
                        .Where(i => i.DictTypeCode == originalCode || i.DictTypeCode == entity.Code)
                        .ExecuteCommandAsync(ct);
                }
            },
            cancellationToken: cancellationToken);

    protected virtual Task PurgeMenuAsync(long id, CancellationToken cancellationToken = default) =>
        ExecutePurgeAsync<SysMenu>(
            id,
            ensureNotProtectedAsync: null,
            cleanAssociationsInTxAsync: (entity, ct) =>
                db.Deleteable<SysRoleMenu>().Where(rm => rm.MenuId == entity.Id).ExecuteCommandAsync(ct),
            cancellationToken: cancellationToken);

    protected virtual Task PurgeJobAsync(long id, CancellationToken cancellationToken = default) =>
        ExecutePurgeAsync<SysJob>(
            id,
            ensureNotProtectedAsync: (entity, _) =>
            {
                AdminException.ThrowIf(entity.IsSystem, ErrorCode.JobProtected);
                return Task.CompletedTask;
            },
            cleanAssociationsInTxAsync: null,
            cancellationToken: cancellationToken);

    // ── 通用事务骨架 ─────────────────────────────────────────────────────

    protected virtual async Task ExecuteRestoreAsync<TEntity>(
        long id,
        Func<TEntity, CancellationToken, Task>? validateReferencesAsync,
        Func<long, CancellationToken, Task>? afterRepoRestoreInTxAsync,
        Func<TEntity, Task>? registerAfterCommitAsync,
        CancellationToken cancellationToken = default)
        where TEntity : BaseEntity, new()
    {
        cancellationToken.ThrowIfCancellationRequested();
        db.EnsureAfterCommitSupported();

        await db.ExecuteInTransactionAsync(async () =>
        {
            var deleted = await db.Queryable<TEntity>()
                .ClearFilter<ISoftDelete>()
                .Where(e => e.Id == id)
                .FirstAsync(cancellationToken);
            AdminException.ThrowIf(deleted is null || !deleted.IsDelete, ErrorCode.RecycleNotFound);

            if (validateReferencesAsync is not null)
                await validateReferencesAsync(deleted!, cancellationToken);

            foreach (var policy in sp.GetServices<IRecyclePolicy<TEntity>>())
                await policy.BeforeRestoreAsync(deleted!, cancellationToken);

            var rows = await Repo<TEntity>().RestoreAsync(id);
            AdminException.ThrowIf(rows == 0, ErrorCode.RecycleNotFound);

            if (afterRepoRestoreInTxAsync is not null)
                await afterRepoRestoreInTxAsync(id, cancellationToken);

            var restored = await db.Queryable<TEntity>()
                .Where(e => e.Id == id)
                .FirstAsync(cancellationToken);
            AdminException.ThrowIf(restored is null, ErrorCode.RecycleNotFound);

            foreach (var policy in sp.GetServices<IRecyclePolicy<TEntity>>())
                await policy.AfterRestoreAsync(restored!, cancellationToken);

            if (registerAfterCommitAsync is not null)
                await registerAfterCommitAsync(restored!);
        });
    }

    protected virtual async Task ExecutePurgeAsync<TEntity>(
        long id,
        Func<TEntity, CancellationToken, Task>? ensureNotProtectedAsync,
        Func<TEntity, CancellationToken, Task>? cleanAssociationsInTxAsync,
        CancellationToken cancellationToken = default)
        where TEntity : BaseEntity, new()
    {
        cancellationToken.ThrowIfCancellationRequested();
        db.EnsureAfterCommitSupported();

        await db.ExecuteInTransactionAsync(async () =>
        {
            var entity = await db.Queryable<TEntity>()
                .ClearFilter<ISoftDelete>()
                .Where(e => e.Id == id)
                .FirstAsync(cancellationToken);
            AdminException.ThrowIf(entity is null, ErrorCode.RecycleNotFound);

            if (ensureNotProtectedAsync is not null)
                await ensureNotProtectedAsync(entity!, cancellationToken);

            // 未处于已软删态的在线记录一律拒绝物理删除，且绝不提前触碰任何关联表。
            AdminException.ThrowIf(!entity!.IsDelete, ErrorCode.RecycleNotFound);

            foreach (var policy in sp.GetServices<IRecyclePolicy<TEntity>>())
                await policy.BeforePurgeAsync(entity, cancellationToken);

            if (cleanAssociationsInTxAsync is not null)
                await cleanAssociationsInTxAsync(entity, cancellationToken);

            var rows = await Repo<TEntity>().HardDeleteAsync(id);
            AdminException.ThrowIf(rows == 0, ErrorCode.RecycleNotFound);
        });
    }

    protected virtual async Task<PagedList<RecycleBinItem>> ListAsync<TEntity>(
        RecycleBinPageInput input,
        Func<TEntity, string> nameSelector,
        Func<TEntity, string?>? codeSelector,
        CancellationToken cancellationToken = default)
        where TEntity : BaseEntity, new()
    {
        cancellationToken.ThrowIfCancellationRequested();
        var query = db.Queryable<TEntity>()
            .ClearFilter<ISoftDelete>()
            .Where(e => e.IsDelete == true)
            .OrderByDescending(e => e.UpdateTime);

        var paged = await query.ToPagedListAsync(input.Current, input.Size);

        return new PagedList<RecycleBinItem>
        {
            Current = paged.Current,
            Size = paged.Size,
            Total = paged.Total,
            Items = paged.Items.Select(e => new RecycleBinItem(
                e.Id,
                nameSelector(e),
                codeSelector?.Invoke(e),
                e.UpdateTime,
                e.UpdateUserId
            )).ToList(),
        };
    }

    protected IRepository<TEntity> Repo<TEntity>() where TEntity : BaseEntity, new() =>
        sp.GetRequiredService<IRepository<TEntity>>();

    private Task PublishEventAsync<TEvent>(TEvent @event) where TEvent : notnull =>
        events is null ? Task.CompletedTask : events.PublishAsync(@event).AsTask();

    private static string StripDeletedUniqueSuffix(string value, long id, bool isDeleted)
    {
        var suffix = $"_del_{id}";
        return isDeleted && value.EndsWith(suffix, StringComparison.Ordinal)
            ? value[..^suffix.Length]
            : value;
    }
}
