using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TenonAdmin.Core;
using TenonAdmin.Mcp;

namespace TenonAdmin.Tests;

public class McpProtocolTests
{
    private const string ModernVersion = "2026-07-28";
    private const string ModernMeta = """
        "_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientCapabilities":{}}
        """;
    private static readonly McpToolContext Caller = new(5, false, []);

    [Theory]
    [InlineData("2025-03-26", "2025-03-26")]
    [InlineData("2025-06-18", "2025-06-18")]
    [InlineData("2025-11-25", "2025-11-25")]
    [InlineData("2024-11-05", "2025-11-25")]
    public async Task LegacyInitialize_NegotiatesOnlyHandshakeVersions(string requested, string expected)
    {
        var response = await new McpProtocol().DispatchAsync(Request($$"""
            {"jsonrpc":"2.0","id":"legacy","method":"initialize","params":{"protocolVersion":"{{requested}}"} }
            """), Invocation());

        var body = Body(response);
        Assert.Equal("legacy", body.GetProperty("id").GetString());
        var result = body.GetProperty("result");
        Assert.Equal(expected, result.GetProperty("protocolVersion").GetString());
        Assert.False(result.GetProperty("capabilities").GetProperty("tools").GetProperty("listChanged").GetBoolean());
        Assert.False(result.TryGetProperty("resultType", out _));
    }

    [Fact]
    public async Task ModernDiscoveryAndPing_DoNotRequireInitializationOrSession()
    {
        var protocol = new McpProtocol();
        var discovery = await protocol.DispatchAsync(ModernRequest("server/discover"), Invocation());
        var result = Body(discovery).GetProperty("result");
        Assert.Equal("complete", result.GetProperty("resultType").GetString());
        Assert.Equal(ModernVersion, result.GetProperty("supportedVersions")[0].GetString());
        Assert.Equal("TenonAdmin.Mcp", result.GetProperty("_meta").GetProperty("io.modelcontextprotocol/serverInfo")
            .GetProperty("name").GetString());

        var ping = await protocol.DispatchAsync(ModernRequest("ping"), Invocation());
        Assert.Equal("complete", Body(ping).GetProperty("result").GetProperty("resultType").GetString());
        var unsupported = await protocol.DispatchAsync(ModernRequest("resources/list"), Invocation());
        Assert.Equal(404, Assert.IsType<JsonResult>(unsupported).StatusCode);
        Assert.Equal(-32601, ErrorCodeOf(unsupported));
    }

    [Theory]
    [InlineData("MCP-Protocol-Version", "2025-11-25")]
    [InlineData("Mcp-Method", "tools/list")]
    [InlineData("Mcp-Name", "other_tool")]
    [InlineData("Mcp-Name", "=?base64?%?=")]
    public async Task ModernRequest_RejectsMismatchedHeadersBeforeInvokingTool(string header, string value)
    {
        var request = ModernRequest("tools/call", """ "name":"query" """, "query");
        request.Request.Headers[header] = value;
        var response = await new McpProtocol().DispatchAsync(request, Invocation([new Tool("query")],
            (_, _) => throw new InvalidOperationException("工具执行不应开始")));

        Assert.Equal(400, Assert.IsType<JsonResult>(response).StatusCode);
        Assert.Equal(-32020, ErrorCodeOf(response));
    }

    [Fact]
    public async Task ModernRequest_ReturnsRecognizedVersionNegotiationError()
    {
        const string unsupportedVersion = "2031-01-01";
        var request = Request($$"""
            {"jsonrpc":"2.0","id":7,"method":"ping","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"{{unsupportedVersion}}","io.modelcontextprotocol/clientCapabilities":{} } } }
            """);
        request.Request.Headers["MCP-Protocol-Version"] = unsupportedVersion;
        request.Request.Headers["Mcp-Method"] = "ping";
        var response = await new McpProtocol().DispatchAsync(request, Invocation());

        Assert.Equal(400, Assert.IsType<JsonResult>(response).StatusCode);
        Assert.Equal(-32022, ErrorCodeOf(response));
        var data = Body(response).GetProperty("error").GetProperty("data");
        Assert.Equal(unsupportedVersion, data.GetProperty("requested").GetString());
        Assert.Contains(data.GetProperty("supported").EnumerateArray(), version => version.GetString() == ModernVersion);
    }

    [Fact]
    public async Task ModernCall_DecodesNameHeaderAndAdheresToApiId()
    {
        var originalName = "query";
        var encodedName = "=?base64?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(originalName)) + "?=";
        var request = ModernRequest("tools/call", """ "name":"query","arguments":{} """, encodedName);
        List<string> calls = [];
        var response = await new McpProtocol().DispatchAsync(request, Invocation(
            [new Tool(originalName, () => new { id = 9_007_199_254_740_993L, otherId = 5L })],
            async (name, execute) =>
            {
                calls.Add(name);
                return await execute();
            }));

        Assert.Equal(originalName, Assert.Single(calls));
        var result = Body(response).GetProperty("result");
        Assert.Equal("complete", result.GetProperty("resultType").GetString());
        Assert.False(result.GetProperty("isError").GetBoolean());
        var ids = result.GetProperty("structuredContent");
        Assert.Equal("9007199254740993", ids.GetProperty("id").GetString());
        Assert.Equal(5L, ids.GetProperty("otherId").GetInt64());
        Assert.Contains("9007199254740993", result.GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task ToolList_SortsAndPaginatesTheAuthorizedSet()
    {
        var tools = Enumerable.Range(0, 33).Reverse().Select(i => (IMcpTool)new Tool($"tool_{i:D2}")).ToArray();
        var protocol = new McpProtocol();
        var first = await protocol.DispatchAsync(Request("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""), Invocation(tools));
        var listing = Body(first).GetProperty("result");
        Assert.Equal(32, listing.GetProperty("tools").GetArrayLength());
        Assert.Equal("tool_00", listing.GetProperty("tools")[0].GetProperty("name").GetString());

        var cursor = listing.GetProperty("nextCursor").GetString();
        var next = await protocol.DispatchAsync(Request($$"""
            {"jsonrpc":"2.0","id":2,"method":"tools/list","params":{"cursor":"{{cursor}}"} }
            """), Invocation(tools));
        var second = Body(next).GetProperty("result");
        Assert.Equal("tool_32", Assert.Single(second.GetProperty("tools").EnumerateArray()).GetProperty("name").GetString());
        Assert.False(second.TryGetProperty("nextCursor", out _));
    }

    [Fact]
    public async Task ToolCall_RecordsUnavailableToolWithoutDistinguishingWhetherItExists()
    {
        var request = """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"private_tool"}}""";
        List<string> calls = [];
        var protocol = new McpProtocol();
        var unknown = await protocol.DispatchAsync(Request(request), Invocation([], async (name, execute) =>
        {
            calls.Add(name);
            return await execute();
        }));
        var denied = await protocol.DispatchAsync(Request(request), Invocation([new Tool("private_tool")], (name, _) =>
        {
            calls.Add(name);
            throw new AdminException(ErrorCode.NoPermission);
        }));

        Assert.Equal(["private_tool", "private_tool"], calls);
        Assert.Equal(-32602, ErrorCodeOf(unknown));
        Assert.Equal(Body(unknown).GetRawText(), Body(denied).GetRawText());
        Assert.DoesNotContain("private_tool", Body(unknown).GetRawText());
    }

    [Theory]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"query","arguments":[1]}}""")]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"query","arguments":{"id":1,"id":2}}}""")]
    public async Task ToolCall_SendsMalformedArgumentsThroughAuditWithoutExecutingTool(string json)
    {
        List<string> calls = [];
        var invocation = Invocation([new Tool("query", () => throw new InvalidOperationException())], async (name, execute) =>
        {
            calls.Add(name);
            return await execute();
        });
        var response = await new McpProtocol().DispatchAsync(Request(json), invocation);
        Assert.Equal("query", Assert.Single(calls));
        Assert.Equal(-32602, ErrorCodeOf(response));
        Assert.Equal((int)McpErrors.InvalidArguments, Body(response).GetProperty("error").GetProperty("data").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task ToolCall_ReturnsOnlySafeBusinessErrorFields()
    {
        var request = ModernRequest("tools/call", """ "name":"query" """, "query");
        var response = await new McpProtocol().DispatchAsync(request, Invocation(
            [new Tool("query", () => throw new AdminException(ErrorCode.UserNotFound,
                new Dictionary<string, object?> { ["userId"] = "private-value" }, "private-value"))]));
        var result = Body(response).GetProperty("result");

        Assert.True(result.GetProperty("isError").GetBoolean());
        Assert.Equal((int)ErrorCode.UserNotFound, result.GetProperty("structuredContent").GetProperty("code").GetInt32());
        Assert.DoesNotContain("private-value", result.GetRawText());
    }

    [Fact]
    public async Task ToolCall_RejectsOversizedResultWithSafeError()
    {
        var request = ModernRequest("tools/call", """ "name":"query" """, "query");
        var response = await new McpProtocol().DispatchAsync(request, Invocation(
            [new Tool("query", () => new { payload = new string('x', 65_536) })]));

        Assert.Equal(-32603, ErrorCodeOf(response));
        Assert.DoesNotContain("payload", Body(response).GetRawText());
    }

    [Fact]
    public async Task NotificationsAreAcknowledgedWithoutDispatchingTools()
    {
        var protocol = new McpProtocol();
        var invocation = Invocation([new Tool("query")], (_, _) => throw new InvalidOperationException());
        var notification = await protocol.DispatchAsync(Request("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""), invocation);
        var missingId = await protocol.DispatchAsync(Request("""
            {"jsonrpc":"2.0","method":"tools/call","params":{"name":"query"}}
            """), invocation);
        Assert.IsType<AcceptedResult>(notification);
        Assert.IsType<AcceptedResult>(missingId);
    }

    [Theory]
    [InlineData("[", -32700)]
    [InlineData("""[{"jsonrpc":"2.0","id":1,"method":"ping"}]""", -32600)]
    [InlineData("""{"jsonrpc":"2.0","id":null,"method":"ping"}""", -32600)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/list","method":"ping"}""", -32600)]
    public async Task InvalidJsonRpcReceivesProtocolError(string json, int code)
    {
        var response = await new McpProtocol().DispatchAsync(Request(json), Invocation());
        Assert.Equal(code, ErrorCodeOf(response));
        Assert.Equal(400, Assert.IsType<JsonResult>(response).StatusCode);
    }

    private static McpInvocation Invocation(IReadOnlyList<IMcpTool>? tools = null,
        Func<string, Func<Task<object>>, Task<object>>? invoke = null) =>
        new(tools ?? [], Caller, invoke ?? ((_, execute) => execute()));

    private static DefaultHttpContext Request(string json)
    {
        var http = new DefaultHttpContext();
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(json));
        http.Request.ContentType = "application/json";
        http.Request.Headers.Accept = "application/json, text/event-stream";
        return http;
    }

    private static DefaultHttpContext ModernRequest(string method, string additionalParams = "", string? name = null)
    {
        var parameterFields = string.IsNullOrEmpty(additionalParams) ? ModernMeta : ModernMeta + "," + additionalParams;
        var http = Request($$"""
            {"jsonrpc":"2.0","id":1,"method":"{{method}}","params":{ {{parameterFields}} } }
            """);
        http.Request.Headers["MCP-Protocol-Version"] = ModernVersion;
        http.Request.Headers["Mcp-Method"] = method;
        if (name is not null)
            http.Request.Headers["Mcp-Name"] = name;
        return http;
    }

    private static JsonElement Body(IActionResult response) =>
        Assert.IsType<JsonElement>(Assert.IsType<JsonResult>(response).Value);

    private static int ErrorCodeOf(IActionResult response) => Body(response).GetProperty("error").GetProperty("code").GetInt32();

    private sealed class Tool(string name, Func<object>? execute = null) : IMcpTool
    {
        public string Name { get; } = name;
        public string Description => "查询";
        public string Permission => "GET:/api/v1/biz/reports";
        public bool RequiresSession => false;
        public bool RequiresUnrestrictedScope => false;
        public object InputSchema => new { type = "object" };

        public Task<object> ExecuteAsync(JsonElement arguments, McpToolContext context, CancellationToken cancellationToken) =>
            Task.FromResult(execute is null ? new { } : execute());
    }
}
