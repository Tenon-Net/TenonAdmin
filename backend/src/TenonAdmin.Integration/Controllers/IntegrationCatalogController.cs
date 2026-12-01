using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using TenonAdmin.AspNetCore;
using TenonAdmin.Core;

namespace TenonAdmin.Integration;

/// <summary>范围策略摘要(管理界面选择范围维度)。</summary>
/// <param name="Key">策略键</param>
/// <param name="Name">显示名</param>
public sealed record OpenApiScopePolicyInfo(string Key, string Name);

/// <summary>第三方接入模块只读配置元数据(供管理端展示版本清单、默认限流与凭据默认窗口,无需硬编码)。</summary>
public sealed record IntegrationCatalogMeta
{
    /// <summary>已启用的开放接口版本清单(如 <c>["v1"]</c>)。</summary>
    public IReadOnlyList<string> OpenApiVersions { get; init; } = [];

    /// <summary>凭据默认有效期(天;0 表示默认不过期)。</summary>
    public int DefaultCredentialLifetimeDays { get; init; }

    /// <summary>凭据最长有效期(天)。</summary>
    public int MaxCredentialLifetimeDays { get; init; }

    /// <summary>凭据轮换默认并存窗口(小时)。</summary>
    public int DefaultRotationOverlapHours { get; init; }

    /// <summary>凭据轮换并存窗口上限(小时)。</summary>
    public int MaxRotationOverlapHours { get; init; }

    /// <summary>应用未单独设置时的默认每分钟调用上限(0 表示不限)。</summary>
    public int DefaultRateLimitPerMinute { get; init; }
}

/// <summary>
/// 开放接口目录(后台用户接口):开放端点清单(授权勾选的来源)、范围策略与候选值、开放文档下载(<c>[RolePermission]</c>)
/// 与只读模块元数据(<c>[ActiveSession]</c>)。
/// </summary>
[NonController]   // 默认发现跳过;由 AddTenonAdminIntegration 注册的特性提供者挂回(只引用本包不暴露端点)
[ApiController]
[Route("api/v1/integration/catalog")]
[Module("Integration")]
public class IntegrationCatalogController(
    IOpenApiCatalog catalog,
    OpenApiDataScopePolicyRegistry policies,
    IntegrationOptions options) : ControllerBase
{
    /// <summary>只读模块元数据(开放接口版本、默认限流与凭据生命周期配置)</summary>
    [HttpGet("meta")]
    [ActiveSession]
    public Result<IntegrationCatalogMeta> Meta() =>
        Result<IntegrationCatalogMeta>.Ok(new IntegrationCatalogMeta
        {
            OpenApiVersions = options.OpenApi.Versions,
            DefaultCredentialLifetimeDays = options.Credentials.DefaultLifetimeDays,
            MaxCredentialLifetimeDays = options.Credentials.MaxLifetimeDays,
            DefaultRotationOverlapHours = options.Credentials.DefaultRotationOverlapHours,
            MaxRotationOverlapHours = options.Credentials.MaxRotationOverlapHours,
            DefaultRateLimitPerMinute = options.OpenApi.DefaultRateLimitPerMinute,
        });
    /// <summary>开放端点清单(权限码、方法、路由、版本、范围声明)</summary>
    [HttpGet("endpoints")]
    [RolePermission]
    public Result<IReadOnlyList<OpenApiEndpointInfo>> Endpoints() =>
        Result<IReadOnlyList<OpenApiEndpointInfo>>.Ok(catalog.Endpoints);

    /// <summary>已注册的范围策略</summary>
    [HttpGet("scopes")]
    [RolePermission]
    public Result<IReadOnlyList<OpenApiScopePolicyInfo>> Scopes() =>
        Result<IReadOnlyList<OpenApiScopePolicyInfo>>.Ok(policies.Policies
            .Select(p => new OpenApiScopePolicyInfo(p.Key, p.Name))
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .ToList());

    /// <summary>
    /// 下载开放接口 OpenAPI 文档(生产环境的受控获取方式:内核只在开发环境匿名映射 <c>/openapi/*.json</c>)。
    /// 返回 JSON 文件,交给对接方生成客户端或导入调试工具。
    /// </summary>
    [HttpGet("open-api/{version}")]
    [RolePermission]
    [Produces("application/json")]
    [ProducesResponseType(typeof(byte[]), StatusCodes.Status200OK, "application/json")]
    public async Task<IActionResult> OpenApiDocument(string version, CancellationToken cancellationToken)
    {
        var normalized = (version ?? "").Trim().ToLowerInvariant();
        IntegrationErrorCode.ThrowIf(!options.OpenApi.Versions.Any(v => string.Equals(v, normalized, StringComparison.OrdinalIgnoreCase)),
            IntegrationErrorCode.OpenApiVersionNotFound, new Dictionary<string, object?> { ["version"] = version });

        var name = OpenApiDocumentSetup.DocumentName(normalized);
        var provider = HttpContext.RequestServices.GetRequiredKeyedService<IOpenApiDocumentProvider>(name);
        var document = await provider.GetOpenApiDocumentAsync(cancellationToken);
        using var buffer = new MemoryStream();
        await document.SerializeAsJsonAsync(buffer, OpenApiSpecVersion.OpenApi3_1, cancellationToken);
        return File(buffer.ToArray(), "application/json", name + ".json");
    }

    /// <summary>范围候选值(树形数据带父值)</summary>
    [HttpGet("scopes/{key}/options")]
    [RolePermission]
    public async Task<Result<IReadOnlyList<OpenApiScopeOption>>> ScopeOptions(string key, [FromQuery] string? keyword, CancellationToken cancellationToken)
    {
        var policy = policies.Find(key);
        IntegrationErrorCode.ThrowIf(policy is null, IntegrationErrorCode.ScopePolicyUnknown,
            new Dictionary<string, object?> { ["scope"] = key });
        return Result<IReadOnlyList<OpenApiScopeOption>>.Ok(await policy!.ListOptionsAsync(keyword, cancellationToken));
    }
}
