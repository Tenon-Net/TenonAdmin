using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using TenonAdmin.Mcp;

namespace TenonAdmin.Tests;

public partial class McpHttpTests
{
    private const string Authority = "https://id.example.test";
    private const string Resource = "https://localhost/mcp";

    private sealed class OAuthFactory : McpFactory
    {
        public string ResourceUrl { get; init; } = Resource;
        public readonly SymmetricSecurityKey Key = new(RandomNumberGenerator.GetBytes(32));

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("TenonAdmin:Mcp:Authority", Authority);
            builder.UseSetting("TenonAdmin:Mcp:ResourceUrl", ResourceUrl);
            builder.ConfigureTestServices(services => services.Configure<JwtBearerOptions>(McpCredentials.Scheme, o =>
            {
                // 用内存元数据替代外部授权服务器，仍然通过实际的 JWT 验签和访问令牌校验链。
                o.Configuration = new OpenIdConnectConfiguration { Issuer = Authority };
                o.Configuration.SigningKeys.Add(Key);
            }));
        }
    }

    [Fact]
    public async Task OAuth_metadata_at_the_challenged_path_includes_the_entire_public_resource_path()
    {
        using var host = new OAuthFactory { ResourceUrl = "https://localhost/tenant/mcp" };
        using var client = host.NewClient();
        using var challenge = await SendMcpAsync(client, null, new { });
        const string metadataUrl = "https://localhost/.well-known/oauth-protected-resource/tenant/mcp";
        Assert.Contains($"resource_metadata=\"{metadataUrl}\"", challenge.Headers.WwwAuthenticate.ToString());
        using var metadata = await client.GetAsync(metadataUrl);
        Assert.Equal(host.ResourceUrl, (await metadata.ReadEnvelope()).GetProperty("resource").GetString());
    }

    [Fact]
    public async Task OAuth_resource_verifies_local_approval_client_audience_lifetime_and_scope()
    {
        using var host = new OAuthFactory();
        using var browser = await LoginAsync(host, "superAdmin");
        var dashboard = await ReadOkAsync(await browser.GetAsync(PersonalPath));
        Assert.True(dashboard.GetProperty("oAuthEnabled").GetBoolean());
        using var client = host.NewClient();
        using var metadata = await client.GetAsync("/.well-known/oauth-protected-resource/mcp");
        var config = await metadata.ReadEnvelope();
        Assert.Equal(Resource, config.GetProperty("resource").GetString());
        Assert.Equal(Authority, config.GetProperty("authorization_servers")[0].GetString());
        using var challenge = await SendMcpAsync(client, null, new { });
        Assert.Equal(HttpStatusCode.Unauthorized, challenge.StatusCode);
        Assert.Contains("resource_metadata=", challenge.Headers.WwwAuthenticate.ToString());

        var browserToken = new JsonWebTokenHandler().ReadJsonWebToken(browser.DefaultRequestHeaders.Authorization!.Parameter);
        using var scope = host.Services.CreateScope();
        var services = scope.ServiceProvider;
        var accessor = services.GetRequiredService<IHttpContextAccessor>();
        var context = new DefaultHttpContext { RequestServices = services };
        context.User = new ClaimsPrincipal(new ClaimsIdentity(browserToken.Claims, "web"));
        accessor.HttpContext = context;
        McpGrantInfo grant;
        try
        {
            grant = await services.GetRequiredService<IMcpGrantService>().ApproveOAuthAsync("ide-1",
                new McpIssueInput("IDE", [CurrentUserTool, InspectUserTool]), CancellationToken.None);
        }
        finally
        {
            accessor.HttpContext = null;
        }
        Assert.True(grant.SessionBound);
        Assert.Equal("oauth", grant.Kind);
        string Token(string clientId = "ide-1", string audience = Resource, string tools = "mcp:get_current_user",
            int minutes = 15, string? user = null)
        {
            var now = DateTime.UtcNow;
            return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = Authority, Audience = audience, IssuedAt = now, Expires = now.AddMinutes(minutes),
                SigningCredentials = new SigningCredentials(host.Key, SecurityAlgorithms.HmacSha256),
                Claims = new Dictionary<string, object>
                {
                    ["sub"] = user ?? browserToken.Subject, ["client_id"] = clientId, ["scope"] = tools,
                    ["mcp_grant_id"] = grant.Id.ToString(CultureInfo.InvariantCulture),
                }
            });
        }

        var valid = Token();
        Assert.Equal(CurrentUserTool, Assert.Single(await ToolsAsync(client, valid)));
        using var stepUp = await SendMcpAsync(client, valid, new
        {
            jsonrpc = "2.0", id = 1, method = "tools/call", @params = new { name = InspectUserTool },
        });
        Assert.Equal(HttpStatusCode.Forbidden, stepUp.StatusCode);
        var header = stepUp.Headers.WwwAuthenticate.ToString();
        Assert.Contains("insufficient_scope", header);
        Assert.Contains($"scope=\"mcp:{InspectUserTool}\"", header);
        Assert.Contains("resource_metadata=", header);
        var unapproved = await CallAsync(client, valid, "query_exception_logs", new { });
        Assert.Equal(-32602, unapproved.GetProperty("error").GetProperty("code").GetInt32());
        await AssertMcpUnauthorizedAsync(client, Token(clientId: "another"));
        await AssertMcpUnauthorizedAsync(client, Token(user: "99"));
        await AssertMcpUnauthorizedAsync(client, Token(audience: "https://another.example/mcp"));
        await AssertMcpUnauthorizedAsync(client, Token(minutes: 16));
        using var denied = await SendMcpAsync(client, Token(tools: "profile"), new { });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        // 暂停 OAuth 的副本仍须让用户撤销旧授权，恢复配置也不能让已撤销的令牌重新生效。
        using (var paused = new McpFactory { DbPath = host.DbPath, InitializeDatabase = false })
        using (var owner = await LoginAsync(paused, "superAdmin"))
        {
            var overview = await ReadOkAsync(await owner.GetAsync(PersonalPath));
            var unavailable = Assert.Single(overview.GetProperty("grants").EnumerateArray());
            Assert.False(unavailable.GetProperty("active").GetBoolean());
            Assert.True(unavailable.GetProperty("revocable").GetBoolean());
            Assert.Equal(CurrentUserTool, Assert.Single(await ToolsAsync(client, valid)));
            await ReadOkAsync(await owner.DeleteAsync($"{PersonalPath}/{grant.Id}"));
            var after = await ReadOkAsync(await owner.GetAsync(PersonalPath));
            Assert.False(Assert.Single(after.GetProperty("grants").EnumerateArray()).GetProperty("revocable").GetBoolean());
        }
        await AssertMcpUnauthorizedAsync(client, valid);
        await AssertMcpUnauthorizedAsync(client, Token());
    }
}
