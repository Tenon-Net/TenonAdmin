using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TenonAdmin.AspNetCore;
using TenonAdmin.Core;

namespace TenonAdmin.Mcp;

/// <summary>处理已认证的 Streamable HTTP 请求。</summary>
public interface IMcpProtocol
{
    /// <summary>解析请求并返回 MCP 协议响应。每次调用使用本次请求的鉴权结果。</summary>
    Task<IActionResult> DispatchAsync(HttpContext http, McpInvocation invocation);
}

/// <summary>由宿主提供给协议层的本次请求执行上下文。</summary>
/// <param name="Tools">调用者在当前授权下可用的工具。</param>
/// <param name="Caller">当前用户以及该授权允许的权限。</param>
/// <param name="InvokeAsync">包装工具调用的执行入口，记录成功、失败和拒绝。</param>
public sealed record McpInvocation(IReadOnlyList<IMcpTool> Tools, McpToolContext Caller,
    Func<string, Func<Task<object>>, Task<object>> InvokeAsync)
{
    /// <summary>通过当前授权重新计算工具清单。未提供时不声明清单通知能力。</summary>
    public Func<Task<IReadOnlyList<IMcpTool>>>? RefreshToolsAsync { get; init; }
    /// <summary>当已批准的工具仅缺 OAuth 范围时返回追加授权质询。</summary>
    public Func<string, IActionResult?>? ChallengeMissingScope { get; init; }
}

/// <summary>支持旧版初始化和新版逐请求版本声明的 MCP 处理器。</summary>
public class McpProtocol : IMcpProtocol
{
    private const string ModernVersion = "2026-07-28";
    private const string LatestLegacyVersion = "2025-11-25";
    private const string LegacyDefaultVersion = "2025-03-26";
    private const string VersionHeader = "MCP-Protocol-Version";
    private const string ProtocolVersionKey = "io.modelcontextprotocol/protocolVersion";
    private const string ClientCapabilitiesKey = "io.modelcontextprotocol/clientCapabilities";
    private const string ServerInfoKey = "io.modelcontextprotocol/serverInfo";
    private const int MaxToolPage = 32;
    private const int MaxToolResultBytes = 64 * 1024;
    private const int MaxResponseBytes = 256 * 1024;
    private static readonly string[] Versions = [ModernVersion, LatestLegacyVersion, "2025-06-18", LegacyDefaultVersion];
    private static object Capabilities(McpInvocation invocation) =>
        new { tools = new { listChanged = invocation.RefreshToolsAsync is not null } };
    private static readonly object ServerInfo = new
    {
        name = "TenonAdmin.Mcp",
        version = typeof(McpProtocol).Assembly.GetName().Version?.ToString(3) ?? "0.1.0",
    };
    private static readonly JsonSerializerOptions WireJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JavaScriptSafeInt64Converter() },
    };

    /// <inheritdoc />
    public virtual async Task<IActionResult> DispatchAsync(HttpContext http, McpInvocation invocation)
    {
        if (!AcceptsJson(http.Request))
            return new StatusCodeResult(StatusCodes.Status406NotAcceptable);

        JsonDocument document;
        try
        {
            document = await JsonDocument.ParseAsync(http.Request.Body, new() { MaxDepth = 32 }, http.RequestAborted);
        }
        catch (JsonException)
        {
            return Error(null, -32700, "Parse error", StatusCodes.Status400BadRequest);
        }

        using (document)
            return await DispatchMessageAsync(http, invocation, document.RootElement);
    }

    private async Task<IActionResult> DispatchMessageAsync(HttpContext http, McpInvocation invocation, JsonElement message)
    {
        if (!IsUniqueObject(message) || ReadString(message, "jsonrpc") != "2.0")
            return Error(null, -32600, "Invalid Request", StatusCodes.Status400BadRequest);

        var hasId = message.TryGetProperty("id", out var rawId);
        if (hasId && !IsRequestId(rawId))
            return Error(null, -32600, "Invalid Request", StatusCodes.Status400BadRequest);

        JsonElement? id = hasId ? rawId.Clone() : null;
        var method = ReadString(message, "method");
        var versionHeader = ReadHeader(http.Request, VersionHeader);
        if (string.IsNullOrEmpty(method))
        {
            // 旧版允许会话内向服务端响应。本服务端不主动发送请求，只接收这类消息。
            if (hasId && versionHeader.IsValid && versionHeader.Value != ModernVersion
                && !message.TryGetProperty("method", out _)
                && (message.TryGetProperty("result", out _) ^ message.TryGetProperty("error", out _)))
                return new AcceptedResult();
            return Error(id, -32600, "Invalid Request", StatusCodes.Status400BadRequest);
        }
        if (message.TryGetProperty("result", out _) || message.TryGetProperty("error", out _))
            return Error(id, -32600, "Invalid Request", StatusCodes.Status400BadRequest);

        var parameters = Read(message, "params");
        if (parameters.ValueKind != JsonValueKind.Undefined && !IsUniqueObject(parameters))
            return InvalidParams(id, StatusCodes.Status400BadRequest);

        var metadata = Read(parameters, "_meta");
        var hasModernMetadata = metadata.ValueKind == JsonValueKind.Object && metadata.TryGetProperty(ProtocolVersionKey, out _);
        var modern = hasModernMetadata || versionHeader.Value == ModernVersion || method == "server/discover";
        var version = versionHeader.Value ?? LegacyDefaultVersion;
        if (!versionHeader.IsValid)
            return modern ? HeaderMismatch(id) : InvalidParams(id, StatusCodes.Status400BadRequest);
        if (!DateOnly.TryParseExact(version, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            return modern ? HeaderMismatch(id) : InvalidParams(id, StatusCodes.Status400BadRequest);
        if (!modern && !Versions.Contains(version, StringComparer.Ordinal))
            return UnsupportedVersion(id, version);

        if (modern)
        {
            var requestVersion = ReadString(metadata, ProtocolVersionKey);
            if (versionHeader.Value is null || !string.Equals(versionHeader.Value, requestVersion, StringComparison.Ordinal)
                || !HeaderMatches(http.Request, "Mcp-Method", method))
                return HeaderMismatch(id);
            if (version != ModernVersion)
                return UnsupportedVersion(id, version);
            if (!IsUniqueObject(metadata) || !IsUniqueObject(Read(metadata, ClientCapabilitiesKey)))
                return InvalidParams(id, StatusCodes.Status400BadRequest);

            var expectedName = method switch
            {
                "tools/call" or "prompts/get" => ReadString(parameters, "name"),
                "resources/read" => ReadString(parameters, "uri"),
                _ => null,
            };
            if (method is "tools/call" or "prompts/get" or "resources/read")
            {
                if (expectedName is null)
                    return InvalidParams(id, StatusCodes.Status400BadRequest);
                if (!HeaderMatches(http.Request, "Mcp-Name", expectedName, decode: true))
                    return HeaderMismatch(id);
            }
        }

        // 通知无请求 Id，不能执行有副作用的处理或发送 JSON-RPC 响应。
        if (!hasId)
            return new AcceptedResult();

        try
        {
            return method switch
            {
                "initialize" when !modern => Initialize(id, parameters, invocation),
                "server/discover" when modern => Success(id, true, new()
                {
                    ["supportedVersions"] = Versions,
                    ["capabilities"] = Capabilities(invocation),
                }),
                "subscriptions/listen" when modern && invocation.RefreshToolsAsync is not null =>
                    Subscribe(http, id!.Value, parameters, invocation),
                "ping" => Success(id, modern, []),
                "tools/list" => ListTools(id, modern, parameters, invocation.Tools),
                "tools/call" => await CallToolAsync(id, modern, version, parameters, invocation, http.RequestAborted),
                _ => Error(id, -32601, "Method not found", modern ? StatusCodes.Status404NotFound : StatusCodes.Status200OK),
            };
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // 协议层不回显工具消息、请求参数和堆栈。
            return Error(id, -32603, "Internal error", data: BusinessError(ErrorCode.SystemError));
        }
    }

    private static IActionResult Subscribe(HttpContext http, JsonElement id, JsonElement parameters, McpInvocation invocation)
    {
        var filter = Read(parameters, "notifications");
        var flag = Read(filter, "toolsListChanged");
        if (!IsUniqueObject(filter) || flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False or JsonValueKind.Undefined))
            return InvalidParams(id);
        return McpToolStream.Open(http, invocation, id, flag.ValueKind == JsonValueKind.True);
    }

    private static IActionResult Initialize(JsonElement? id, JsonElement parameters, McpInvocation invocation)
    {
        var requested = ReadString(parameters, "protocolVersion");
        if (string.IsNullOrEmpty(requested))
            return InvalidParams(id, StatusCodes.Status400BadRequest);
        // 旧版客户端无法无握手切换到新版，只协商握手式版本。
        var selected = requested != ModernVersion && Versions.Contains(requested, StringComparer.Ordinal)
            ? requested : LatestLegacyVersion;
        return Success(id, false, new()
        {
            ["protocolVersion"] = selected,
            ["capabilities"] = Capabilities(invocation),
            ["serverInfo"] = ServerInfo,
        });
    }

    private static IActionResult ListTools(JsonElement? id, bool modern, JsonElement parameters, IReadOnlyList<IMcpTool> tools)
    {
        var after = "";
        var cursor = Read(parameters, "cursor");
        if (cursor.ValueKind != JsonValueKind.Undefined &&
            (cursor.ValueKind != JsonValueKind.String || !TryReadCursor(cursor.GetString()!, out after)))
            return InvalidParams(id);

        var page = tools.Where(tool => StringComparer.Ordinal.Compare(tool.Name, after) > 0)
            .OrderBy(tool => tool.Name, StringComparer.Ordinal)
            .Take(MaxToolPage + 1).ToArray();

        Dictionary<string, object?> result = new()
        {
            ["tools"] = page.Take(MaxToolPage).Select(tool => new
            {
                tool.Name,
                tool.Description,
                tool.InputSchema,
                annotations = new { readOnlyHint = true, destructiveHint = false },
            }).ToArray(),
        };

        if (page.Length > MaxToolPage)
            result["nextCursor"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(page[MaxToolPage - 1].Name));

        return Success(id, modern, result);
    }

    private static async Task<IActionResult> CallToolAsync(JsonElement? id, bool modern, string version,
        JsonElement parameters, McpInvocation invocation, CancellationToken cancellationToken)
    {
        var name = ReadString(parameters, "name");
        if (!IsToolName(name))
            return InvalidParams(id);

        try
        {
            var result = await invocation.InvokeAsync(name!, async () =>
            {
                var tool = invocation.Tools.FirstOrDefault(tool => string.Equals(tool.Name, name, StringComparison.Ordinal));
                AdminException.ThrowIf(tool is null, ErrorCode.NoPermission);
                var args = Read(parameters, "arguments");
                AdminException.ThrowIf(args.ValueKind != JsonValueKind.Undefined && !IsUniqueObject(args), McpErrors.InvalidArguments);
                var value = await tool!.ExecuteAsync(args, invocation.Caller, cancellationToken);
                return SerializeBounded(value, MaxToolResultBytes);
            });

            // 标准执行入口原样返回回调输出，兼容宿主自定义入口返回的普通 DTO。
            var content = result is JsonElement element ? element : SerializeBounded(result, MaxToolResultBytes);
            return ToolResult(id, modern, version, content, isError: false);
        }
        catch (AdminException ex) when (ex.Code == ErrorCode.NoPermission)
        {
            return invocation.ChallengeMissingScope?.Invoke(name!) ?? Error(id, -32602, "Tool unavailable");
        }
        catch (AdminException ex)
        {
            if (ex.Code == McpErrors.InvalidArguments)
                return InvalidParams(id);
            var content = SerializeBounded(BusinessError(ex.Code), MaxToolResultBytes);
            return ToolResult(id, modern, version, content, isError: true);
        }
    }

    private static IActionResult ToolResult(JsonElement? id, bool modern, string version, JsonElement content, bool isError)
    {
        Dictionary<string, object?> fields = new()
        {
            ["content"] = new[] { new { type = "text", text = content.GetRawText() } },
            ["isError"] = isError,
        };
        if (modern || (version != LegacyDefaultVersion && content.ValueKind == JsonValueKind.Object))
            fields["structuredContent"] = content;
        return Success(id, modern, fields);
    }

    private static IActionResult Success(JsonElement? id, bool modern, Dictionary<string, object?> fields)
    {
        if (modern)
        {
            fields["resultType"] = "complete";
            fields["_meta"] = new Dictionary<string, object> { [ServerInfoKey] = ServerInfo };
        }
        var body = SerializeBounded(new { jsonrpc = "2.0", id, result = fields }, MaxResponseBytes);
        return new JsonResult(body, WireJson);
    }

    private static IActionResult InvalidParams(JsonElement? id, int status = StatusCodes.Status200OK) =>
        Error(id, -32602, "Invalid params", status, BusinessError(McpErrors.InvalidArguments));

    private static IActionResult HeaderMismatch(JsonElement? id) =>
        Error(id, -32020, "Required request headers are missing or do not match the request", StatusCodes.Status400BadRequest);

    private static IActionResult UnsupportedVersion(JsonElement? id, string version) =>
        Error(id, -32022, "Unsupported protocol version", StatusCodes.Status400BadRequest,
            new { supported = Versions, requested = version });

    private static IActionResult Error(JsonElement? id, int code, string message, int status = StatusCodes.Status200OK,
        object? data = null)
    {
        Dictionary<string, object?> error = new() { ["code"] = code, ["message"] = message };
        if (data is not null)
            error["data"] = data;
        var body = SerializeBounded(new { jsonrpc = "2.0", id, error }, MaxResponseBytes);
        return new JsonResult(body, WireJson) { StatusCode = status };
    }

    private static object BusinessError(ErrorCode code) => new { code = (int)code, msgKey = code.GetMsgKey() };

    private static bool AcceptsJson(HttpRequest request)
    {
        var accept = request.Headers.Accept;
        return accept.Count == 0 || accept.Where(raw => raw is not null).SelectMany(raw => raw!.Split(',')).Any(raw =>
            MediaTypeWithQualityHeaderValue.TryParse(raw, out var media) && media.Quality is not 0
            && media.MediaType?.ToLowerInvariant() is ("application/json" or "application/*" or "*/*"));
    }

    private static (bool IsValid, string? Value) ReadHeader(HttpRequest request, string name)
    {
        if (!request.Headers.TryGetValue(name, out var values))
            return (true, null);
        return values.Count == 1 && values[0] is { Length: > 0 and <= 512 } raw ? (true, raw) : (false, null);
    }

    private static bool HeaderMatches(HttpRequest request, string header, string body, bool decode = false)
    {
        var (valid, value) = ReadHeader(request, header);
        if (!valid || value is null)
            return false;
        const string encodedPrefix = "=?base64?";
        const string encodedSuffix = "?=";
        if (decode && value.StartsWith(encodedPrefix, StringComparison.Ordinal) && value.EndsWith(encodedSuffix, StringComparison.Ordinal))
        {
            try
            {
                var bytes = Convert.FromBase64String(value[encodedPrefix.Length..^encodedSuffix.Length]);
                value = new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (Exception ex) when (ex is FormatException or DecoderFallbackException)
            {
                return false;
            }
        }

        return string.Equals(value, body, StringComparison.Ordinal);
    }

    internal static bool IsToolName(string? name) =>
        name is { Length: > 0 and <= 128 } && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');

    private static bool TryReadCursor(string cursor, out string after)
    {
        after = "";
        if (cursor.Length is 0 or > 172)
            return false;
        Span<byte> buffer = stackalloc byte[128];
        if (!Convert.TryFromBase64String(cursor, buffer, out var count))
            return false;
        after = Encoding.ASCII.GetString(buffer[..count]);
        return IsToolName(after);
    }

    private static bool IsRequestId(JsonElement id) =>
        id.ValueKind == JsonValueKind.String || (id.ValueKind == JsonValueKind.Number
            && id.GetRawText().All(character => char.IsAsciiDigit(character) || character == '-'));

    private static bool IsUniqueObject(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return false;
        var names = new HashSet<string>(StringComparer.Ordinal);
        return element.EnumerateObject().All(property => names.Add(property.Name));
    }

    private static JsonElement Read(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : default;

    private static string? ReadString(JsonElement parent, string name) =>
        Read(parent, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static JsonElement SerializeBounded(object? value, int maxBytes)
    {
        using var stream = new ResponseBuffer(maxBytes);
        JsonSerializer.Serialize(stream, value, WireJson);
        using var document = JsonDocument.Parse(stream.GetBuffer().AsMemory(0, checked((int)stream.Length)));
        return document.RootElement.Clone();
    }

    private sealed class ResponseBuffer(int maxBytes) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            CheckCapacity(count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            CheckCapacity(buffer.Length);
            base.Write(buffer);
        }

        private void CheckCapacity(int bytes)
        {
            if (Position + bytes > maxBytes)
                throw new JsonException("MCP 响应超过大小限制。");
        }
    }

}
