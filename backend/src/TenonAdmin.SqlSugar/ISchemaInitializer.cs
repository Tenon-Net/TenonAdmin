using SqlSugar;

namespace TenonAdmin.SqlSugar;

/// <summary>
/// CodeFirst 建表后的方言补充 DDL 钩子(如过滤唯一索引等 <see cref="SugarIndexAttribute"/> 无法表达的约束)。
/// 仅在允许执行 CodeFirst 时由 <c>DatabaseInitializer</c> 依次调用,实现须保证幂等。
/// </summary>
public interface ISchemaInitializer
{
    /// <summary>在 CodeFirst 建表完成后执行幂等结构补充。</summary>
    Task InitializeAsync(ISqlSugarClient db, CancellationToken cancellationToken = default);

    /// <summary>CodeFirst 被跳过(如生产闸门关闭)时的只读结构校验;发现缺失必要索引/约束时抛出可行动异常。</summary>
    Task ValidateAsync(ISqlSugarClient db, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
