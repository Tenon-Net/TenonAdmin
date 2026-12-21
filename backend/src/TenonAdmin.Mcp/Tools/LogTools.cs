using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Template;
using TenonAdmin.Core;
using TenonAdmin.Services;

namespace TenonAdmin.Mcp;

internal abstract class LogTool(EndpointDataSource endpoints, TimeProvider time, IDataScopeContext scope) : IMcpTool
{
    private const int MaxHours = 168;
    private const int MaxRows = 50;
    private const int DefaultHours = 1;
    private const int DefaultRows = 20;

    public abstract string Name { get; }
    public abstract string Description { get; }
    public abstract string Permission { get; }
    public bool RequiresSession => true;
    public bool RequiresUnrestrictedScope => true;
    public abstract object InputSchema { get; }
    public abstract Task<object> ExecuteAsync(JsonElement arguments, McpToolContext context, CancellationToken cancellationToken);

    protected static object Schema(string filter, object filterSchema) => ToolArguments.Schema(new()
    {
        ["lookbackHours"] = new { type = "integer", minimum = 1, maximum = MaxHours, @default = DefaultHours },
        ["limit"] = new { type = "integer", minimum = 1, maximum = MaxRows, @default = DefaultRows },
        ["path"] = new
        {
            type = "string", minLength = 1, maxLength = 256,
            description = "匹配已注册的路由模板，如 /api/v1/sys/user/{id}。",
        },
        [filter] = filterSchema,
    });

    protected Query ReadQuery(JsonElement arguments, string filter)
    {
        AdminException.ThrowIf(!scope.Current.IsUnrestricted, ErrorCode.NoPermission);
        ToolArguments.Validate(arguments, "lookbackHours", "limit", "path", filter);
        var hours = ToolArguments.ReadInt(arguments, "lookbackHours", DefaultHours, 1, MaxHours);
        var limit = ToolArguments.ReadInt(arguments, "limit", DefaultRows, 1, MaxRows);
        var path = ToolArguments.ReadText(arguments, "path", 256);

        // 路由元数据来自部署配置。返回路由模板，避免把路径里的账户、令牌等动态值交给客户端。
        var routes = endpoints.Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => !string.IsNullOrEmpty(endpoint.RoutePattern.RawText))
            .OrderBy(endpoint => endpoint.Order)
            .ThenByDescending(endpoint => endpoint.RoutePattern.PathSegments.Sum(segment =>
                segment.Parts.Count(part => part.IsLiteral)))
            .Select(endpoint => new LogRoute(endpoint.RoutePattern.RawText!, endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods))
            .ToArray();
        var route = path is null ? null : routes.FirstOrDefault(route =>
            string.Equals(route.Path, path, StringComparison.OrdinalIgnoreCase));
        AdminException.ThrowIf(path is not null && route is null, McpErrors.InvalidArguments);

        // 审计 AOP 使用服务器本地时间存储。以 UTC 计算时长，再转到存储口径。
        var now = time.GetUtcNow();
        return new(
            route,
            routes,
            limit,
            TimeZoneInfo.ConvertTime(now.AddHours(-hours), time.LocalTimeZone).DateTime,
            TimeZoneInfo.ConvertTime(now, time.LocalTimeZone).DateTime);
    }

    protected static string? SafeExceptionType(string? value) =>
        value is { Length: > 0 and <= 256 }
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '+' or '`')
        ? value : null;

    protected static string? SafeTraceId(string? value) =>
        value is { Length: > 0 and <= 128 }
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or ':' or '.')
        ? value : null;

    protected static string? SafeMethod(string method) => method switch
    {
        "GET" or "HEAD" or "POST" or "PUT" or "PATCH" or "DELETE" or "OPTIONS" => method,
        _ => null,
    };

    protected sealed record Query(LogRoute? RequestedRoute, LogRoute[] Routes, int Limit, DateTime Start, DateTime End)
    {
        // 用静态前缀缩小候选范围。最终按匹配的路由模板筛选，调用者不能按路径中的参数值筛选。
        public string? PathPrefix => RequestedRoute?.SearchPrefix;

        public async Task<List<TOutput>> ReadAsync<TRecord, TOutput>(
            Func<int, int, Task<PagedList<TRecord>>> readPage,
            Func<TRecord, string> path, Func<TRecord, string> method,
            Func<TRecord, string?, TOutput> project, CancellationToken cancellationToken)
        {
            // 同一前缀可对应多个路由。按固定时间窗分批读取，只有精确匹配的记录才计入返回上限。
            var size = RequestedRoute is null ? Limit : MaxRows;
            var items = new List<TOutput>(Limit);
            for (var current = 1; ; current++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = await readPage(current, size);
                foreach (var record in page.Items)
                {
                    var recordPath = path(record);
                    var template = recordPath.StartsWith('/')
                        ? Routes.FirstOrDefault(route => route.Matches(recordPath, method(record)))?.Path : null;
                    if (RequestedRoute is not null && template != RequestedRoute.Path) continue;
                    items.Add(project(record, template));
                    if (items.Count == Limit) return items;
                }
                if (page.Items.Count == 0 || current >= page.Pages) return items;
            }
        }
    }

    protected sealed class LogRoute(string path, IReadOnlyList<string>? methods)
    {
        private readonly TemplateMatcher _matcher = new(TemplateParser.Parse(path.TrimStart('/')), new());

        public string Path { get; } = "/" + path.TrimStart('/');

        public string? SearchPrefix
        {
            get
            {
                var index = Path.IndexOf('{');
                var prefix = index < 0 ? Path : Path[..index];
                return prefix.Length > 1 ? prefix : null;
            }
        }

        public bool Matches(string path, string method) =>
            (methods is null || methods.Count == 0 || methods.Contains(method, StringComparer.OrdinalIgnoreCase))
            && _matcher.TryMatch(new PathString(path), new());
    }
}

internal sealed class QueryExceptionLogsTool(ILogService logs, EndpointDataSource endpoints, TimeProvider time,
    IDataScopeContext scope) : LogTool(endpoints, time, scope)
{
    public override string Name => "query_exception_logs";
    public override string Description => "按最近时段、路由模板和异常类型查找异常摘要。返回时间、路由模板、异常类型与追踪号。";
    public override string Permission => "GET:/api/v1/sys/log/exception/page";
    public override object InputSchema { get; } = Schema("exceptionType", new { type = "string", minLength = 1, maxLength = 256 });

    public override async Task<object> ExecuteAsync(JsonElement arguments, McpToolContext context, CancellationToken cancellationToken)
    {
        var query = ReadQuery(arguments, "exceptionType");
        var exceptionType = ToolArguments.ReadText(arguments, "exceptionType", 256);
        AdminException.ThrowIf(exceptionType is not null && SafeExceptionType(exceptionType) is null, McpErrors.InvalidArguments);
        var items = await query.ReadAsync((current, size) => logs.PageExceptionAsync(new ExceptionLogPageInput
        {
            StartTime = query.Start,
            EndTime = query.End,
            Path = query.PathPrefix,
            ExceptionType = exceptionType,
            Current = current,
            Size = size,
        }), row => row.Path, row => row.HttpMethod, (row, template) => new
        {
            row.CreateTime,
            path = template,
            exceptionType = SafeExceptionType(row.ExceptionType),
            traceId = SafeTraceId(row.TraceId),
        }, cancellationToken);
        return new { items };
    }
}

internal sealed class QueryOperationLogsTool(ILogService logs, EndpointDataSource endpoints, TimeProvider time,
    IDataScopeContext scope) : LogTool(endpoints, time, scope)
{
    public override string Name => "query_operation_logs";
    public override string Description => "按最近时段、路由模板和成败查看操作摘要。返回发生时间、操作路由、结果码和耗时。";
    public override string Permission => "GET:/api/v1/sys/log/op/page";
    public override object InputSchema { get; } = Schema("success", new { type = "boolean" });

    public override async Task<object> ExecuteAsync(JsonElement arguments, McpToolContext context, CancellationToken cancellationToken)
    {
        var query = ReadQuery(arguments, "success");
        var success = ToolArguments.ReadBool(arguments, "success");
        var items = await query.ReadAsync((current, size) => logs.PageOperationAsync(new OpLogPageInput
        {
            StartTime = query.Start,
            EndTime = query.End,
            Path = query.PathPrefix,
            Success = success,
            Current = current,
            Size = size,
        }), row => row.Path, row => row.HttpMethod, (row, template) => new
        {
            row.CreateTime,
            method = SafeMethod(row.HttpMethod),
            path = template,
            row.ResultCode,
            row.ElapsedMs,
        }, cancellationToken);
        return new { items };
    }
}
