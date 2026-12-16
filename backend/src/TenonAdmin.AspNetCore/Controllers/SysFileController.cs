using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.AspNetCore;

/// <summary>
/// 文件管理端点(设计 §4/§14)——上传 / 下载 / 直链 / 分页 / 删除。
/// 下载使用活动会话和文件访问守卫，守卫均弃权时回退角色权限。签名直链允许匿名访问。
/// 安全(后缀白名单、大小上限、文件名重写、路径穿越防护)由 <see cref="IFileService"/> / <c>LocalFileStorage</c> 保证。
/// </summary>
[ApiController]
[Route("api/v1/sys/file")]
[Module("Upload")]   // 可经 Api:DisabledModules=["Upload"] 关闭
public class SysFileController(IFileService files, IFileUrlSigner signer) : ControllerBase
{
    /// <summary>上传单个文件,返回文件 Id 与展示信息</summary>
    [HttpPost("upload")]
    [RolePermission]
    [OperationLog("上传文件")]   // 入参是 IFormFile,脱敏器序列化不了会记占位串,不影响记录本次操作
    public async Task<Result<FileUploadOutput>> Upload(IFormFile file, [FromForm] string? correlationId = null)
    {
        // 控制器只负责把 IFormFile 拆成"流 + 元数据"喂给服务;IFormFile 不入 Services 层
        await using var stream = file.OpenReadStream();
        var output = await files.UploadAsync(new FileUploadInput
        {
            Content = stream,
            FileName = file.FileName,
            Size = file.Length,
            ContentType = file.ContentType,
            CorrelationId = correlationId,
        });
        return Result<FileUploadOutput>.Ok(WithViewUrl(output));
    }

    /// <summary>下载文件(按 Id;以原始文件名回传,浏览器另存)</summary>
    [HttpGet("{id}/download")]
    [ActiveSession]
    [RolePermissionFallback]
    public async Task<IActionResult> Download(long id)
    {
        var userId = long.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out var uid) ? uid : (long?)null;
        var decision = await EvaluateReadAsync(id, userId);
        if (decision == FileAccessDecision.Deny ||
            (decision == FileAccessDecision.Abstain && !await RolePermissionAttribute.HasPermissionAsync(
                HttpContext, ControllerContext.ActionDescriptor.AttributeRouteInfo?.Template)))
            return StatusCode(StatusCodes.Status403Forbidden, Result<object>.Fail(ErrorCode.NoPermission));

        var download = decision == FileAccessDecision.Allow
            ? await files.DownloadAuthorizedAsync(id)
            : await files.DownloadAsync(id);
        Response.Headers.XContentTypeOptions = "nosniff";   // attachment 已强制另存,再禁嗅探兜底
        // File(...) 会在写完响应后释放流;文件名做 Content-Disposition 编码由框架处理
        return File(download.Content, download.ContentType, download.OriginalName);
    }

    /// <summary>
    /// 签名直链(匿名,inline 展示)——给 <c>&lt;img src&gt;</c> 这类带不了 Authorization 头的场景用。
    /// <para>匿名是<b>刻意的</b>,但不可伪造:签名是文件 Id 的 HMAC(见 <see cref="IFileUrlSigner"/>)。
    /// 拿得到链接才拿得到文件,签名错一个字符就是 403。它的存在正是为了让人<b>不必</b>去
    /// <c>UseStaticFiles()</c> 敞开整个上传目录——那才是真正的鉴权绕过。</para>
    /// <para><b>不信客户端自报的 Content-Type</b>:上传时那个值是攻击者可控的。匿名 + inline 若原样回吐
    /// <c>text/html</c> / <c>image/svg+xml</c>,浏览器就按脚本渲染(后缀白名单拦不住——浏览器认 Content-Type 不认后缀),
    /// 与前端同源 → 存储型 XSS 偷令牌。这里改为<b>按后缀</b>解析安全媒体类型:是"可安全内联"的图片/PDF 才 inline,
    /// 其余一律 <c>application/octet-stream</c> + 强制另存(渲染不了就执行不了),再叠一层 <c>nosniff</c> 禁嗅探。</para>
    /// </summary>
    [HttpGet("{id}/view")]
    [AllowAnonymous]
    public async Task<IActionResult> View(long id, [FromQuery] string? sig)
    {
        // 校验先于查库:签名不对就不该让人拿它探测"这个 Id 存不存在"
        if (!signer.Verify(id, sig)) return StatusCode(StatusCodes.Status403Forbidden);
        // 签名直链是可转发的匿名链接，按匿名上下文询问守卫。
        if (await EvaluateReadAsync(id, null) == FileAccessDecision.Deny)
            return StatusCode(StatusCodes.Status403Forbidden, Result<object>.Fail(ErrorCode.NoPermission));

        var download = await files.DownloadAsync(id);   // 文件已删/物理丢失 → FileNotFound(44004)
        Response.Headers.XContentTypeOptions = "nosniff";   // 禁 MIME 嗅探(纵深防御)

        var ext = Path.GetExtension(download.OriginalName).ToLowerInvariant();
        if (InlineSafeTypes.TryGetValue(ext, out var safeType))
            return File(download.Content, safeType);        // 已知安全的图片/PDF:inline 渲染
        // 其余(含 svg/html/office/zip 及一切未知后缀):强制另存,浏览器不会把它当页面执行
        return File(download.Content, "application/octet-stream", download.OriginalName);
    }

    private async Task<FileAccessDecision> EvaluateReadAsync(long id, long? userId)
    {
        var services = HttpContext.RequestServices;
        var guards = services.GetServices<IFileAccessGuard>().ToArray();
        if (guards.Length == 0) return FileAccessDecision.Abstain;

        var file = await services.GetRequiredService<IRepository<SysFile>>().GetByIdAsync(id);
        if (file is null) return FileAccessDecision.Abstain;

        var decision = FileAccessDecision.Abstain;
        foreach (var guard in guards)
        {
            var result = await guard.EvaluateReadAsync(file, userId, HttpContext.RequestAborted);
            if (result == FileAccessDecision.Deny) return result;
            if (result == FileAccessDecision.Allow) decision = result;
        }

        return decision;
    }

    // 可安全 inline 渲染的后缀 → 服务端权威媒体类型(绝不取客户端自报值)。
    // 刻意排除 svg(可内嵌脚本)与 html/xml。不在表内的一律走 octet-stream + 另存。
    private static readonly Dictionary<string, string> InlineSafeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".bmp"] = "image/bmp",
        [".ico"] = "image/x-icon",
        [".pdf"] = "application/pdf",
    };

    /// <summary>给上传出参补上签名直链(URL 是 HTTP 层的事,Services 层不掺和路由)。</summary>
    private FileUploadOutput WithViewUrl(FileUploadOutput output) =>
        output with { ViewUrl = signer.BuildUrl(output.Id) };

    /// <summary>分页查询文件记录(按上传时间倒序)</summary>
    [HttpGet("page")]
    [RolePermission]
    public async Task<Result<PagedList<SysFile>>> Page([FromQuery] FilePageInput input) =>
        Result<PagedList<SysFile>>.Ok(await files.PageAsync(input));

    /// <summary>软删除文件记录</summary>
    [HttpDelete("{id}")]
    [RolePermission]
    [OperationLog("删除文件")]
    public async Task<Result<bool>> Delete(long id)
    {
        await files.DeleteAsync(id);
        return Result<bool>.Ok(true);
    }

    /// <summary>批量软删除文件记录</summary>
    [HttpPost("batch-delete")]
    [RolePermission]
    [OperationLog("批量删除文件")]
    public async Task<Result<bool>> BatchDelete(BatchDeleteInput input)
    {
        await files.DeleteBatchAsync(input.Ids);
        return Result<bool>.Ok(true);
    }

    // ── 分片 / 断点续传上传(设计 §4 分片上传) ──────────────────────────

    /// <summary>分片上传-初始化:秒传探测(同哈希已存在直接复用)+ 返回已收分片(断点续传)</summary>
    [HttpPost("chunk/init")]
    [RolePermission]
    public async Task<Result<ChunkInitOutput>> ChunkInit(ChunkInitInput input)
    {
        var output = await files.ChunkInitAsync(input);
        // 秒传命中时也要带上直链——调用方拿到的是"一个能用的文件",不该因为走了哪条路径而少个字段
        return Result<ChunkInitOutput>.Ok(
            output.File is null ? output : output with { File = WithViewUrl(output.File) });
    }

    /// <summary>分片上传-上传一个分片(multipart:uploadId + index + chunk 文件部件)</summary>
    [HttpPost("chunk")]
    [RolePermission]
    public async Task<Result<bool>> Chunk([FromForm] string uploadId, [FromForm] int index, IFormFile chunk)
    {
        // 同 Upload:控制器把 IFormFile 拆成流喂服务,IFormFile 不入 Services 层。
        await using var stream = chunk.OpenReadStream();
        await files.SaveChunkAsync(new ChunkSaveInput { UploadId = uploadId, Index = index, Content = stream });
        return Result<bool>.Ok(true);
    }

    /// <summary>分片上传-完成:合并 + 哈希校验 + 三道关 + 落库,返回文件记录</summary>
    [HttpPost("chunk/complete")]
    [RolePermission]
    [OperationLog("分片上传")]
    public async Task<Result<FileUploadOutput>> ChunkComplete(ChunkCompleteInput input) =>
        Result<FileUploadOutput>.Ok(WithViewUrl(await files.ChunkCompleteAsync(input)));
}
