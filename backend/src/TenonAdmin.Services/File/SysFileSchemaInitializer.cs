using SqlSugar;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Services;

/// <summary>
/// <see cref="SysFile"/> 的方言补充结构初始化器：为 <see cref="SysFile.CorrelationId"/> 创建过滤唯一索引
/// <c>WHERE CorrelationId IS NOT NULL AND IsDelete = 0</c>（MySQL 8.0.13+ 采用等价函数唯一索引）。
/// <para><see cref="SugarIndexAttribute"/> 无法表达带过滤条件的部分唯一索引，故通过
/// <see cref="ISchemaInitializer"/> 在 CodeFirst 建表后幂等补充。</para>
/// </summary>
public sealed class SysFileSchemaInitializer : ISchemaInitializer
{
    /// <summary>过滤唯一索引名。</summary>
    public const string CorrelationIdIndexName = "uk_sys_file_correlation_id";

    /// <inheritdoc />
    public async Task InitializeAsync(ISqlSugarClient db, CancellationToken cancellationToken = default)
    {
        var (tableName, corrCol, isDeleteCol) = ResolveIdentifiers(db);
        if (!db.DbMaintenance.IsAnyTable(tableName, false))
            return;

        switch (db.CurrentConnectionConfig.DbType)
        {
            case DbType.Sqlite:
                await db.Ado.ExecuteCommandAsync(
                    $"""
                    CREATE UNIQUE INDEX IF NOT EXISTS "{EscapeDoubleQuote(CorrelationIdIndexName)}"
                    ON "{EscapeDoubleQuote(tableName)}" ("{EscapeDoubleQuote(corrCol)}")
                    WHERE "{EscapeDoubleQuote(corrCol)}" IS NOT NULL AND "{EscapeDoubleQuote(isDeleteCol)}" = 0;
                    """);
                break;

            case DbType.SqlServer:
                await db.Ado.ExecuteCommandAsync(
                    $"""
                    IF NOT EXISTS (
                        SELECT 1 FROM sys.indexes
                        WHERE name = N'{EscapeSingleQuote(CorrelationIdIndexName)}'
                          AND object_id = OBJECT_ID(N'[{EscapeBracket(tableName)}]')
                    )
                    CREATE UNIQUE INDEX [{EscapeBracket(CorrelationIdIndexName)}]
                    ON [{EscapeBracket(tableName)}] ([{EscapeBracket(corrCol)}])
                    WHERE [{EscapeBracket(corrCol)}] IS NOT NULL AND [{EscapeBracket(isDeleteCol)}] = 0;
                    """);
                break;

            case DbType.PostgreSQL:
                await db.Ado.ExecuteCommandAsync(
                    $"""
                    CREATE UNIQUE INDEX IF NOT EXISTS "{EscapeDoubleQuote(CorrelationIdIndexName)}"
                    ON "{EscapeDoubleQuote(tableName)}" ("{EscapeDoubleQuote(corrCol)}")
                    WHERE "{EscapeDoubleQuote(corrCol)}" IS NOT NULL AND "{EscapeDoubleQuote(isDeleteCol)}" = FALSE;
                    """);
                break;

            case DbType.MySql:
            case DbType.MySqlConnector:
                var exists = await db.Ado.GetIntAsync(
                    """
                    SELECT COUNT(1) FROM information_schema.statistics
                    WHERE table_schema = DATABASE()
                      AND table_name = @tableName
                      AND index_name = @indexName
                    """,
                    new { tableName, indexName = CorrelationIdIndexName });
                if (exists == 0)
                {
                    await db.Ado.ExecuteCommandAsync(
                        $"""
                        CREATE UNIQUE INDEX `{EscapeBacktick(CorrelationIdIndexName)}`
                        ON `{EscapeBacktick(tableName)}` ((CASE WHEN `{EscapeBacktick(isDeleteCol)}` = 0 THEN `{EscapeBacktick(corrCol)}` ELSE NULL END));
                        """);
                }
                break;
        }
    }

    /// <inheritdoc />
    public async Task ValidateAsync(ISqlSugarClient db, CancellationToken cancellationToken = default)
    {
        var (tableName, _, _) = ResolveIdentifiers(db);
        if (!db.DbMaintenance.IsAnyTable(tableName, false))
            return;

        if (!await HasCorrelationIndexAsync(db, tableName))
        {
            throw new InvalidOperationException(
                $"TenonAdmin 启动失败:表 {tableName} 缺少过滤唯一索引 {CorrelationIdIndexName}" +
                $"（WHERE CorrelationId IS NOT NULL AND IsDelete = 0）。" +
                $"请通过数据库升级脚本补齐该索引，或临时开启 TenonAdmin:Database:EnableCodeFirstInProduction=true。");
        }
    }

    private static async Task<bool> HasCorrelationIndexAsync(ISqlSugarClient db, string tableName) =>
        db.CurrentConnectionConfig.DbType switch
        {
            DbType.Sqlite => await db.Ado.GetIntAsync(
                "SELECT COUNT(1) FROM sqlite_master WHERE type = 'index' AND tbl_name = @tableName AND name = @indexName",
                new { tableName, indexName = CorrelationIdIndexName }) > 0,

            DbType.SqlServer => await db.Ado.GetIntAsync(
                "SELECT COUNT(1) FROM sys.indexes WHERE name = @indexName AND object_id = OBJECT_ID(@tableName)",
                new { tableName, indexName = CorrelationIdIndexName }) > 0,

            DbType.PostgreSQL => await db.Ado.GetIntAsync(
                "SELECT COUNT(1) FROM pg_indexes WHERE schemaname = current_schema() AND tablename = @tableName AND indexname = @indexName",
                new { tableName, indexName = CorrelationIdIndexName }) > 0,

            DbType.MySql or DbType.MySqlConnector => await db.Ado.GetIntAsync(
                """
                SELECT COUNT(1) FROM information_schema.statistics
                WHERE table_schema = DATABASE() AND table_name = @tableName AND index_name = @indexName
                """,
                new { tableName, indexName = CorrelationIdIndexName }) > 0,

            _ => true,
        };

    private static (string TableName, string CorrelationColumn, string IsDeleteColumn) ResolveIdentifiers(ISqlSugarClient db)
    {
        var entity = db.EntityMaintenance.GetEntityInfo<SysFile>();
        var tableName = entity.DbTableName;
        var corrCol = entity.Columns.First(c => c.PropertyName == nameof(SysFile.CorrelationId)).DbColumnName;
        var isDeleteCol = entity.Columns.First(c => c.PropertyName == nameof(SysFile.IsDelete)).DbColumnName;

        // PostgreSQL 开启 PgSqlIsAutoToLower 时，未显式加引号的建表/列名默认小写。
        if (db.CurrentConnectionConfig.DbType == DbType.PostgreSQL &&
            db.CurrentConnectionConfig.MoreSettings?.PgSqlIsAutoToLower != false)
        {
            tableName = tableName.ToLowerInvariant();
            corrCol = corrCol.ToLowerInvariant();
            isDeleteCol = isDeleteCol.ToLowerInvariant();
        }

        return (tableName, corrCol, isDeleteCol);
    }

    private static string EscapeDoubleQuote(string s) => s.Replace("\"", "\"\"");
    private static string EscapeSingleQuote(string s) => s.Replace("'", "''");
    private static string EscapeBracket(string s) => s.Replace("]", "]]");
    private static string EscapeBacktick(string s) => s.Replace("`", "``");
}
