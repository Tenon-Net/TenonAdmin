using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using TenonAdmin.Services;

namespace TenonAdmin.Tests;

public partial class McpHttpTests
{
    [Fact]
    public async Task Subscription_acknowledges_only_supported_filters_notifies_changes_and_ends_on_revocation()
    {
        using var host = new McpFactory();
        await SeedUserAsync(host.Services, LargeId, "subscriber");
        var roleId = await AddInspectorRoleAsync(host.Services, LargeId);
        using var browser = await LoginAsync(host, "subscriber");
        using var mcp = host.NewClient();
        var grant = await IssueAsync(browser, "ide", InspectUserTool);
        const string version = "2026-07-28";
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = JsonContent.Create(new
            {
                jsonrpc = "2.0", id = "subscription-1", method = "subscriptions/listen",
                @params = new
                {
                    _meta = new Dictionary<string, object>
                    {
                        ["io.modelcontextprotocol/protocolVersion"] = version,
                        ["io.modelcontextprotocol/clientCapabilities"] = new { },
                    },
                    notifications = new { toolsListChanged = true, promptsListChanged = true },
                },
            }),
        };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", grant.Token);
        request.Headers.Add("Mcp-Method", "subscriptions/listen");
        request.Headers.Add("MCP-Protocol-Version", version);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        using var response = await mcp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));

        async Task<JsonElement> ReadEvent()
        {
            while (await reader.ReadLineAsync(timeout.Token) is string line)
                if (line.StartsWith("data: ", StringComparison.Ordinal))
                {
                    using var doc = JsonDocument.Parse(line[6..]);
                    return doc.RootElement.Clone();
                }
            throw new EndOfStreamException();
        }

        var ack = await ReadEvent();
        Assert.Equal("notifications/subscriptions/acknowledged", ack.GetProperty("method").GetString());
        var filter = ack.GetProperty("params").GetProperty("notifications");
        Assert.True(filter.GetProperty("toolsListChanged").GetBoolean());
        Assert.False(filter.TryGetProperty("promptsListChanged", out _));

        using (var scope = host.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IRbacService>().SetRoleMenusAsync(roleId, []);
        Assert.Empty(await ToolsAsync(mcp, grant.Token));
        var change = await ReadEvent();
        Assert.Equal("notifications/tools/list_changed", change.GetProperty("method").GetString());
        Assert.Equal("subscription-1", change.GetProperty("params").GetProperty("_meta")
            .GetProperty("io.modelcontextprotocol/subscriptionId").GetString());

        await ReadOkAsync(await browser.DeleteAsync($"{PersonalPath}/{grant.Id}"));
        var completion = await ReadEvent();
        Assert.Equal("subscription-1", completion.GetProperty("id").GetString());
        Assert.Equal("complete", completion.GetProperty("result").GetProperty("resultType").GetString());
    }
}
