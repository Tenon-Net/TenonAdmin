using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TenonAdmin.Auth.DingTalk;
using TenonAdmin.Auth.Feishu;
using TenonAdmin.Auth.GitHub;
using TenonAdmin.Core;

namespace TenonAdmin.Tests;

/// <summary>
/// 飞书外部登录卫星包单测与 DI 装配测试：使用假 <see cref="HttpMessageHandler"/>（不触网），
/// 覆盖授权 URL 构造、OAuth2 v2 token 换取与 v1 user_info 映射、Lark 国际版端点覆写、
/// 各类异常/格式错误映射与取消传播，以及按配置条件注册与多 provider 并存。
/// </summary>
public class FeishuAuthProviderTests
{
    private sealed class SeqHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>> _steps = new();
        public List<RecordedRequest> Requests { get; } = new();

        public sealed record RecordedRequest(
            HttpMethod Method,
            Uri? RequestUri,
            string? Authorization,
            string? Body);

        public void Enqueue(HttpStatusCode status, string json) =>
            _steps.Enqueue((_, _) => Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            }));

        public void EnqueueThrow(Exception ex) =>
            _steps.Enqueue((_, _) => throw ex);

        public void EnqueueOnCancel() =>
            _steps.Enqueue(async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            });

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri,
                request.Headers.Authorization?.ToString(),
                body));

            if (_steps.Count == 0)
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);

            return await _steps.Dequeue()(request, cancellationToken);
        }
    }

    private static ExternalExchangeRequest Ex(string code = "auth-code", string redirectUri = "https://app.example/cb") =>
        new(Code: code, CodeVerifier: "verifier", Nonce: "nonce", RedirectUri: redirectUri);

    private static FeishuAuthOptions DefaultOptions(Action<FeishuAuthOptions>? configure = null)
    {
        var opts = new FeishuAuthOptions
        {
            AppId = "cli_test_app",
            AppSecret = "sec_test_value",
        };
        configure?.Invoke(opts);
        return opts;
    }

    private static FeishuExternalAuthProvider CreateProvider(FeishuAuthOptions options, SeqHandler? handler = null) =>
        new(options, new HttpClient(handler ?? new SeqHandler()), NullLogger<FeishuExternalAuthProvider>.Instance);

    [Fact]
    public async Task Code_DisplayName_and_BuildAuthorizeUrlAsync_default_and_custom_lark()
    {
        var blankDisplay = CreateProvider(DefaultOptions(o => o.DisplayName = "   "));
        Assert.Equal("feishu", blankDisplay.Code);
        Assert.Equal("飞书", blankDisplay.DisplayName);

        var urlDefault = await blankDisplay.BuildAuthorizeUrlAsync(
            new ExternalAuthorizeRequest(
                State: "st-1",
                Nonce: "nonce",
                CodeChallenge: "ch",
                RedirectUri: "https://app.example/api/v1/auth/external/feishu/callback"));
        Assert.StartsWith("https://accounts.feishu.cn/open-apis/authen/v1/authorize?", urlDefault, StringComparison.Ordinal);
        Assert.Contains("client_id=cli_test_app", urlDefault, StringComparison.Ordinal);
        Assert.Contains("redirect_uri=https%3A%2F%2Fapp.example%2Fapi%2Fv1%2Fauth%2Fexternal%2Ffeishu%2Fcallback", urlDefault, StringComparison.Ordinal);
        Assert.Contains("response_type=code", urlDefault, StringComparison.Ordinal);
        Assert.Contains("state=st-1", urlDefault, StringComparison.Ordinal);
        Assert.DoesNotContain("scope=", urlDefault, StringComparison.Ordinal);
        Assert.DoesNotContain("sec_test_value", urlDefault, StringComparison.Ordinal);

        var lark = CreateProvider(DefaultOptions(o =>
        {
            o.DisplayName = " Lark ";
            o.Scope = " contact:user.base:readonly offline_access ";
            o.AuthorizeEndpoint = "https://accounts.larksuite.com/open-apis/authen/v1/authorize";
        }));
        Assert.Equal("Lark", lark.DisplayName);
        var urlLark = await lark.BuildAuthorizeUrlAsync(
            new ExternalAuthorizeRequest(
                State: "st-2",
                Nonce: "nonce",
                CodeChallenge: "ch",
                RedirectUri: "https://app.example/cb"));
        Assert.StartsWith("https://accounts.larksuite.com/open-apis/authen/v1/authorize?", urlLark, StringComparison.Ordinal);
        Assert.Contains("scope=contact%3Auser.base%3Areadonly%20offline_access", urlLark, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExchangeAsync_succeeds_and_prefers_union_id_with_full_profile()
    {
        var h = new SeqHandler();
        h.Enqueue(HttpStatusCode.OK, """{"code":0,"access_token":"u-token-1","token_type":"Bearer","expires_in":7200}""");
        h.Enqueue(HttpStatusCode.OK, """
            {
              "code": 0,
              "msg": "success",
              "data": {
                "union_id": "on_union_999",
                "open_id": "ou_open_111",
                "name": "张三",
                "en_name": "San Zhang",
                "email": "zhangsan@example.com",
                "enterprise_email": "san@corp.example.com",
                "mobile": "+8613800138000"
              }
            }
            """);

        var p = CreateProvider(DefaultOptions(), h);
        var identity = await p.ExchangeAsync(Ex("code-abc", "https://app.example/cb"));

        Assert.Equal("feishu", identity.Provider);
        Assert.Equal("on_union_999", identity.Subject);
        Assert.Equal("张三", identity.DisplayName);
        Assert.Equal("zhangsan@example.com", identity.Email);
        Assert.Equal("+8613800138000", identity.Phone);

        Assert.Equal(2, h.Requests.Count);
        Assert.Equal(HttpMethod.Post, h.Requests[0].Method);
        Assert.Equal("https://open.feishu.cn/open-apis/authen/v2/oauth/token", h.Requests[0].RequestUri!.ToString());
        Assert.DoesNotContain("sec_test_value", h.Requests[0].RequestUri!.Query, StringComparison.Ordinal);

        using var tokenBody = JsonDocument.Parse(h.Requests[0].Body!);
        Assert.Equal("authorization_code", tokenBody.RootElement.GetProperty("grant_type").GetString());
        Assert.Equal("cli_test_app", tokenBody.RootElement.GetProperty("client_id").GetString());
        Assert.Equal("sec_test_value", tokenBody.RootElement.GetProperty("client_secret").GetString());
        Assert.Equal("code-abc", tokenBody.RootElement.GetProperty("code").GetString());
        Assert.Equal("https://app.example/cb", tokenBody.RootElement.GetProperty("redirect_uri").GetString());

        Assert.Equal(HttpMethod.Get, h.Requests[1].Method);
        Assert.Equal("https://open.feishu.cn/open-apis/authen/v1/user_info", h.Requests[1].RequestUri!.ToString());
        Assert.Equal("Bearer u-token-1", h.Requests[1].Authorization);
    }

    [Fact]
    public async Task ExchangeAsync_supports_fallbacks_and_custom_lark_api_base()
    {
        var h = new SeqHandler();
        h.Enqueue(HttpStatusCode.OK, """{"access_token":" u-token-lark "}""");
        h.Enqueue(HttpStatusCode.OK, """
            {
              "code": 0,
              "data": {
                "union_id": "   ",
                "open_id": "ou_only_open",
                "name": "",
                "en_name": "Alex Chen",
                "email": null,
                "enterprise_email": "alex@lark.example.com"
              }
            }
            """);

        var p = CreateProvider(DefaultOptions(o => o.ApiBaseUrl = "https://open.larksuite.com/"), h);
        var identity = await p.ExchangeAsync(Ex());

        Assert.Equal("feishu", identity.Provider);
        Assert.Equal("ou_only_open", identity.Subject);
        Assert.Equal("Alex Chen", identity.DisplayName);
        Assert.Equal("alex@lark.example.com", identity.Email);
        Assert.Null(identity.Phone);

        Assert.Equal("https://open.larksuite.com/open-apis/authen/v2/oauth/token", h.Requests[0].RequestUri!.ToString());
        Assert.Equal("https://open.larksuite.com/open-apis/authen/v1/user_info", h.Requests[1].RequestUri!.ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, """{"error":"bad_gateway"}""", HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.OK, """{"code":20003,"error_description":"invalid code"}""", HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.OK, """{"error":"invalid_client","error_description":"bad secret"}""", HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.OK, """{"code":0,"access_token":"  "}""", HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.OK, """not-json""", HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.OK, """{"code":0,"access_token":"tok"}""", HttpStatusCode.Unauthorized, """{"code":99991663}""")]
    [InlineData(HttpStatusCode.OK, """{"code":0,"access_token":"tok"}""", HttpStatusCode.OK, """{"code":99991668,"msg":"invalid token"}""")]
    [InlineData(HttpStatusCode.OK, """{"code":0,"access_token":"tok"}""", HttpStatusCode.OK, """{"code":0,"data":null}""")]
    [InlineData(HttpStatusCode.OK, """{"code":0,"access_token":"tok"}""", HttpStatusCode.OK, """{"code":0,"data":{"name":"no-id"}}""")]
    [InlineData(HttpStatusCode.OK, """{"code":0,"access_token":"tok"}""", HttpStatusCode.OK, """{"code":0,"data":{"union_id":123,"open_id":{}}}""")]
    public async Task ExchangeAsync_maps_vendor_http_and_payload_failures_to_OAuthExchangeFailed(
        HttpStatusCode tokenStatus,
        string tokenJson,
        HttpStatusCode userStatus,
        string userJson)
    {
        var h = new SeqHandler();
        h.Enqueue(tokenStatus, tokenJson);
        h.Enqueue(userStatus, userJson);
        var p = CreateProvider(DefaultOptions(), h);

        var ex = await Assert.ThrowsAsync<AdminException>(() => p.ExchangeAsync(Ex()));
        Assert.Equal(ErrorCode.OAuthExchangeFailed, ex.Code);
    }

    [Fact]
    public async Task ExchangeAsync_maps_network_and_timeout_to_OAuthExchangeFailed_and_propagates_caller_cancel()
    {
        var netHandler = new SeqHandler();
        netHandler.EnqueueThrow(new HttpRequestException("connection reset"));
        var exNet = await Assert.ThrowsAsync<AdminException>(() => CreateProvider(DefaultOptions(), netHandler).ExchangeAsync(Ex()));
        Assert.Equal(ErrorCode.OAuthExchangeFailed, exNet.Code);

        var timeoutHandler = new SeqHandler();
        timeoutHandler.EnqueueThrow(new TaskCanceledException("http timeout"));
        var exTimeout = await Assert.ThrowsAsync<AdminException>(() => CreateProvider(DefaultOptions(), timeoutHandler).ExchangeAsync(Ex()));
        Assert.Equal(ErrorCode.OAuthExchangeFailed, exTimeout.Code);

        var cancelHandler = new SeqHandler();
        cancelHandler.EnqueueOnCancel();
        using var cts = new CancellationTokenSource();
        var task = CreateProvider(DefaultOptions(), cancelHandler).ExchangeAsync(Ex(), cts.Token);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }

    [Theory]
    [InlineData("", "sec", "https://accounts.feishu.cn/open-apis/authen/v1/authorize", "https://open.feishu.cn")]
    [InlineData("cli_id", "", "https://accounts.feishu.cn/open-apis/authen/v1/authorize", "https://open.feishu.cn")]
    [InlineData("cli_id", "sec", "/relative/auth", "https://open.feishu.cn")]
    [InlineData("cli_id", "sec", "javascript:alert(1)", "https://open.feishu.cn")]
    [InlineData("cli_id", "sec", "https://accounts.feishu.cn/authorize?foo=1", "https://open.feishu.cn")]
    [InlineData("cli_id", "sec", "https://accounts.feishu.cn/open-apis/authen/v1/authorize", "https://open.feishu.cn?x=1")]
    [InlineData("cli_id", "sec", "https://accounts.feishu.cn/open-apis/authen/v1/authorize", "ftp://open.feishu.cn")]
    public void Options_validation_rejects_missing_credentials_or_invalid_endpoints(
        string appId,
        string appSecret,
        string authorizeEndpoint,
        string apiBaseUrl)
    {
        var opts = new FeishuAuthOptions
        {
            AppId = appId,
            AppSecret = appSecret,
            AuthorizeEndpoint = authorizeEndpoint,
            ApiBaseUrl = apiBaseUrl,
        };
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddTenonAdminFeishuAuth(opts));
    }

    [Fact]
    public void Setup_registers_conditionally_and_coexists_with_other_providers()
    {
        var emptyCfg = new ConfigurationBuilder().Build();
        var emptyServices = new ServiceCollection();
        emptyServices.AddTenonAdminFeishuAuth(emptyCfg);
        using (var sp = emptyServices.BuildServiceProvider())
        {
            Assert.Empty(sp.GetServices<IExternalAuthProvider>());
        }

        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TenonAdmin:ExternalAuth:Feishu:AppId"] = "cli_1",
                ["TenonAdmin:ExternalAuth:Feishu:AppSecret"] = "sec_1",
                ["TenonAdmin:ExternalAuth:Feishu:DisplayName"] = "飞书企业",
                ["TenonAdmin:ExternalAuth:GitHub:ClientId"] = "gh_1",
                ["TenonAdmin:ExternalAuth:GitHub:ClientSecret"] = "gh_sec",
                ["TenonAdmin:ExternalAuth:DingTalk:AppKey"] = "dt_1",
                ["TenonAdmin:ExternalAuth:DingTalk:AppSecret"] = "dt_sec",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTenonAdminFeishuAuth(cfg);
        services.AddTenonAdminFeishuAuth(cfg); // 幂等重复调用不重复注册同实现
        services.AddTenonAdminGitHubAuth(cfg);
        services.AddTenonAdminDingTalkAuth(cfg);

        using var provider = services.BuildServiceProvider();
        var providers = provider.GetServices<IExternalAuthProvider>().ToList();

        Assert.Equal(3, providers.Count);
        var feishu = Assert.Single(providers, p => p.Code == "feishu");
        Assert.IsType<FeishuExternalAuthProvider>(feishu);
        Assert.Equal("飞书企业", feishu.DisplayName);
        Assert.Contains(providers, p => p.Code == "github");
        Assert.Contains(providers, p => p.Code == "dingtalk");
    }
}
