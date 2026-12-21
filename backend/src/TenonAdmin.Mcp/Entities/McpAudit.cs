using SqlSugar;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Mcp;

/// <summary>仅存审计元数据。通过授权 ID 关联客户端，原始输入、输出和凭据不落库。</summary>
[SugarTable("mcp_audit", TableDescription = "MCP 授权与工具审计")]
[SugarIndex("idx_mcp_audit_grant", nameof(GrantId), OrderByType.Asc)]
public class McpAudit : AuditEntity
{
    [SugarColumn(IsNullable = true)]
    public long? UserId { get; set; }
    [SugarColumn(IsNullable = true)]
    public long? GrantId { get; set; }
    [SugarColumn(Length = 32)]
    public string Action { get; set; } = "";
    [SugarColumn(Length = 128, IsNullable = true)]
    public string? Tool { get; set; }
    public int ResultCode { get; set; }
    public long ElapsedMs { get; set; }
    [SugarColumn(Length = 128)]
    public string TraceId { get; set; } = "";
}
