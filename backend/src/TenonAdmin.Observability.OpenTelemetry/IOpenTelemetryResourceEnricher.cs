namespace TenonAdmin.Observability.OpenTelemetry;

/// <summary>
/// OpenTelemetry 资源属性扩展点（可选多实现，使用 <c>TryAddEnumerable</c> 注册）。
/// 消费方可通过实现本接口统一注入集群、机房、租户或发布批次等自定义 Resource Attributes。
/// </summary>
public interface IOpenTelemetryResourceEnricher
{
    /// <summary>向 OpenTelemetry 资源属性字典追加或覆写自定义标签。</summary>
    void Enrich(IDictionary<string, object> attributes);
}
