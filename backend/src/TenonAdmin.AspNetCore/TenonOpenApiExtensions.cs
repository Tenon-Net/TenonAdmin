using System.Text.Json;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace TenonAdmin.AspNetCore;

/// <summary>
/// TenonAdmin 公共 OpenAPI Schema 变换器，供内核与卫星包（如开放接口文档）复用同一套类型映射，
/// 避免雪花 <c>long</c> 与动态 JSON 契约在多份文档之间漂移。
/// </summary>
public static class TenonOpenApiExtensions
{
    /// <summary>
    /// 注册 TenonAdmin 标准 Schema 变换器：
    /// <list type="bullet">
    /// <item><description><c>long</c> / <c>long?</c>：映射为 <c>integer | string</c>（对齐 <c>JavaScriptSafeInt64Converter</c>）。</description></item>
    /// <item><description><c>JsonElement</c> 及字符串字典：放开任意值/附加属性。</description></item>
    /// </list>
    /// </summary>
    public static OpenApiOptions AddTenonSchemaTransformer(this OpenApiOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.AddSchemaTransformer((schema, context, _) =>
        {
            var type = context.JsonTypeInfo.Type;
            if ((Nullable.GetUnderlyingType(type) ?? type) == typeof(long))
            {
                // 自定义 converter 的输出有两种形态，契约须与 MVC/SignalR 的实际编码一致。
                schema.Type = JsonSchemaType.Integer | JsonSchemaType.String;
                if (Nullable.GetUnderlyingType(type) != null)
                    schema.Type |= JsonSchemaType.Null;
                schema.Format = "int64";
            }
            else if (type == typeof(JsonElement))
            {
                schema.Type = null;
                schema.AdditionalPropertiesAllowed = true;
                schema.AdditionalProperties = null;
            }
            else if (type == typeof(Dictionary<string, JsonElement>)
                     || type == typeof(IReadOnlyDictionary<string, JsonElement>))
            {
                schema.Type = JsonSchemaType.Object;
                schema.AdditionalPropertiesAllowed = true;
                schema.AdditionalProperties = new OpenApiSchema();
            }
            return Task.CompletedTask;
        });
        return options;
    }
}
