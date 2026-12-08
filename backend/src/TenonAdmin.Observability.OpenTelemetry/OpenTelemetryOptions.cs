namespace TenonAdmin.Observability.OpenTelemetry;

/// <summary>
/// OpenTelemetry 可观测性卫星包配置（对应 <c>TenonAdmin:Observability</c> 节）。
/// 默认 <see cref="Enabled"/> 为 <c>false</c>，未开启时装配入口为空操作，不改变零配置启动行为。
/// </summary>
public class OpenTelemetryOptions
{
    /// <summary>配置节键名。</summary>
    public const string SectionName = "TenonAdmin:Observability";

    /// <summary>是否启用 OpenTelemetry 采集与导出（按配置挂载时默认 false；代码委托重载默认 true）。</summary>
    public bool Enabled { get; set; }

    /// <summary>上报的服务名称（resource attribute <c>service.name</c>）。</summary>
    public string ServiceName { get; set; } = "TenonAdmin";

    /// <summary>可选服务版本号（resource attribute <c>service.version</c>）。</summary>
    public string? ServiceVersion { get; set; }

    /// <summary>可选服务命名空间（resource attribute <c>service.namespace</c>）。</summary>
    public string? ServiceNamespace { get; set; }

    /// <summary>可选部署环境标识（resource attribute <c>deployment.environment</c>，如 production / staging）。</summary>
    public string? DeploymentEnvironment { get; set; }

    /// <summary>OTLP 采集器接收地址（如 <c>http://127.0.0.1:4317</c> 或 <c>http://127.0.0.1:4318</c>）。留空时不注册 OTLP 导出器。</summary>
    public string? OtlpEndpoint { get; set; }

    /// <summary>OTLP 传输协议：<c>Grpc</c>（默认）或 <c>HttpProtobuf</c>。</summary>
    public string OtlpProtocol { get; set; } = "Grpc";

    /// <summary>可选 OTLP 请求头（标准逗号分隔键值对格式：<c>Authorization=Bearer xxx,x-tenant=prod</c>）。</summary>
    public string? OtlpHeaders { get; set; }

    /// <summary>是否启用分布式链路追踪（Tracing）。</summary>
    public bool EnableTracing { get; set; } = true;

    /// <summary>是否启用运行指标导出（Metrics）。</summary>
    public bool EnableMetrics { get; set; } = true;

    /// <summary>是否订阅 ASP.NET Core 请求 Span 与指标。</summary>
    public bool EnableAspNetCoreInstrumentation { get; set; } = true;

    /// <summary>是否订阅 HttpClient 出站请求 Span 与指标。</summary>
    public bool EnableHttpClientInstrumentation { get; set; } = true;

    /// <summary>是否订阅 .NET Runtime（GC / 线程池 / 内存）指标。</summary>
    public bool EnableRuntimeInstrumentation { get; set; } = true;

    /// <summary>链路采样率（0.0 ~ 1.0，默认 1.0 全采；使用 ParentBasedSampler 尊重上游采样决策）。</summary>
    public double TraceSamplingRatio { get; set; } = 1.0;

    /// <summary>是否在标准输出启用 OpenTelemetry ConsoleExporter（本地排查用）。</summary>
    public bool ConsoleExporter { get; set; }

    /// <summary>不进入 ASP.NET Core 链路追踪的请求路径前缀列表。</summary>
    public List<string> ExcludePaths { get; set; } = ["/health", "/health/ready"];

    /// <summary>额外订阅的自定义 <see cref="System.Diagnostics.ActivitySource"/> 名称。</summary>
    public List<string> AdditionalSources { get; set; } = [];

    /// <summary>额外订阅的自定义 <see cref="System.Diagnostics.Metrics.Meter"/> 名称。</summary>
    public List<string> AdditionalMeters { get; set; } = [];

    /// <summary>校验配置有效性；非法时 fail-fast 抛出 <see cref="InvalidOperationException"/>。</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ServiceName))
            throw new InvalidOperationException("启用 TenonAdmin OpenTelemetry 时 ServiceName 不能为空。");

        if (!IsValidProtocol(OtlpProtocol))
            throw new InvalidOperationException(
                $"不支持的 OtlpProtocol \"{OtlpProtocol}\"，仅支持 Grpc 或 HttpProtobuf。");

        if (double.IsNaN(TraceSamplingRatio) || double.IsInfinity(TraceSamplingRatio) ||
            TraceSamplingRatio < 0.0 || TraceSamplingRatio > 1.0)
        {
            throw new InvalidOperationException("TraceSamplingRatio 必须是 [0.0, 1.0] 范围内的有限数值。");
        }

        if (!string.IsNullOrWhiteSpace(OtlpEndpoint))
        {
            if (!Uri.TryCreate(OtlpEndpoint.Trim(), UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new InvalidOperationException(
                    $"非法的 OtlpEndpoint \"{OtlpEndpoint}\"，必须为 http:// 或 https:// 绝对地址。");
            }
        }
    }

    /// <summary>是否为 HttpProtobuf 协议。</summary>
    public bool IsHttpProtobuf() =>
        string.Equals(OtlpProtocol?.Trim(), "HttpProtobuf", StringComparison.OrdinalIgnoreCase);

    private static readonly string[] KnownOtlpSignalPaths = ["v1/traces", "v1/metrics", "v1/logs"];

    /// <summary>
    /// 解析具体信号端点：<c>Grpc</c> 直接返回根 URI；<c>HttpProtobuf</c> 会先剥离已有的
    /// <c>/v1/traces</c> / <c>/v1/metrics</c> / <c>/v1/logs</c> 后缀，再按需拼接目标信号路径。
    /// </summary>
    public Uri? ResolveOtlpEndpoint(string signalPath)
    {
        if (string.IsNullOrWhiteSpace(OtlpEndpoint))
            return null;

        var raw = OtlpEndpoint.Trim();
        var baseUri = new Uri(raw, UriKind.Absolute);
        if (!IsHttpProtobuf())
            return baseUri;

        var normalizedSignal = signalPath.TrimStart('/');
        var currentPath = baseUri.AbsolutePath.TrimEnd('/');
        foreach (var known in KnownOtlpSignalPaths)
        {
            var suffix = "/" + known;
            if (currentPath.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                currentPath = currentPath[..^suffix.Length];
                break;
            }
            if (string.Equals(currentPath, known, StringComparison.OrdinalIgnoreCase))
            {
                currentPath = string.Empty;
                break;
            }
        }

        var builder = new UriBuilder(baseUri)
        {
            Path = currentPath.Length == 0 ? "/" + normalizedSignal : currentPath + "/" + normalizedSignal,
        };
        return builder.Uri;
    }

    internal bool ShouldTracePath(string? path)
    {
        if (string.IsNullOrEmpty(path) || ExcludePaths.Count == 0)
            return true;

        foreach (var prefix in ExcludePaths)
        {
            if (string.IsNullOrWhiteSpace(prefix))
                continue;
            var normalized = prefix.Trim();
            if (path.Equals(normalized, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(normalized.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsValidProtocol(string? protocol) =>
        string.Equals(protocol?.Trim(), "Grpc", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(protocol?.Trim(), "HttpProtobuf", StringComparison.OrdinalIgnoreCase);
}
