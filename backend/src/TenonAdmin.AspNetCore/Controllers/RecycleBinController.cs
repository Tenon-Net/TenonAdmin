using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.Services;

namespace TenonAdmin.AspNetCore;

/// <summary>
/// 全局回收站——按实体类型查看软删除数据、恢复或彻底删除。
/// 路由 <c>/api/v1/sys/recycle/{type}/...</c>,type 值:user/role/org/position/module/config/dict/menu/job。
/// </summary>
[ApiController]
[Route("api/v1/sys/recycle")]
public class RecycleBinController : ControllerBase
{
    private readonly IRecycleBinService _recycleBin;

    [ActivatorUtilitiesConstructor]
    public RecycleBinController(IRecycleBinService recycleBin) =>
        _recycleBin = recycleBin;

    /// <summary>向后兼容旧构造签名;DI 默认走 <see cref="RecycleBinController(IRecycleBinService)"/>。</summary>
    public RecycleBinController(
        ISqlSugarClient db,
        IServiceProvider sp,
        IRbacService rbac,
        ICacheProvider cache) =>
        _recycleBin = sp.GetService<IRecycleBinService>()
            ?? new RecycleBinService(db, sp, rbac, cache, sp.GetService<IEventBus>());

    /// <summary>分页列出指定类型的已删记录</summary>
    [HttpGet("{type}/page")]
    [RolePermission]
    public async Task<Result<PagedList<RecycleBinItem>>> Page(string type, [FromQuery] RecycleBinPageInput input)
    {
        var data = await _recycleBin.PageAsync(type, input, HttpContext?.RequestAborted ?? CancellationToken.None);
        return Result<PagedList<RecycleBinItem>>.Ok(data);
    }

    /// <summary>恢复已删记录</summary>
    [HttpPost("{type}/{id}/restore")]
    [RolePermission]
    [OperationLog("回收站-恢复")]
    public async Task<Result<bool>> Restore(string type, long id)
    {
        await _recycleBin.RestoreAsync(type, id, HttpContext?.RequestAborted ?? CancellationToken.None);
        return Result<bool>.Ok(true);
    }

    /// <summary>彻底删除(物理删除,不可恢复)</summary>
    [HttpDelete("{type}/{id}")]
    [RolePermission]
    [OperationLog("回收站-彻底删除")]   // 不可逆硬删,必须留审计
    public async Task<Result<bool>> Purge(string type, long id)
    {
        await _recycleBin.PurgeAsync(type, id, HttpContext?.RequestAborted ?? CancellationToken.None);
        return Result<bool>.Ok(true);
    }
}
