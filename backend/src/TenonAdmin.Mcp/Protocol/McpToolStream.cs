using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TenonAdmin.Core;

namespace TenonAdmin.Mcp;

/// <summary>旧版 GET 与新版订阅共用工具变更流。流上不传业务数据，执行端仍需逐次鉴权。</summary>
internal sealed class McpToolStream(McpInvocation invocation, JsonElement? id, bool listen) : IActionResult
{
    // 避免长连接无限占用轮询资源。不同副本均读同一份授权数据，不依赖进程内变更广播。
    private static readonly SemaphoreSlim Slots = new(64);

    public static IActionResult Open(HttpContext http, McpInvocation invocation, JsonElement? id = null, bool listen = true)
    {
        if (http.Request.GetTypedHeaders().Accept?.Any(a => a.Quality != 0 &&
                string.Equals(a.MediaType.Value, "text/event-stream", StringComparison.OrdinalIgnoreCase)) != true)
            return new StatusCodeResult(406);
        return new McpToolStream(invocation, id, listen);
    }

    public async Task ExecuteResultAsync(ActionContext context)
    {
        var response = context.HttpContext.Response;
        var ct = context.HttpContext.RequestAborted;
        if (!Slots.Wait(0))
        {
            response.StatusCode = 429;
            return;
        }

        try
        {
            response.ContentType = "text/event-stream";
            response.Headers["X-Accel-Buffering"] = "no";
            var meta = new Dictionary<string, object?> { ["io.modelcontextprotocol/subscriptionId"] = id };
            if (id.HasValue)
            {
                await SendAsync(new
                {
                    jsonrpc = "2.0", method = "notifications/subscriptions/acknowledged",
                    @params = new { _meta = meta, notifications = listen ? (object)new { toolsListChanged = true } : new { } },
                });
            }
            else await SendAsync(null);

            var previous = invocation.Tools.Select(t => t.Name).ToArray();
            while (listen && !ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                IReadOnlyList<IMcpTool> current;
                try { current = await invocation.RefreshToolsAsync!(); }
                catch (AdminException) { break; }

                var names = current.Select(t => t.Name).ToArray();
                if (previous.SequenceEqual(names)) await SendAsync(null);
                else
                {
                    await SendAsync(new
                    {
                        jsonrpc = "2.0", method = "notifications/tools/list_changed",
                        @params = id.HasValue ? (object)new { _meta = meta } : new { },
                    });
                    previous = names;
                }
            }

            if (id.HasValue && !ct.IsCancellationRequested)
                await SendAsync(new { jsonrpc = "2.0", id, result = new { resultType = "complete", _meta = meta } });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally { Slots.Release(); }

        async Task SendAsync(object? message)
        {
            var frame = message is null ? ":\n\n" : $"data: {JsonSerializer.Serialize(message)}\n\n";
            await response.WriteAsync(frame, ct);
            await response.Body.FlushAsync(ct);
        }
    }
}
