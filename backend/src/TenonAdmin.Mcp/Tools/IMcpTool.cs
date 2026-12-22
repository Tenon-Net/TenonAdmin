using System.Text.Json;

namespace TenonAdmin.Mcp;

/// <summary>显式发布的只读 MCP 查询工具。处理器必须保持只读，客户端会收到 readOnlyHint 提示。</summary>
public interface IMcpTool
{
    /// <summary>稳定且唯一的工具名，用于工具清单、授权和调用。</summary>
    string Name { get; }

    /// <summary>提供给客户端的用途说明。</summary>
    string Description { get; }

    /// <summary>对应的规范化 GET 路由权限码。仅内置的本人摘要工具不需要独立路由权限。</summary>
    string? Permission { get; }

    /// <summary>是否要求绑定用户批准时的后台会话。</summary>
    bool RequiresSession { get; }

    /// <summary>查询全局数据时是否要求调用者的数据范围不受限。</summary>
    bool RequiresUnrestrictedScope { get; }

    /// <summary>工具参数的 JSON Schema，根类型为 object。</summary>
    object InputSchema { get; }

    /// <summary>在已鉴权且已绑定数据范围的请求内执行，仅返回为工具声明的安全字段。</summary>
    Task<object> ExecuteAsync(JsonElement arguments, McpToolContext context, CancellationToken cancellationToken);
}

/// <summary>本次工具执行所属的用户与有效权限信息。</summary>
/// <param name="UserId">调用者的用户 Id。</param>
/// <param name="IsSuperAdmin">调用者当前是否为超管。</param>
/// <param name="Permissions">当前用户权限与客户端授权工具的权限码交集。</param>
public sealed record McpToolContext(long UserId, bool IsSuperAdmin, IReadOnlyCollection<string> Permissions);
