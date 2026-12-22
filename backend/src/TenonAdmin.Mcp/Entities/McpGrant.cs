using SqlSugar;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Mcp;

/// <summary>一份有期限的用户委托。撤销后保留，避免恢复账号时重新激活。</summary>
[SugarTable("mcp_grant", TableDescription = "MCP 客户端授权")]
[SugarIndex("idx_mcp_grant_user", nameof(UserId), OrderByType.Asc)]
public class McpGrant : AuditEntity
{
    public long UserId { get; set; }
    [SugarColumn(Length = 80)]
    public string ClientName { get; set; } = "";
    [SugarColumn(Length = 256, IsNullable = true)]
    public string? OAuthClientId { get; set; }
    [SugarColumn(Length = 64, IsNullable = true)]
    public string? TokenHash { get; set; }
    [SugarColumn(Length = 64, IsNullable = true)]
    public string? BoundSessionId { get; set; }
    [SugarColumn(ColumnDataType = StaticConfig.CodeFirst_BigString)]
    public string ToolsJson { get; set; } = "[]";
    public DateTime IssuedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    [SugarColumn(IsNullable = true)]
    public DateTime? LastUsedAt { get; set; }
    [SugarColumn(IsNullable = true)]
    public DateTime? RevokedAt { get; set; }
}
