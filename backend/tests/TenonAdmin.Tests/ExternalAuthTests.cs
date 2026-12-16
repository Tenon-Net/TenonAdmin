using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using SqlSugar;
using TenonAdmin.AspNetCore;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Tests;

/// <summary>
/// 外部登录 / SSO(批次 D)行为锁。用一个假 <see cref="IExternalAuthProvider"/> 顶替真 IdP(不依赖网络),
/// 覆核心分支:未绑定默认拒绝(Q1)、开启自动开户则建号+绑定、已绑定则复用会话、未知 provider 拒、绑定唯一。
/// </summary>
public class ExternalAuthTests
{
    // 假 provider:ExchangeAsync 直接回一个已知外部身份;Code = 该身份的 provider 码。
    // 授权 URL 回声 state,便于 HTTP 级 authorize→callback 测试从 Location 取回。
    private sealed class FakeExternalAuthProvider(ExternalIdentity identity) : IExternalAuthProvider
    {
        public string Code => identity.Provider;
        public string DisplayName => "Fake";
        public string? Icon => null;
        public Task<string> BuildAuthorizeUrlAsync(ExternalAuthorizeRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult($"https://idp.test/authorize?state={Uri.EscapeDataString(request.State)}");
        public Task<ExternalIdentity> ExchangeAsync(ExternalExchangeRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(identity);
    }

    // 把 state 回声进授权 URL,好让 HTTP 级测试从 302 Location 取回 state 再打回调;身份恒未绑定(→ 40016)。
    private sealed class StateEchoProvider : IExternalAuthProvider
    {
        public string Code => "echo";
        public string DisplayName => "Echo";
        public string? Icon => null;
        public Task<string> BuildAuthorizeUrlAsync(ExternalAuthorizeRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult($"https://idp.test/authorize?state={Uri.EscapeDataString(request.State)}");
        public Task<ExternalIdentity> ExchangeAsync(ExternalExchangeRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new ExternalIdentity("echo", "sub-echo"));
    }

    private sealed class CancellationCapturingProvider(
        ExternalIdentity identity,
        Action<CancellationToken> capture) : IExternalAuthProvider
    {
        public string Code => identity.Provider;
        public string DisplayName => "Cancellation capture";
        public string? Icon => null;
        public Task<string> BuildAuthorizeUrlAsync(ExternalAuthorizeRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult("https://idp.test/authorize");
        public Task<ExternalIdentity> ExchangeAsync(ExternalExchangeRequest request, CancellationToken cancellationToken = default)
        {
            capture(cancellationToken);
            return Task.FromResult(identity);
        }
    }

    private static AdminAppFactory Factory(ExternalIdentity identity) => new()
    {
        Overrides = s => s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(identity)),
    };

    private static ExternalLoginInput Input(string providerCode) => new()
    {
        ProviderCode = providerCode,
        Code = "auth-code",
        CodeVerifier = "verifier",
        Nonce = "nonce",
        RedirectUri = "https://app/cb",
    };

    private static async Task<SysUser> InsertUserAsync(IServiceProvider sp, string account)
    {
        var user = new SysUser { Account = account, Password = sp.GetRequiredService<IPasswordHasher>().Hash("x"), Name = account, Enabled = true };
        await sp.GetRequiredService<IRepository<SysUser>>().InsertAsync(user);
        return user;
    }

    [Fact]
    public async Task Unbound_external_login_is_rejected_by_default()
    {
        var identity = new ExternalIdentity("test", "sub-reject", "U", "u@example.com");
        using var f = Factory(identity);
        using var scope = f.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<IAuthService>();

        var ex = await Assert.ThrowsAsync<AdminException>(() => auth.LoginByExternalAsync(Input("test")));
        Assert.Equal(ErrorCode.OAuthAccountNotBound, ex.Code);   // Q1 安全默认:未绑定 = 拒绝
    }

    [Fact]
    public async Task Unbound_external_login_provisions_when_configured()
    {
        var identity = new ExternalIdentity("prov", "sub-prov", "Prov User", "prov@example.com");
        using var f = Factory(identity);
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;

        // 打开该 provider 的自动开户(运营配置走 sys_config)
        await sp.GetRequiredService<IConfigService>().AddAsync(new ConfigInput
        {
            ConfigKey = "sys.externalauth.prov.provisioning",
            ConfigValue = "provision",
            Name = "外部登录-prov-未绑定策略",
        });

        var output = await sp.GetRequiredService<IAuthService>().LoginByExternalAsync(Input("prov"));
        Assert.False(string.IsNullOrEmpty(output.AccessToken));

        // 建了绑定行,也建了本地用户(免改密、账号由外部身份派生)
        var binding = await sp.GetRequiredService<ISysUserExternalService>().FindByExternalAsync("prov", "sub-prov");
        Assert.NotNull(binding);
        Assert.Equal(output.UserId, binding!.UserId);
        var user = await sp.GetRequiredService<IRepository<SysUser>>().GetByIdAsync(binding.UserId);
        Assert.NotNull(user);
        Assert.False(user!.MustChangePassword);
        Assert.StartsWith("prov_", user.Account);
    }

    [Fact]
    public async Task Bound_external_login_reuses_the_bound_user()
    {
        var identity = new ExternalIdentity("test", "sub-bound");
        using var f = Factory(identity);
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;

        var user = await InsertUserAsync(sp, "bound-user");
        await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identity);

        var output = await sp.GetRequiredService<IAuthService>().LoginByExternalAsync(Input("test"));
        Assert.Equal(user.Id, output.UserId);   // 复用已绑账号,不新建
    }

    [Fact]
    public async Task Unbind_then_external_login_is_rejected()
    {
        // 解绑后同一外部身份不得再直接 SSO 进系统(须 pending-link / 再绑)
        var identity = new ExternalIdentity("test", "sub-unbind");
        using var f = Factory(identity);
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var ext = sp.GetRequiredService<ISysUserExternalService>();
        var auth = sp.GetRequiredService<IAuthService>();

        var user = await InsertUserAsync(sp, "unbind-user");
        await ext.BindAsync(user.Id, identity);
        Assert.NotNull(await ext.FindByExternalAsync("test", "sub-unbind"));

        await ext.UnbindAsync(user.Id, "test");
        Assert.Null(await ext.FindByExternalAsync("test", "sub-unbind"));

        var ex = await Assert.ThrowsAsync<AdminException>(() => auth.LoginByExternalAsync(Input("test")));
        Assert.Equal(ErrorCode.OAuthAccountNotBound, ex.Code);
    }

    [Fact]
    public async Task Unbind_then_http_callback_issues_pending_link_not_ticket()
    {
        var identity = new ExternalIdentity("test", "sub-http-un");
        using var f = Factory(identity);
        var client = f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

        // 先绑再解
        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var user = await InsertUserAsync(sp, "http-un");
            var ext = sp.GetRequiredService<ISysUserExternalService>();
            await ext.BindAsync(user.Id, identity);
            await ext.UnbindAsync(user.Id, "test");
        }

        var authz = await client.GetAsync("/api/v1/auth/external/test/authorize");
        var query = new Uri(authz.Headers.Location!.ToString()).Query.TrimStart('?');
        var state = Uri.UnescapeDataString(query.Split('&').First(p => p.StartsWith("state="))["state=".Length..]);
        var binder = authz.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("tn_oauth_state=")).Split(';')[0];

        var cbReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/auth/external/test/callback?code=c&state={Uri.EscapeDataString(state)}");
        cbReq.Headers.Add("Cookie", binder);
        var cb = await client.SendAsync(cbReq);
        var loc = cb.Headers.Location!.ToString();
        Assert.Contains("pendingLink=", loc);
        Assert.DoesNotContain("ticket=", loc);
    }

    [Fact]
    public async Task Deleting_a_user_frees_its_external_binding()
    {
        var identity = new ExternalIdentity("test", "sub-del");
        using var f = Factory(identity);
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var ext = sp.GetRequiredService<ISysUserExternalService>();

        var user = await InsertUserAsync(sp, "to-delete");
        await ext.BindAsync(user.Id, identity);
        Assert.NotNull(await ext.FindByExternalAsync("test", "sub-del"));

        await sp.GetRequiredService<IUserService>().DeleteAsync(user.Id);

        // QA23:软删保留外部绑定;唯一位仍被占用,不能直接重绑
        Assert.NotNull(await ext.FindByExternalAsync("test", "sub-del"));
        var other = await InsertUserAsync(sp, "rebinder");
        await Assert.ThrowsAsync<AdminException>(() => ext.BindAsync(other.Id, identity));

        // 回收站硬删路径会 UnbindAll → 释放 (Provider,Subject) 唯一位后可重绑
        await ext.UnbindAllAsync(user.Id);
        Assert.Null(await ext.FindByExternalAsync("test", "sub-del"));
        await ext.BindAsync(other.Id, identity);
        Assert.Equal(other.Id, (await ext.FindByExternalAsync("test", "sub-del"))!.UserId);
    }

    [Fact]
    public async Task Unknown_provider_is_rejected()
    {
        var identity = new ExternalIdentity("test", "x");
        using var f = Factory(identity);
        using var scope = f.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<IAuthService>();

        var ex = await Assert.ThrowsAsync<AdminException>(() => auth.LoginByExternalAsync(Input("does-not-exist")));
        Assert.Equal(ErrorCode.OAuthProviderDisabled, ex.Code);
    }

    [Fact]
    public async Task External_login_propagates_cancellation_token_to_provider()
    {
        var identity = new ExternalIdentity("cancel", "sub-cancel");
        var observed = CancellationToken.None;
        using var f = new AdminAppFactory
        {
            Overrides = s => s.AddSingleton<IExternalAuthProvider>(
                new CancellationCapturingProvider(identity, token => observed = token)),
        };
        using var scope = f.Services.CreateScope();
        using var cts = new CancellationTokenSource();

        var ex = await Assert.ThrowsAsync<AdminException>(() =>
            scope.ServiceProvider.GetRequiredService<IAuthService>()
                .LoginByExternalAsync(Input("cancel"), cts.Token));

        Assert.Equal(ErrorCode.OAuthAccountNotBound, ex.Code);
        Assert.Equal(cts.Token, observed);
    }

    [Fact]
    public async Task Public_providers_omits_disabled_while_admin_list_includes_it()
    {
        var identity = new ExternalIdentity("test", "sub-en");
        using var f = Factory(identity);
        var anon = f.CreateClient();
        var admin = f.CreateClient();
        var token = await admin.LoginToken("superAdmin", "Test@123456");
        admin.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        // 默认启用 → 公开列表含 test
        var pubOn = await (await anon.GetAsync("/api/v1/auth/external/providers")).ReadEnvelope();
        Assert.Equal(0, pubOn.GetProperty("code").GetInt32());
        Assert.Contains(pubOn.GetProperty("data").EnumerateArray(), p => p.GetProperty("code").GetString() == "test");

        var allOn = await (await admin.GetAsync("/api/v1/auth/external/providers/all")).ReadEnvelope();
        Assert.Equal(0, allOn.GetProperty("code").GetInt32());
        Assert.Contains(allOn.GetProperty("data").EnumerateArray(),
            p => p.GetProperty("code").GetString() == "test" && p.GetProperty("enabled").GetBoolean());

        // 运营关闭(SaveValues 可对 externalauth 键自动建行)
        using (var scope = f.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IConfigService>().SaveValuesAsync(
            [
                new ConfigBatchItem { ConfigKey = "sys.externalauth.test.enabled", ConfigValue = "false" },
            ]);
        }

        var pubOff = await (await anon.GetAsync("/api/v1/auth/external/providers")).ReadEnvelope();
        Assert.DoesNotContain(pubOff.GetProperty("data").EnumerateArray(),
            p => p.GetProperty("code").GetString() == "test");

        var allOff = await (await admin.GetAsync("/api/v1/auth/external/providers/all")).ReadEnvelope();
        var row = Assert.Single(allOff.GetProperty("data").EnumerateArray(),
            p => p.GetProperty("code").GetString() == "test");
        Assert.False(row.GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task Concurrent_SaveValues_first_write_of_externalauth_key_does_not_throw()
    {
        // 两路同时首配同一 sys.externalauth.* 键:不得因唯一索引 500;最终值可读。
        using var f = new AdminAppFactory();
        using var scope = f.Services.CreateScope();
        var cfg = scope.ServiceProvider.GetRequiredService<IConfigService>();
        var key = $"sys.externalauth.race-{Guid.NewGuid():N}.enabled";

        var t1 = cfg.SaveValuesAsync([new ConfigBatchItem { ConfigKey = key, ConfigValue = "true" }]);
        var t2 = cfg.SaveValuesAsync([new ConfigBatchItem { ConfigKey = key, ConfigValue = "false" }]);
        await Task.WhenAll(t1, t2);

        var v = await cfg.GetValueByKeyAsync(key);
        Assert.True(v is "true" or "false");
    }

    [Fact]
    public void LooksLikeUniqueKeyViolation_detects_common_messages()
    {
        Assert.True(ConfigService.LooksLikeUniqueKeyViolation(new Exception("UNIQUE constraint failed: sys_config.ConfigKey")));
        Assert.True(ConfigService.LooksLikeUniqueKeyViolation(new Exception("Duplicate entry 'x' for key 'PRIMARY'")));
        Assert.False(ConfigService.LooksLikeUniqueKeyViolation(new Exception("timeout waiting for lock")));
    }

    [Fact]
    public async Task Login_callback_requires_the_state_cookie_from_the_initiating_browser()
    {
        // HandleCookies=false:客户端不自动存/发 cookie,由测试精确控制"带不带 binder"(否则 authorize 的 Set-Cookie 会被自动回传)
        using var f = new AdminAppFactory { Overrides = s => s.AddSingleton<IExternalAuthProvider>(new StateEchoProvider()) };
        var client = f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

        // 发起 authorize → 取回 (state, binder cookie 名值对)
        async Task<(string State, string Cookie)> StartAsync()
        {
            var resp = await client.GetAsync("/api/v1/auth/external/echo/authorize");
            Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);
            var query = new Uri(resp.Headers.Location!.ToString()).Query.TrimStart('?');
            var state = Uri.UnescapeDataString(query.Split('&').First(p => p.StartsWith("state=")).Substring("state=".Length));
            var cookie = resp.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("tn_oauth_state=")).Split(';')[0];
            return (state, cookie);
        }

        // 1) 无 binder cookie 回调 → 拒(40014 OAuthStateInvalid):正是他人拼接 (code,state) 诱导登录的场景
        var (state1, _) = await StartAsync();
        var noCookie = await client.GetAsync($"/api/v1/auth/external/echo/callback?code=c&state={state1}");
        Assert.Contains($"error={(int)ErrorCode.OAuthStateInvalid}", noCookie.Headers.Location!.ToString());

        // 2) 带发起浏览器的 binder cookie 回调 → 过 CSRF 门,未绑定 reject 走 pending-link(现场绑定)而非死 40016
        var (state2, cookie2) = await StartAsync();
        var req = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/auth/external/echo/callback?code=c&state={state2}");
        req.Headers.Add("Cookie", cookie2);
        var withCookie = await client.SendAsync(req);
        var loc2 = withCookie.Headers.Location!.ToString();
        Assert.Contains("pendingLink=", loc2);
        Assert.Contains("provider=echo", loc2);
        Assert.DoesNotContain($"error={(int)ErrorCode.OAuthAccountNotBound}", loc2);
    }

    [Fact]
    public async Task Unbound_login_callback_pending_link_can_be_claimed_after_password_login()
    {
        var identity = new ExternalIdentity("test", "sub-pending", "Pending User");
        using var f = Factory(identity);
        var client = f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

        // 1) 未绑定 SSO → pendingLink + tn_oauth_pending binder cookie
        var authz = await client.GetAsync("/api/v1/auth/external/test/authorize");
        Assert.Equal(HttpStatusCode.Redirect, authz.StatusCode);
        var query = new Uri(authz.Headers.Location!.ToString()).Query.TrimStart('?');
        var state = Uri.UnescapeDataString(query.Split('&').First(p => p.StartsWith("state="))["state=".Length..]);
        var binderCookie = authz.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("tn_oauth_state=")).Split(';')[0];

        var cbReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/auth/external/test/callback?code=c&state={Uri.EscapeDataString(state)}");
        cbReq.Headers.Add("Cookie", binderCookie);
        var cb = await client.SendAsync(cbReq);
        var loc = cb.Headers.Location!.ToString();
        Assert.Contains("pendingLink=", loc);
        Assert.Contains("displayName=", loc); // 确认框展示用
        var pending = Uri.UnescapeDataString(
            new Uri(loc.Contains("://") ? loc : "http://x" + (loc.StartsWith('/') ? loc : "/" + loc))
                .Query.TrimStart('?')
                .Split('&')
                .First(p => p.StartsWith("pendingLink="))["pendingLink=".Length..]);
        var pendingCookie = cb.Headers.GetValues("Set-Cookie")
            .First(c => c.StartsWith("tn_oauth_pending=")).Split(';')[0];

        // 2) 无 binder cookie → 40014,且不消费票据(合法浏览器仍可再 claim)
        var token = await client.LoginToken("superAdmin", "Test@123456");
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        var claimBodyJson = System.Text.Json.JsonSerializer.Serialize(new { pendingLink = pending });
        var noCookieClaim = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/external/pending-link/claim")
        {
            Content = new StringContent(claimBodyJson, System.Text.Encoding.UTF8, "application/json"),
        };
        var noCookieResp = await client.SendAsync(noCookieClaim);
        var noCookieEnv = await noCookieResp.ReadEnvelope();
        Assert.Equal((int)ErrorCode.OAuthStateInvalid, noCookieEnv.GetProperty("code").GetInt32());

        // 3) 带正确 binder → 绑定成功
        var okClaim = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/external/pending-link/claim")
        {
            Content = new StringContent(claimBodyJson, System.Text.Encoding.UTF8, "application/json"),
        };
        okClaim.Headers.Add("Cookie", pendingCookie);
        var claimResp = await client.SendAsync(okClaim);
        var claimEnv = await claimResp.ReadEnvelope();
        Assert.Equal(0, claimEnv.GetProperty("code").GetInt32());
        Assert.True(claimEnv.GetProperty("data").GetBoolean());

        using (var scope = f.Services.CreateScope())
        {
            var binding = await scope.ServiceProvider.GetRequiredService<ISysUserExternalService>()
                .FindByExternalAsync("test", "sub-pending");
            Assert.NotNull(binding);
        }

        // 4) 票据单次消费:再 claim 失败 40014
        var claim2 = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/external/pending-link/claim")
        {
            Content = new StringContent(claimBodyJson, System.Text.Encoding.UTF8, "application/json"),
        };
        claim2.Headers.Add("Cookie", pendingCookie);
        var claim2Resp = await client.SendAsync(claim2);
        var claim2Env = await claim2Resp.ReadEnvelope();
        Assert.Equal((int)ErrorCode.OAuthStateInvalid, claim2Env.GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Claim_pending_link_without_binder_cookie_is_rejected()
    {
        var identity = new ExternalIdentity("test", "sub-nobinder");
        using var f = Factory(identity);
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;

        var pending = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var binder = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        await sp.GetRequiredService<ICacheProvider>().SetAsync(
            CacheKeys.OAuthPendingLink(pending),
            new ExternalPendingLinkPayload
            {
                Provider = identity.Provider,
                Subject = identity.Subject,
                DisplayName = "x",
                Binder = binder,
            },
            TimeSpan.FromMinutes(15));

        var client = f.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var token = await client.LoginToken("superAdmin", "Test@123456");
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        var claimResp = await client.PostAsync("/api/v1/auth/external/pending-link/claim", new StringContent(
            System.Text.Json.JsonSerializer.Serialize(new { pendingLink = pending }),
            System.Text.Encoding.UTF8,
            "application/json"));
        var env = await claimResp.ReadEnvelope();
        Assert.Equal((int)ErrorCode.OAuthStateInvalid, env.GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Claim_pending_link_conflicts_when_already_bound_to_other_user()
    {
        var identity = new ExternalIdentity("test", "sub-taken");
        using var f = Factory(identity);
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var other = await InsertUserAsync(sp, "owner");
        await sp.GetRequiredService<ISysUserExternalService>().BindAsync(other.Id, identity);

        // 手工塞一条 pending(含 binder);claim 带正确 cookie 仍因已被他人绑定 → 40017
        var pending = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var binder = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        await sp.GetRequiredService<ICacheProvider>().SetAsync(
            CacheKeys.OAuthPendingLink(pending),
            new ExternalPendingLinkPayload
            {
                Provider = identity.Provider,
                Subject = identity.Subject,
                DisplayName = identity.DisplayName,
                Binder = binder,
            },
            TimeSpan.FromMinutes(15));

        var client = f.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var token = await client.LoginToken("superAdmin", "Test@123456");
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        var claimReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/external/pending-link/claim")
        {
            Content = new StringContent(
                System.Text.Json.JsonSerializer.Serialize(new { pendingLink = pending }),
                System.Text.Encoding.UTF8,
                "application/json"),
        };
        claimReq.Headers.Add("Cookie", $"tn_oauth_pending={binder}");
        var claimResp = await client.SendAsync(claimReq);
        var env = await claimResp.ReadEnvelope();
        Assert.Equal((int)ErrorCode.OAuthAlreadyBound, env.GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Binding_same_external_identity_to_two_users_conflicts()
    {
        var identity = new ExternalIdentity("test", "sub-shared");
        using var f = Factory(identity);
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var svc = sp.GetRequiredService<ISysUserExternalService>();

        var a = await InsertUserAsync(sp, "user-a");
        var b = await InsertUserAsync(sp, "user-b");
        await svc.BindAsync(a.Id, identity);                       // 首绑成功
        await svc.BindAsync(a.Id, identity);                       // 幂等:重复绑到本人无副作用

        var ex = await Assert.ThrowsAsync<AdminException>(() => svc.BindAsync(b.Id, identity));
        Assert.Equal(ErrorCode.OAuthAlreadyBound, ex.Code);        // 该外部身份已归他人
    }

    /// <summary>
    /// 测试宿主:策略层 IsLevel3=true,但跳过启动 Redis 预检闸门(与 MfaEnrollmentTests 同款)。
    /// </summary>
    private static AdminAppFactory Level3MfaFactory(IExternalAuthProvider provider) => new()
    {
        Settings = new Dictionary<string, string?>
        {
            ["TenonAdmin:Security:DataProtection:Key"] =
                Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["TenonAdmin:Security:DataProtection:KeyVersion"] = "1",
        },
        Overrides = s =>
        {
            s.AddSingleton(provider);
            s.Replace(ServiceDescriptor.Singleton<ISecurityProfileAccessor, Level3ProfileStub>());
            foreach (var d in s.ToList())
            {
                if (d.ServiceType != typeof(IHostedService)) continue;
                var name = d.ImplementationType?.Name
                           ?? d.ImplementationInstance?.GetType().Name
                           ?? "";
                if (name.Contains("SecurityStartupDiagnostic", StringComparison.Ordinal))
                    s.Remove(d);
            }
        },
    };

    /// <summary>Level3 强制 MFA:外部登录已绑用户须 TOTP;未绑定 → TotpNotBound,不可直接出票。</summary>
    [Fact]
    public async Task Level3_external_login_unbound_force_totp_is_rejected()
    {
        var identity = new ExternalIdentity("sso-mfa", "sub-force");
        using var f = Level3MfaFactory(new FakeExternalAuthProvider(identity));
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var users = sp.GetRequiredService<IRepository<SysUser>>();
        var user = await InsertUserAsync(sp, "sso-force-user");
        user.ForceTotp = true;
        user.TotpEnabled = false;
        await users.UpdateAsync(user);
        await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identity);

        var ex = await Assert.ThrowsAsync<AdminException>(() =>
            sp.GetRequiredService<IAuthService>().LoginByExternalAsync(Input("sso-mfa")));
        Assert.Equal(ErrorCode.TotpNotBound, ex.Code);
    }

    /// <summary>Level3:外部登录已绑且已启用 TOTP → 40018 信令 + challengeId(供回调页完成流)。</summary>
    [Fact]
    public async Task Level3_external_login_totp_required_carries_challenge_id()
    {
        var identity = new ExternalIdentity("sso-totp", "sub-totp");
        using var f = Level3MfaFactory(new FakeExternalAuthProvider(identity));
        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var users = sp.GetRequiredService<IRepository<SysUser>>();
        var totp = sp.GetRequiredService<ITotpService>();
        var protector = sp.GetRequiredService<ISecretProtector>();

        var user = await InsertUserAsync(sp, "sso-totp-user");
        user.ForceTotp = true;
        user.TotpEnabled = true;
        var seed = totp.GenerateSeed();
        user.TotpSeedProtected = protector.Protect(seed);
        user.TotpBoundAt = DateTime.Now;
        await users.UpdateAsync(user);
        await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identity);

        var ex = await Assert.ThrowsAsync<AdminException>(() =>
            sp.GetRequiredService<IAuthService>().LoginByExternalAsync(Input("sso-totp")));
        Assert.Equal(ErrorCode.TotpRequired, ex.Code);
        Assert.NotNull(ex.Args);
        Assert.True(ex.Args!.ContainsKey("challengeId"));
        Assert.False(string.IsNullOrEmpty(ex.Args["challengeId"]?.ToString()));

        // 凭挑战 + 正确码可完成登录(与密码路径同一完成端点)
        var login = await sp.GetRequiredService<IAuthService>().LoginByTotpChallengeAsync(new TotpChallengeLoginInput
        {
            ChallengeId = ex.Args["challengeId"]!.ToString()!,
            Code = totp.ComputeCode(seed),
        });
        Assert.Equal(user.Id, login.UserId);
        Assert.False(string.IsNullOrEmpty(login.AccessToken));
    }

    private sealed class Level3ProfileStub : ISecurityProfileAccessor
    {
        public SecurityProfile Profile => SecurityProfile.Level3;
        public bool IsLevel3 => true;
        public bool IsProductionWithoutLevel3 => false;
    }

    private static async Task<string> IssueTicketViaHttpCallbackAsync(HttpClient client, string provider)
    {
        var authz = await client.GetAsync($"/api/v1/auth/external/{provider}/authorize");
        Assert.Equal(HttpStatusCode.Redirect, authz.StatusCode);
        var query = new Uri(authz.Headers.Location!.ToString()).Query.TrimStart('?');
        var state = Uri.UnescapeDataString(query.Split('&').First(p => p.StartsWith("state="))["state=".Length..]);
        var binder = authz.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("tn_oauth_state=")).Split(';')[0];

        var cbReq = new HttpRequestMessage(HttpMethod.Get,
            $"/api/v1/auth/external/{provider}/callback?code=c&state={Uri.EscapeDataString(state)}");
        cbReq.Headers.Add("Cookie", binder);
        var cb = await client.SendAsync(cbReq);
        Assert.Equal(HttpStatusCode.Redirect, cb.StatusCode);
        var loc = cb.Headers.Location!.ToString();
        var q = new Uri(loc.Contains("://") ? loc : "http://x" + (loc.StartsWith('/') ? loc : "/" + loc)).Query.TrimStart('?');
        var ticketPart = q.Split('&').FirstOrDefault(p => p.StartsWith("ticket="));
        Assert.NotNull(ticketPart);
        return Uri.UnescapeDataString(ticketPart!["ticket=".Length..]);
    }

    private static void AssertNoAuthCookiesIssued(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var cookies)) return;
        Assert.DoesNotContain(cookies, c =>
            c.StartsWith(AuthCookieNames.RefreshToken + "=", StringComparison.OrdinalIgnoreCase)
            || c.StartsWith(AuthCookieNames.Csrf + "=", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Ticket_exchange_succeeds_once_and_rejects_replay_and_blank()
    {
        var identity = new ExternalIdentity("test", "sub-ex-ok");
        using var f = Factory(identity);
        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var user = await InsertUserAsync(sp, "ex-ok-user");
            await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identity);
        }

        var client = f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        var ticket = await IssueTicketViaHttpCallbackAsync(client, "test");

        // 首次兑换成功并拿到访问令牌
        var resp1 = await client.PostJson("/api/v1/auth/external/exchange", new { ticket });
        var env1 = await resp1.ReadEnvelope();
        Assert.Equal(0, env1.GetProperty("code").GetInt32());
        Assert.False(string.IsNullOrEmpty(env1.GetProperty("data").GetProperty("accessToken").GetString()));

        // 二次重放同一票据 → 40014 且无 cookie 签发
        var resp2 = await client.PostJson("/api/v1/auth/external/exchange", new { ticket });
        var env2 = await resp2.ReadEnvelope();
        Assert.Equal((int)ErrorCode.OAuthStateInvalid, env2.GetProperty("code").GetInt32());
        AssertNoAuthCookiesIssued(resp2);

        // 空白票据 → 40014
        var respBlank = await client.PostJson("/api/v1/auth/external/exchange", new { ticket = "   " });
        var envBlank = await respBlank.ReadEnvelope();
        Assert.Equal((int)ErrorCode.OAuthStateInvalid, envBlank.GetProperty("code").GetInt32());
        AssertNoAuthCookiesIssued(respBlank);
    }

    [Fact]
    public async Task Ticket_exchange_is_rejected_when_provider_disabled_after_ticket_issued()
    {
        var identity = new ExternalIdentity("test", "sub-prov-off");
        using var f = new AdminAppFactory
        {
            Settings = new Dictionary<string, string?>
            {
                ["TenonAdmin:Security:Session:CookieMode"] = "true",
            },
            Overrides = s => s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(identity)),
        };

        long userId;
        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var user = await InsertUserAsync(sp, "prov-off-user");
            userId = user.Id;
            await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identity);
        }

        var client = f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        var ticket = await IssueTicketViaHttpCallbackAsync(client, "test");

        // 票据有效期内动态关闭 provider
        string sessionId;
        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<ISqlSugarClient>();
            sessionId = (await db.Queryable<SysSession>().Where(s => s.UserId == userId).FirstAsync()).SessionId;
            await sp.GetRequiredService<IConfigService>().SaveValuesAsync(
            [
                new ConfigBatchItem { ConfigKey = "sys.externalauth.test.enabled", ConfigValue = "false" },
            ]);
        }

        var resp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket });
        var env = await resp.ReadEnvelope();
        Assert.Equal((int)ErrorCode.OAuthProviderDisabled, env.GetProperty("code").GetInt32());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, env.GetProperty("data").ValueKind);
        AssertNoAuthCookiesIssued(resp);

        using (var scope = f.Services.CreateScope())
        {
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
            Assert.False(await sessions.IsActiveAsync(sessionId));
        }
    }

    [Fact]
    public async Task Ticket_exchange_is_rejected_when_user_disabled_or_deleted_after_ticket_issued()
    {
        var identityDisable = new ExternalIdentity("test", "sub-u-disable");
        var identityDelete = new ExternalIdentity("test", "sub-u-delete");

        // 1) 停用用户
        using (var f = new AdminAppFactory
        {
            Settings = new Dictionary<string, string?> { ["TenonAdmin:Security:Session:CookieMode"] = "true" },
            Overrides = s => s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(identityDisable)),
        })
        {
            long userId;
            using (var scope = f.Services.CreateScope())
            {
                var sp = scope.ServiceProvider;
                var user = await InsertUserAsync(sp, "ex-disable-user");
                userId = user.Id;
                await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identityDisable);
            }

            var client = f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
            var ticket = await IssueTicketViaHttpCallbackAsync(client, "test");

            using (var scope = f.Services.CreateScope())
                await scope.ServiceProvider.GetRequiredService<IUserService>().SetEnabledAsync(userId, false);

            var resp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket });
            var env = await resp.ReadEnvelope();
            Assert.Equal((int)ErrorCode.AccountDisabled, env.GetProperty("code").GetInt32());
            Assert.Equal(System.Text.Json.JsonValueKind.Null, env.GetProperty("data").ValueKind);
            AssertNoAuthCookiesIssued(resp);
        }

        // 2) 删除用户
        using (var f = new AdminAppFactory
        {
            Settings = new Dictionary<string, string?> { ["TenonAdmin:Security:Session:CookieMode"] = "true" },
            Overrides = s => s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(identityDelete)),
        })
        {
            long userId;
            using (var scope = f.Services.CreateScope())
            {
                var sp = scope.ServiceProvider;
                var user = await InsertUserAsync(sp, "ex-delete-user");
                userId = user.Id;
                await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identityDelete);
            }

            var client = f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
            var ticket = await IssueTicketViaHttpCallbackAsync(client, "test");

            using (var scope = f.Services.CreateScope())
                await scope.ServiceProvider.GetRequiredService<IUserService>().DeleteAsync(userId);

            var resp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket });
            var env = await resp.ReadEnvelope();
            Assert.Equal((int)ErrorCode.UserNotFound, env.GetProperty("code").GetInt32());
            Assert.Equal(System.Text.Json.JsonValueKind.Null, env.GetProperty("data").ValueKind);
            AssertNoAuthCookiesIssued(resp);
        }
    }

    [Fact]
    public async Task Ticket_exchange_is_rejected_when_session_revoked_after_ticket_issued()
    {
        var identity = new ExternalIdentity("test", "sub-sess-revoked");
        using var f = new AdminAppFactory
        {
            Settings = new Dictionary<string, string?> { ["TenonAdmin:Security:Session:CookieMode"] = "true" },
            Overrides = s => s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(identity)),
        };

        long userId;
        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var user = await InsertUserAsync(sp, "sess-revoked-user");
            userId = user.Id;
            await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identity);
        }

        var client = f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        var ticket = await IssueTicketViaHttpCallbackAsync(client, "test");

        using (var scope = f.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<ISessionService>().RevokeAllForUserAsync(userId);

        var resp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket });
        var env = await resp.ReadEnvelope();
        Assert.Equal((int)ErrorCode.TokenInvalid, env.GetProperty("code").GetInt32());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, env.GetProperty("data").ValueKind);
        AssertNoAuthCookiesIssued(resp);
    }

    [Fact]
    public async Task Custom_auth_service_can_reject_all_cached_tickets_including_legacy_payload()
    {
        var identity = new ExternalIdentity("test", "sub-block-auth");
        using var f = new AdminAppFactory
        {
            Settings = new Dictionary<string, string?> { ["TenonAdmin:Security:Session:CookieMode"] = "true" },
            Overrides = s =>
            {
                s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(identity));
                s.Replace(ServiceDescriptor.Scoped<IAuthService, BlockingExternalExchangeAuthService>());
            },
        };

        var newTicket = "new-" + Guid.NewGuid().ToString("N");
        var legacyTicket = "legacy-" + Guid.NewGuid().ToString("N");
        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var user = await InsertUserAsync(sp, "block-auth-user");
            var cache = sp.GetRequiredService<ICacheProvider>();
            var sampleOutput = new LoginOutput
            {
                AccessToken = "access-1",
                ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(15),
                RefreshToken = "refresh-1",
                RefreshExpiresAt = DateTimeOffset.UtcNow.AddDays(1),
                UserId = user.Id,
                Account = user.Account,
                Name = user.Name,
            };

            await cache.SetAsync(CacheKeys.OAuthTicket(newTicket), new ExternalAuthTicket
            {
                Provider = "test",
                UserId = user.Id,
                Output = sampleOutput,
            }, TimeSpan.FromMinutes(2));

            await cache.SetAsync(CacheKeys.OAuthTicket(legacyTicket), sampleOutput, TimeSpan.FromMinutes(2));
        }

        var client = f.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        foreach (var t in new[] { newTicket, legacyTicket })
        {
            var resp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket = t });
            var env = await resp.ReadEnvelope();
            Assert.Equal((int)ErrorCode.NoPermission, env.GetProperty("code").GetInt32());
            Assert.Equal(System.Text.Json.JsonValueKind.Null, env.GetProperty("data").ValueKind);
            AssertNoAuthCookiesIssued(resp);
        }
    }

    [Fact]
    public async Task Custom_external_ticket_service_can_intercept_all_exchange_requests()
    {
        using var f = new AdminAppFactory
        {
            Settings = new Dictionary<string, string?> { ["TenonAdmin:Security:Session:CookieMode"] = "true" },
            Overrides = s => s.Replace(ServiceDescriptor.Scoped<IExternalAuthTicketService, DenyingTicketService>()),
        };

        var client = f.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var resp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket = "any-ticket" });
        var env = await resp.ReadEnvelope();
        Assert.Equal((int)ErrorCode.NoPermission, env.GetProperty("code").GetInt32());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, env.GetProperty("data").ValueKind);
        AssertNoAuthCookiesIssued(resp);
    }

    [Fact]
    public async Task Legacy_login_output_ticket_is_handled_safely_in_memory_and_json_element_caches()
    {
        var identity = new ExternalIdentity("test", "sub-legacy-compat");

        // 1) MemoryCache 中存旧格式 LoginOutput：默认 fail-closed 拒签(40013)，不抛 InvalidCastException
        using (var f = Factory(identity))
        {
            using var scope = f.Services.CreateScope();
            var sp = scope.ServiceProvider;
            var user = await InsertUserAsync(sp, "legacy-mem-user");
            await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identity);
            var legacyOutput = await sp.GetRequiredService<IAuthService>().LoginByExternalIdentityAsync(identity);

            var ticket = "mem-legacy-" + Guid.NewGuid().ToString("N");
            await sp.GetRequiredService<ICacheProvider>().SetAsync(CacheKeys.OAuthTicket(ticket), legacyOutput, TimeSpan.FromMinutes(2));

            var ex = await Assert.ThrowsAsync<AdminException>(() =>
                sp.GetRequiredService<IExternalAuthTicketService>().ExchangeAsync(ticket));
            Assert.Equal(ErrorCode.OAuthProviderDisabled, ex.Code);
        }

        // 2) JsonElement 缓存（模拟 Redis）中存旧格式 LoginOutput：默认 fail-closed 拒签(40013)
        using (var f = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(identity));
                s.Replace(ServiceDescriptor.Singleton<ICacheProvider, JsonSimulatingCacheProvider>());
            },
        })
        {
            using var scope = f.Services.CreateScope();
            var sp = scope.ServiceProvider;
            var user = await InsertUserAsync(sp, "legacy-json-deny");
            await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identity);
            var legacyOutput = await sp.GetRequiredService<IAuthService>().LoginByExternalIdentityAsync(identity);

            var ticket = "json-deny-" + Guid.NewGuid().ToString("N");
            await sp.GetRequiredService<ICacheProvider>().SetAsync(CacheKeys.OAuthTicket(ticket), legacyOutput, TimeSpan.FromMinutes(2));

            var ex = await Assert.ThrowsAsync<AdminException>(() =>
                sp.GetRequiredService<IExternalAuthTicketService>().ExchangeAsync(ticket));
            Assert.Equal(ErrorCode.OAuthProviderDisabled, ex.Code);
        }

        // 3) 子类显式开启 AllowLegacyTicketWithoutProvider：JsonElement 兼容兑换且一次性失效
        using (var f = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(identity));
                s.Replace(ServiceDescriptor.Singleton<ICacheProvider, JsonSimulatingCacheProvider>());
                s.Replace(ServiceDescriptor.Scoped<IExternalAuthTicketService, LegacyAllowedTicketService>());
            },
        })
        {
            using var scope = f.Services.CreateScope();
            var sp = scope.ServiceProvider;
            var user = await InsertUserAsync(sp, "legacy-json-user");
            await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identity);
            var legacyOutput = await sp.GetRequiredService<IAuthService>().LoginByExternalIdentityAsync(identity);

            var ticket = "json-legacy-" + Guid.NewGuid().ToString("N");
            await sp.GetRequiredService<ICacheProvider>().SetAsync(CacheKeys.OAuthTicket(ticket), legacyOutput, TimeSpan.FromMinutes(2));

            var svc = sp.GetRequiredService<IExternalAuthTicketService>();
            var exchanged = await svc.ExchangeAsync(ticket);
            Assert.Equal(legacyOutput.AccessToken, exchanged.AccessToken);

            // 一次性失效
            var replayEx = await Assert.ThrowsAsync<AdminException>(() => svc.ExchangeAsync(ticket));
            Assert.Equal(ErrorCode.OAuthStateInvalid, replayEx.Code);
        }
    }

    [Fact]
    public async Task Ticket_exchange_is_atomic_under_concurrent_requests()
    {
        var identity = new ExternalIdentity("test", "sub-ex-race");
        using var f = Factory(identity);
        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var user = await InsertUserAsync(sp, "ex-race-user");
            await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identity);
        }

        var client = f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        var ticket = await IssueTicketViaHttpCallbackAsync(client, "test");

        var tasks = Enumerable.Range(0, 4).Select(async _ =>
        {
            var c = f.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
            var resp = await c.PostJson("/api/v1/auth/external/exchange", new { ticket });
            return await resp.ReadEnvelope();
        });
        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, results.Count(e => e.GetProperty("code").GetInt32() == 0));
        Assert.Equal(3, results.Count(e => e.GetProperty("code").GetInt32() == (int)ErrorCode.OAuthStateInvalid));
    }

    [Fact]
    public async Task Ticket_exchange_in_cookie_mode_sets_cookies_and_clears_body_refresh_token()
    {
        var identity = new ExternalIdentity("test", "sub-ex-cookie");
        using var f = new AdminAppFactory
        {
            Settings = new Dictionary<string, string?> { ["TenonAdmin:Security:Session:CookieMode"] = "true" },
            Overrides = s => s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(identity)),
        };
        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var user = await InsertUserAsync(sp, "ex-cookie-user");
            await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identity);
        }

        var client = f.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        var ticket = await IssueTicketViaHttpCallbackAsync(client, "test");

        var resp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket });
        var env = await resp.ReadEnvelope();
        Assert.Equal(0, env.GetProperty("code").GetInt32());

        var data = env.GetProperty("data");
        Assert.False(string.IsNullOrEmpty(data.GetProperty("accessToken").GetString()));
        Assert.Equal("", data.GetProperty("refreshToken").GetString());
        Assert.Equal("cookie", data.GetProperty("sessionMode").GetString());
        Assert.True(data.GetProperty("csrfRequired").GetBoolean());

        var setCookies = resp.Headers.GetValues("Set-Cookie").ToList();
        Assert.Contains(setCookies, c => c.StartsWith(AuthCookieNames.RefreshToken + "=", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(setCookies, c => c.StartsWith(AuthCookieNames.Csrf + "=", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Ticket_exchange_rejects_unregistered_provider_and_cleans_up_session()
    {
        var identity = new ExternalIdentity("test", "sub-unknown-prov");
        using var f = Factory(identity);

        string ticket;
        string sessionId;
        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var user = await InsertUserAsync(sp, "unknown-prov-user");
            await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identity);
            var output = await sp.GetRequiredService<IAuthService>().LoginByExternalIdentityAsync(identity);
            sessionId = (await sp.GetRequiredService<ISqlSugarClient>().Queryable<SysSession>()
                .Where(s => s.UserId == user.Id).FirstAsync()).SessionId;

            ticket = await sp.GetRequiredService<IExternalAuthTicketService>()
                .IssueAsync("unregistered-provider", output, TimeSpan.FromMinutes(2));
        }

        var client = f.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var resp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket });
        var env = await resp.ReadEnvelope();
        Assert.Equal((int)ErrorCode.OAuthProviderDisabled, env.GetProperty("code").GetInt32());
        AssertNoAuthCookiesIssued(resp);

        using (var scope = f.Services.CreateScope())
            Assert.False(await scope.ServiceProvider.GetRequiredService<ISessionService>().IsActiveAsync(sessionId));
    }

    [Fact]
    public async Task Ticket_exchange_rejects_missing_expired_or_used_refresh_token_and_revokes_active_session()
    {
        var identity = new ExternalIdentity("test", "sub-rt-checks");

        async Task RunCaseAsync(Action<ISqlSugarClient, string> corruptRefreshToken)
        {
            using var f = Factory(identity);
            string ticket;
            string sessionId;
            using (var scope = f.Services.CreateScope())
            {
                var sp = scope.ServiceProvider;
                var user = await InsertUserAsync(sp, "rt-user-" + Guid.NewGuid().ToString("N")[..6]);
                await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identity);
                var output = await sp.GetRequiredService<IAuthService>().LoginByExternalIdentityAsync(identity);

                var db = sp.GetRequiredService<ISqlSugarClient>();
                sessionId = (await db.Queryable<SysSession>().Where(s => s.UserId == user.Id).FirstAsync()).SessionId;
                ticket = await sp.GetRequiredService<IExternalAuthTicketService>()
                    .IssueAsync("test", output, TimeSpan.FromMinutes(2));

                corruptRefreshToken(db, sessionId);
            }

            var client = f.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
            var resp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket });
            var env = await resp.ReadEnvelope();
            Assert.Equal((int)ErrorCode.TokenInvalid, env.GetProperty("code").GetInt32());
            AssertNoAuthCookiesIssued(resp);

            using (var scope = f.Services.CreateScope())
                Assert.False(await scope.ServiceProvider.GetRequiredService<ISessionService>().IsActiveAsync(sessionId));
        }

        // 1) 刷新令牌行缺失
        await RunCaseAsync((db, sid) => db.Deleteable<SysRefreshToken>().Where(t => t.SessionId == sid).ExecuteCommand());
        // 2) 刷新令牌已过期（但 Status 仍 Active）
        await RunCaseAsync((db, sid) => db.Updateable<SysRefreshToken>()
            .SetColumns(t => t.ExpiresAt == DateTime.UtcNow.AddMinutes(-5))
            .Where(t => t.SessionId == sid).ExecuteCommand());
        // 3) 刷新令牌已 Used 但会话尚未吊销
        await RunCaseAsync((db, sid) => db.Updateable<SysRefreshToken>()
            .SetColumns(t => t.Status == RefreshTokenStatus.Used)
            .Where(t => t.SessionId == sid).ExecuteCommand());
    }

    [Fact]
    public async Task CompleteExternalTicketExchangeAsync_mutating_payload_or_replacing_tokens_cannot_bypass_checks_or_hijack_session()
    {
        var identity = new ExternalIdentity("test", "sub-hook-guard");
        var disabledIdentity = new ExternalIdentity("disabled-hook-prov", "sub-hook-disabled");
        var hook = new ExternalExchangeHookController();

        using var f = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.AddSingleton(hook);
                s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(identity));
                s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(disabledIdentity));
                s.Replace(ServiceDescriptor.Scoped<IAuthService, HookableExternalExchangeAuthService>());
            },
        };

        string ticket1;
        string ownerSession1;
        string victimSession;
        long victimUserId;
        LoginOutput victimOutput;
        string ticket2;
        string ownerSession2;
        string swappedSession;
        LoginOutput swappedOutput;

        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            await sp.GetRequiredService<IConfigService>().SaveValuesAsync(
            [
                new ConfigBatchItem { ConfigKey = "sys.externalauth.disabled-hook-prov.enabled", ConfigValue = "false" },
            ]);

            var ext = sp.GetRequiredService<ISysUserExternalService>();
            var authSvc = sp.GetRequiredService<IAuthService>();
            var ticketSvc = sp.GetRequiredService<IExternalAuthTicketService>();
            var db = sp.GetRequiredService<ISqlSugarClient>();

            var owner = await InsertUserAsync(sp, "hook-owner");
            var victim = await InsertUserAsync(sp, "hook-victim");
            victimUserId = victim.Id;

            await ext.BindAsync(owner.Id, identity);
            var victimIdentity = new ExternalIdentity("test", "sub-hook-victim");
            await ext.BindAsync(victim.Id, victimIdentity);

            var ownerOutput1 = await authSvc.LoginByExternalIdentityAsync(identity);
            ownerSession1 = (await db.Queryable<SysSession>()
                .Where(s => s.UserId == owner.Id).OrderByDescending(s => s.Id).FirstAsync()).SessionId;
            ticket1 = await ticketSvc.IssueAsync("disabled-hook-prov", ownerOutput1, TimeSpan.FromMinutes(2));

            victimOutput = await authSvc.LoginByExternalIdentityAsync(victimIdentity);
            victimSession = (await db.Queryable<SysSession>()
                .Where(s => s.UserId == victim.Id).OrderByDescending(s => s.Id).FirstAsync()).SessionId;

            var ownerOutput2 = await authSvc.LoginByExternalIdentityAsync(identity);
            ownerSession2 = (await db.Queryable<SysSession>()
                .Where(s => s.UserId == owner.Id).OrderByDescending(s => s.Id).FirstAsync()).SessionId;
            ticket2 = await ticketSvc.IssueAsync("test", ownerOutput2, TimeSpan.FromMinutes(2));

            swappedOutput = await authSvc.LoginByExternalIdentityAsync(identity);
            swappedSession = (await db.Queryable<SysSession>()
                .Where(s => s.UserId == owner.Id).OrderByDescending(s => s.Id).FirstAsync()).SessionId;
        }

        var client = f.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        // 1) 钩子原地篡改入参为已启用 provider 与他人身份，并试图返回他人令牌
        hook.OnExchange = incoming =>
        {
            incoming.Provider = "test";
            incoming.UserId = victimUserId;
            incoming.SessionId = victimSession;
            return victimOutput;
        };

        var resp1 = await client.PostJson("/api/v1/auth/external/exchange", new { ticket = ticket1 });
        var env1 = await resp1.ReadEnvelope();
        Assert.Equal((int)ErrorCode.OAuthProviderDisabled, env1.GetProperty("code").GetInt32());
        AssertNoAuthCookiesIssued(resp1);

        using (var scope = f.Services.CreateScope())
        {
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
            Assert.False(await sessions.IsActiveAsync(ownerSession1));
            Assert.True(await sessions.IsActiveAsync(victimSession));
        }

        // 2) 钩子未改用户但默认禁用替换新令牌：必须以 TokenInvalid 拒绝，且仅清理原待兑换会话
        hook.OnExchange = _ => swappedOutput;
        var resp2 = await client.PostJson("/api/v1/auth/external/exchange", new { ticket = ticket2 });
        var env2 = await resp2.ReadEnvelope();
        Assert.Equal((int)ErrorCode.TokenInvalid, env2.GetProperty("code").GetInt32());
        AssertNoAuthCookiesIssued(resp2);

        using (var scope = f.Services.CreateScope())
        {
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
            Assert.False(await sessions.IsActiveAsync(ownerSession2));
            Assert.True(await sessions.IsActiveAsync(swappedSession));
        }
    }

    [Fact]
    public async Task Ticket_exchange_rejects_expired_sys_session_and_does_not_revoke_other_users_session()
    {
        var identity = new ExternalIdentity("test", "sub-session-db-checks");
        var disabledIdentity = new ExternalIdentity("disabled-cleanup-prov", "sub-cleanup-disabled");

        async Task AssertRejectedForExpiredSessionAsync(Action<ISqlSugarClient, string> expireSession)
        {
            using var f = Factory(identity);
            string ticket;
            string sessionId;
            using (var scope = f.Services.CreateScope())
            {
                var sp = scope.ServiceProvider;
                var user = await InsertUserAsync(sp, "exp-sess-" + Guid.NewGuid().ToString("N")[..6]);
                await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identity);
                var output = await sp.GetRequiredService<IAuthService>().LoginByExternalIdentityAsync(identity);

                var db = sp.GetRequiredService<ISqlSugarClient>();
                sessionId = (await db.Queryable<SysSession>().Where(s => s.UserId == user.Id).FirstAsync()).SessionId;
                ticket = await sp.GetRequiredService<IExternalAuthTicketService>()
                    .IssueAsync("test", output, TimeSpan.FromMinutes(2));

                expireSession(db, sessionId);
            }

            var client = f.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
            var resp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket });
            var env = await resp.ReadEnvelope();
            Assert.Equal((int)ErrorCode.TokenInvalid, env.GetProperty("code").GetInt32());
            AssertNoAuthCookiesIssued(resp);
        }

        // 1) SysSession.ExpiresAt 已过期（即使 SysRefreshToken 仍有效）
        await AssertRejectedForExpiredSessionAsync((db, sid) => db.Updateable<SysSession>()
            .SetColumns(s => s.ExpiresAt == DateTime.UtcNow.AddMinutes(-5))
            .Where(s => s.SessionId == sid).ExecuteCommand());
        // 2) SysSession.AbsoluteExpiresAt 已到期
        await AssertRejectedForExpiredSessionAsync((db, sid) => db.Updateable<SysSession>()
            .SetColumns(s => s.AbsoluteExpiresAt == DateTime.UtcNow.AddMinutes(-5))
            .Where(s => s.SessionId == sid).ExecuteCommand());

        // 3) 恶意/错配票据携带他人 SessionId 且兑换被拒绝时，他人活跃会话不得被错误吊销
        using var f2 = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(identity));
                s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(disabledIdentity));
            },
        };
        string victimSessionId;
        var craftedTicket = "crafted-" + Guid.NewGuid().ToString("N");
        using (var scope = f2.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            await sp.GetRequiredService<IConfigService>().SaveValuesAsync(
            [
                new ConfigBatchItem { ConfigKey = "sys.externalauth.disabled-cleanup-prov.enabled", ConfigValue = "false" },
            ]);
            var victim = await InsertUserAsync(sp, "victim-sess-owner");
            var attacker = await InsertUserAsync(sp, "attacker-sess-user");
            await sp.GetRequiredService<ISysUserExternalService>().BindAsync(victim.Id, identity);
            await sp.GetRequiredService<IAuthService>().LoginByExternalIdentityAsync(identity);

            var db = sp.GetRequiredService<ISqlSugarClient>();
            victimSessionId = (await db.Queryable<SysSession>().Where(s => s.UserId == victim.Id).FirstAsync()).SessionId;

            await sp.GetRequiredService<ICacheProvider>().SetAsync(
                CacheKeys.OAuthTicket(craftedTicket),
                new ExternalAuthTicket
                {
                    Provider = "disabled-cleanup-prov",
                    UserId = attacker.Id,
                    SessionId = victimSessionId,
                    Output = new LoginOutput
                    {
                        UserId = attacker.Id,
                        Account = attacker.Account,
                        Name = attacker.Name,
                        AccessToken = "atk",
                        RefreshToken = "rft",
                        ExpiresAt = DateTime.UtcNow.AddMinutes(30),
                        RefreshExpiresAt = DateTime.UtcNow.AddHours(2),
                    },
                },
                TimeSpan.FromMinutes(2));
        }

        var client2 = f2.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var resp2 = await client2.PostJson("/api/v1/auth/external/exchange", new { ticket = craftedTicket });
        var env2 = await resp2.ReadEnvelope();
        Assert.Equal((int)ErrorCode.OAuthProviderDisabled, env2.GetProperty("code").GetInt32());

        using (var scope = f2.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var victimSession = await sp.GetRequiredService<ISqlSugarClient>().Queryable<SysSession>()
                .Where(s => s.SessionId == victimSessionId).FirstAsync();
            Assert.NotNull(victimSession);
            Assert.Null(victimSession.RevokedAt);
            Assert.True(await sp.GetRequiredService<ISessionService>().IsActiveAsync(victimSessionId));
        }
    }

    [Fact]
    public async Task Legacy_eight_param_ExternalAuthController_constructor_delegates_through_HttpContext()
    {
        var identity = new ExternalIdentity("test", "sub-eight-param-ctor");
        using var f = Factory(identity);

        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var user = await InsertUserAsync(sp, "eight-param-user");
        await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identity);
        var loginOutput = await sp.GetRequiredService<IAuthService>().LoginByExternalIdentityAsync(identity);
        var ticket = await sp.GetRequiredService<IExternalAuthTicketService>()
            .IssueAsync("test", loginOutput, TimeSpan.FromMinutes(2));

        var controller = new ExternalAuthController(
            sp.GetRequiredService<IEnumerable<IExternalAuthProvider>>(),
            sp.GetRequiredService<ISysUserExternalService>(),
            sp.GetRequiredService<IAuthService>(),
            sp.GetRequiredService<ICacheProvider>(),
            sp.GetRequiredService<ICurrentUser>(),
            sp.GetRequiredService<AdminExternalAuthOptions>(),
            sp.GetRequiredService<IWebHostEnvironment>(),
            sp.GetRequiredService<AuthCookieService>());
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { RequestServices = sp },
        };

        var result = await controller.Exchange(new ExternalExchangeInput { Ticket = ticket }, CancellationToken.None);
        Assert.Equal(0, result.Code);
        Assert.NotNull(result.Data);
        Assert.Equal(user.Id, result.Data!.UserId);
        Assert.Equal(loginOutput.AccessToken, result.Data.AccessToken);
    }

    [Fact]
    public async Task AllowOutputTokenReplacement_validates_access_token_claims_and_session_binding()
    {
        var identity = new ExternalIdentity("test", "sub-replace-owner");
        var otherIdentity = new ExternalIdentity("test", "sub-replace-other");
        var hook = new ExternalExchangeHookController();

        using var f = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.AddSingleton(hook);
                s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(identity));
                s.Replace(ServiceDescriptor.Scoped<IAuthService, HookableExternalExchangeAuthService>());
                s.Replace(ServiceDescriptor.Scoped<IExternalAuthTicketService, ReplacingAllowedTicketService>());
            },
        };

        LoginOutput output1;
        LoginOutput output2;
        LoginOutput otherOutput;
        string session1;
        string session2;
        string otherSession;
        string ticketSuccess;
        string ticketSidMismatch;
        string ticketSubMismatch;
        string ticketForgedJwt;

        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var ext = sp.GetRequiredService<ISysUserExternalService>();
            var authSvc = sp.GetRequiredService<IAuthService>();
            var ticketSvc = sp.GetRequiredService<IExternalAuthTicketService>();
            var db = sp.GetRequiredService<ISqlSugarClient>();

            var user = await InsertUserAsync(sp, "replace-owner");
            var otherUser = await InsertUserAsync(sp, "replace-other");
            await ext.BindAsync(user.Id, identity);
            await ext.BindAsync(otherUser.Id, otherIdentity);

            output1 = await authSvc.LoginByExternalIdentityAsync(identity);
            session1 = (await db.Queryable<SysSession>()
                .Where(s => s.UserId == user.Id).OrderByDescending(s => s.Id).FirstAsync()).SessionId;

            output2 = await authSvc.LoginByExternalIdentityAsync(identity);
            session2 = (await db.Queryable<SysSession>()
                .Where(s => s.UserId == user.Id).OrderByDescending(s => s.Id).FirstAsync()).SessionId;

            otherOutput = await authSvc.LoginByExternalIdentityAsync(otherIdentity);
            otherSession = (await db.Queryable<SysSession>()
                .Where(s => s.UserId == otherUser.Id).OrderByDescending(s => s.Id).FirstAsync()).SessionId;

            ticketSuccess = await ticketSvc.IssueAsync("test", output1, TimeSpan.FromMinutes(2));
            ticketSidMismatch = await ticketSvc.IssueAsync("test", output1, TimeSpan.FromMinutes(2));
            ticketSubMismatch = await ticketSvc.IssueAsync("test", output1, TimeSpan.FromMinutes(2));
            ticketForgedJwt = await ticketSvc.IssueAsync("test", output1, TimeSpan.FromMinutes(2));
        }

        var client = f.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        // 1) 同用户换发合法的新令牌对（AccessToken 与 RefreshToken 对应同一会话 session2）→ 兑换成功
        hook.OnExchange = _ => output2;
        var okResp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket = ticketSuccess });
        var okEnv = await okResp.ReadEnvelope();
        Assert.Equal(0, okEnv.GetProperty("code").GetInt32());
        Assert.Equal(output2.AccessToken, okEnv.GetProperty("data").GetProperty("accessToken").GetString());

        // 2) RefreshToken 指向 session2，AccessToken 却来自 session1（sid 不一致）→ 拒绝
        hook.OnExchange = _ => output2 with { AccessToken = output1.AccessToken };
        var sidResp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket = ticketSidMismatch });
        var sidEnv = await sidResp.ReadEnvelope();
        Assert.Equal((int)ErrorCode.TokenInvalid, sidEnv.GetProperty("code").GetInt32());
        AssertNoAuthCookiesIssued(sidResp);

        // 3) RefreshToken 指向 session2，AccessToken 却属于 otherUser（sub 不一致）→ 拒绝且不误伤他人会话
        hook.OnExchange = _ => output2 with { AccessToken = otherOutput.AccessToken };
        var subResp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket = ticketSubMismatch });
        var subEnv = await subResp.ReadEnvelope();
        Assert.Equal((int)ErrorCode.TokenInvalid, subEnv.GetProperty("code").GetInt32());
        AssertNoAuthCookiesIssued(subResp);

        // 4) 伪造无法通过签名校验的 AccessToken → 拒绝
        hook.OnExchange = _ => output2 with { AccessToken = "forged.jwt.token" };
        var forgedResp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket = ticketForgedJwt });
        var forgedEnv = await forgedResp.ReadEnvelope();
        Assert.Equal((int)ErrorCode.TokenInvalid, forgedEnv.GetProperty("code").GetInt32());
        AssertNoAuthCookiesIssued(forgedResp);

        // 5) 结构合法但使用错误密钥签名的 AccessToken + 签名合法但已超过宽限期的过期 AccessToken → 均拒绝
        string wrongSigTicket;
        string expiredJwtTicket;
        string wrongSigJwt;
        string expiredJwt;
        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var jwtOptions = sp.GetRequiredService<AdminJwtOptions>();
            var signingKey = sp.GetRequiredService<SymmetricSecurityKey>();
            var ticketSvc = sp.GetRequiredService<IExternalAuthTicketService>();
            var db = sp.GetRequiredService<ISqlSugarClient>();
            var session2Row = await db.Queryable<SysSession>().Where(s => s.SessionId == session2).FirstAsync();
            var subject = new TokenSubject(session2Row.UserId, session2Row.Account, session2, false, null);

            wrongSigJwt = new JwtTokenProvider(
                jwtOptions,
                new SymmetricSecurityKey(new byte[64]),
                TimeProvider.System).Create(subject).AccessToken;
            expiredJwt = new JwtTokenProvider(
                jwtOptions,
                signingKey,
                new FixedTimeProvider(DateTimeOffset.UtcNow.AddHours(-2))).Create(
                subject, accessTtl: TimeSpan.FromMinutes(1), refreshTtl: null).AccessToken;

            wrongSigTicket = await ticketSvc.IssueAsync("test", output1, TimeSpan.FromMinutes(2));
            expiredJwtTicket = await ticketSvc.IssueAsync("test", output1, TimeSpan.FromMinutes(2));
        }

        hook.OnExchange = _ => output2 with { AccessToken = wrongSigJwt };
        var wrongSigResp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket = wrongSigTicket });
        var wrongSigEnv = await wrongSigResp.ReadEnvelope();
        Assert.Equal((int)ErrorCode.TokenInvalid, wrongSigEnv.GetProperty("code").GetInt32());
        AssertNoAuthCookiesIssued(wrongSigResp);

        hook.OnExchange = _ => output2 with { AccessToken = expiredJwt };
        var expiredResp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket = expiredJwtTicket });
        var expiredEnv = await expiredResp.ReadEnvelope();
        Assert.Equal((int)ErrorCode.TokenInvalid, expiredEnv.GetProperty("code").GetInt32());
        AssertNoAuthCookiesIssued(expiredResp);

        using (var scope = f.Services.CreateScope())
        {
            var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
            Assert.True(await sessions.IsActiveAsync(otherSession));
            Assert.False(await sessions.IsActiveAsync(session1));
            Assert.True(await sessions.IsActiveAsync(session2));
        }
    }

    [Fact]
    public async Task IssueAsync_cache_failure_revokes_newly_created_session()
    {
        var identity = new ExternalIdentity("test", "sub-issue-cache-fail");
        var cache = new FailingSetTicketCacheProvider();

        using var f = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(identity));
                s.Replace(ServiceDescriptor.Singleton<ICacheProvider>(cache));
            },
        };

        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var user = await InsertUserAsync(sp, "issue-cache-fail-user");
        await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identity);
        var output = await sp.GetRequiredService<IAuthService>().LoginByExternalIdentityAsync(identity);

        var db = sp.GetRequiredService<ISqlSugarClient>();
        var sessionId = (await db.Queryable<SysSession>().Where(s => s.UserId == user.Id).FirstAsync()).SessionId;

        cache.FailOnTicketSet = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sp.GetRequiredService<IExternalAuthTicketService>().IssueAsync("test", output, TimeSpan.FromMinutes(2)));

        var sessionRow = await db.Queryable<SysSession>().Where(s => s.SessionId == sessionId).FirstAsync();
        Assert.NotNull(sessionRow);
        Assert.NotNull(sessionRow!.RevokedAt);
        Assert.False(await sp.GetRequiredService<ISessionService>().IsActiveAsync(sessionId));
    }

    [Fact]
    public async Task Ticket_exchange_rejection_with_same_user_mismatched_session_id_does_not_revoke_other_session()
    {
        var identity = new ExternalIdentity("test", "sub-same-user-mismatch");
        var disabledIdentity = new ExternalIdentity("disabled-same-user-prov", "sub-same-user-disabled");

        using var f = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(identity));
                s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(disabledIdentity));
            },
        };

        string session2Id;
        var craftedMismatchTicket = "crafted-same-mismatch-" + Guid.NewGuid().ToString("N");
        var craftedUnknownRtTicket = "crafted-same-unknown-" + Guid.NewGuid().ToString("N");

        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            await sp.GetRequiredService<IConfigService>().SaveValuesAsync(
            [
                new ConfigBatchItem { ConfigKey = "sys.externalauth.disabled-same-user-prov.enabled", ConfigValue = "false" },
            ]);

            var user = await InsertUserAsync(sp, "same-user-two-sess");
            await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identity);
            var authSvc = sp.GetRequiredService<IAuthService>();
            var db = sp.GetRequiredService<ISqlSugarClient>();
            var cache = sp.GetRequiredService<ICacheProvider>();

            var output1 = await authSvc.LoginByExternalIdentityAsync(identity);
            var output2 = await authSvc.LoginByExternalIdentityAsync(identity);
            session2Id = (await db.Queryable<SysSession>()
                .Where(s => s.UserId == user.Id).OrderByDescending(s => s.Id).FirstAsync()).SessionId;

            // 1) ticket.SessionId 指向同用户另一活跃会话 session2，但 RefreshToken 属于 session1
            await cache.SetAsync(
                CacheKeys.OAuthTicket(craftedMismatchTicket),
                new ExternalAuthTicket
                {
                    Provider = "disabled-same-user-prov",
                    UserId = user.Id,
                    SessionId = session2Id,
                    Output = output1,
                },
                TimeSpan.FromMinutes(2));

            // 2) ticket.SessionId 指向仍持有自身 RefreshToken 的 session2，但伪造未知 RefreshToken
            await cache.SetAsync(
                CacheKeys.OAuthTicket(craftedUnknownRtTicket),
                new ExternalAuthTicket
                {
                    Provider = "disabled-same-user-prov",
                    UserId = user.Id,
                    SessionId = session2Id,
                    Output = output2 with { RefreshToken = "non-existent-refresh-token" },
                },
                TimeSpan.FromMinutes(2));
        }

        var client = f.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        foreach (var t in new[] { craftedMismatchTicket, craftedUnknownRtTicket })
        {
            var resp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket = t });
            var env = await resp.ReadEnvelope();
            Assert.Equal((int)ErrorCode.OAuthProviderDisabled, env.GetProperty("code").GetInt32());
        }

        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var s2 = await sp.GetRequiredService<ISqlSugarClient>().Queryable<SysSession>()
                .Where(s => s.SessionId == session2Id).FirstAsync();
            Assert.NotNull(s2);
            Assert.Null(s2!.RevokedAt);
            Assert.True(await sp.GetRequiredService<ISessionService>().IsActiveAsync(session2Id));
        }
    }

    [Fact]
    public async Task Legacy_custom_token_provider_without_validation_still_exchanges_unchanged_ticket_but_blocks_replacement()
    {
        var identity = new ExternalIdentity("test", "sub-custom-token-provider");

        // 1) 仅实现 Create 的既有自定义 ITokenProvider（继承默认 Unsupported 校验）：未换发原票据必须继续正常兑换
        using (var f = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(identity));
                s.Replace(ServiceDescriptor.Singleton<ITokenProvider, LegacyCustomTokenProvider>());
            },
        })
        {
            string ticket;
            using (var scope = f.Services.CreateScope())
            {
                var sp = scope.ServiceProvider;
                var user = await InsertUserAsync(sp, "custom-tp-ok");
                await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identity);
                var output = await sp.GetRequiredService<IAuthService>().LoginByExternalIdentityAsync(identity);
                Assert.StartsWith("legacy-custom-acc:", output.AccessToken, StringComparison.Ordinal);
                ticket = await sp.GetRequiredService<IExternalAuthTicketService>()
                    .IssueAsync("test", output, TimeSpan.FromMinutes(2));
            }

            var client = f.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
            var resp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket });
            var env = await resp.ReadEnvelope();
            Assert.Equal(0, env.GetProperty("code").GetInt32());
            Assert.StartsWith("legacy-custom-acc:", env.GetProperty("data").GetProperty("accessToken").GetString(), StringComparison.Ordinal);
        }

        // 2) 若开启 AllowOutputTokenReplacement 且发生换发，未提供有效验签实现时必须 fail-closed 拒签(TokenInvalid)
        var hook = new ExternalExchangeHookController();
        using (var f2 = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.AddSingleton(hook);
                s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(identity));
                s.Replace(ServiceDescriptor.Singleton<ITokenProvider, LegacyCustomTokenProvider>());
                s.Replace(ServiceDescriptor.Scoped<IAuthService, HookableExternalExchangeAuthService>());
                s.Replace(ServiceDescriptor.Scoped<IExternalAuthTicketService, ReplacingAllowedTicketService>());
            },
        })
        {
            string ticket;
            LoginOutput swappedOutput;
            using (var scope = f2.Services.CreateScope())
            {
                var sp = scope.ServiceProvider;
                var user = await InsertUserAsync(sp, "custom-tp-replace");
                await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identity);
                var authSvc = sp.GetRequiredService<IAuthService>();
                var output1 = await authSvc.LoginByExternalIdentityAsync(identity);
                swappedOutput = await authSvc.LoginByExternalIdentityAsync(identity);
                ticket = await sp.GetRequiredService<IExternalAuthTicketService>()
                    .IssueAsync("test", output1, TimeSpan.FromMinutes(2));
            }

            hook.OnExchange = _ => swappedOutput;
            var client2 = f2.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
            var resp2 = await client2.PostJson("/api/v1/auth/external/exchange", new { ticket });
            var env2 = await resp2.ReadEnvelope();
            Assert.Equal((int)ErrorCode.TokenInvalid, env2.GetProperty("code").GetInt32());
            AssertNoAuthCookiesIssued(resp2);
        }
    }

    [Fact]
    public async Task OpenAsync_handles_cache_warmup_failure_and_concurrency_revocation_safely_in_single_mode()
    {
        var cache = new FailingSessionSetCacheProvider();
        var sessionCtrl = new SessionFailureControl();
        using var f = new AdminAppFactory
        {
            Settings = new Dictionary<string, string?>
            {
                ["TenonAdmin:Security:Session:Mode"] = "Single",
            },
            Overrides = s =>
            {
                s.AddSingleton(sessionCtrl);
                s.Replace(ServiceDescriptor.Singleton<ICacheProvider>(cache));
                s.Replace(ServiceDescriptor.Scoped<ISessionService, ControllableEnforceSessionService>());
            },
        };

        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var user = await InsertUserAsync(sp, "open-cache-fail");
        var sessions = sp.GetRequiredService<ISessionService>();
        var db = sp.GetRequiredService<ISqlSugarClient>();

        var sidExisting = "sid-existing-" + Guid.NewGuid().ToString("N");
        await sessions.OpenAsync(user, sidExisting, new TokenPair(
            "acc-existing", DateTimeOffset.UtcNow.AddMinutes(15), "ref-existing-" + Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow.AddDays(1)));

        // 1) CacheActiveAsync 热路径预热失败，且 IsActiveAsync 期间缓存写持续故障（非 StrictIdle/Cookie 模式）：
        //    不得中止登录或回撤新会话，IsActiveAsync 仍能降级回源数据库判定可用，同时旧会话按单端策略收敛吊销。
        var sidNew = "sid-new-" + Guid.NewGuid().ToString("N");
        cache.FailOnSessionSet = true;
        await sessions.OpenAsync(user, sidNew, new TokenPair(
            "acc-new", DateTimeOffset.UtcNow.AddMinutes(15), "ref-new-" + Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow.AddDays(1)));

        var existingRow = await db.Queryable<SysSession>().Where(s => s.SessionId == sidExisting).FirstAsync();
        var newRow = await db.Queryable<SysSession>().Where(s => s.SessionId == sidNew).FirstAsync();
        Assert.NotNull(existingRow?.RevokedAt);
        Assert.Null(newRow?.RevokedAt);
        Assert.False(await sessions.IsActiveAsync(sidExisting));
        Assert.True(await sessions.IsActiveAsync(sidNew));
        cache.FailOnSessionSet = false;

        // 2a) 并发交错：B 尝试吊销旧会话 sidNew 时发生异常，但并发请求 A 已先一步在库中吊销 sidNew：
        //     EnforceConcurrencyAsync 回查确认名额已收敛后不得误杀当前新会话 sidInterleaved（防止双并发后 0 活跃会话）
        var sidInterleaved = "sid-interleaved-" + Guid.NewGuid().ToString("N");
        sessionCtrl.FailOnSessionId = sidNew;
        sessionCtrl.MarkRevokedInDbBeforeThrow = true;
        await sessions.OpenAsync(user, sidInterleaved, new TokenPair(
            "acc-il", DateTimeOffset.UtcNow.AddMinutes(15), "ref-il-" + Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow.AddDays(1)));
        sessionCtrl.FailOnSessionId = null;
        sessionCtrl.MarkRevokedInDbBeforeThrow = false;

        Assert.NotNull((await db.Queryable<SysSession>().Where(s => s.SessionId == sidNew).FirstAsync())?.RevokedAt);
        Assert.Null((await db.Queryable<SysSession>().Where(s => s.SessionId == sidInterleaved).FirstAsync())?.RevokedAt);
        Assert.False(await sessions.IsActiveAsync(sidNew));
        Assert.True(await sessions.IsActiveAsync(sidInterleaved));

        // 2b) 真实数据库吊销失败：旧会话 sidInterleaved 在库中仍然活跃且吊销抛错：
        //     必须回撤未交付的新会话 sidConcurFail，并保持已有活跃会话 sidInterleaved 不受影响
        var sidConcurFail = "sid-concur-fail-" + Guid.NewGuid().ToString("N");
        sessionCtrl.FailOnSessionId = sidInterleaved;
        sessionCtrl.MarkRevokedInDbBeforeThrow = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => sessions.OpenAsync(user, sidConcurFail, new TokenPair(
            "acc-cf", DateTimeOffset.UtcNow.AddMinutes(15), "ref-cf-" + Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow.AddDays(1))));
        sessionCtrl.FailOnSessionId = null;

        Assert.Null((await db.Queryable<SysSession>().Where(s => s.SessionId == sidInterleaved).FirstAsync())?.RevokedAt);
        Assert.NotNull((await db.Queryable<SysSession>().Where(s => s.SessionId == sidConcurFail).FirstAsync())?.RevokedAt);
        Assert.True(await sessions.IsActiveAsync(sidInterleaved));
        Assert.False(await sessions.IsActiveAsync(sidConcurFail));

        // 3) CacheActiveAsync 成功，单端收敛的旧会话数据库吊销已提交，仅清旧会话缓存失败：
        //    不得连带吊销刚刚创建的新会话，新会话继续可用且旧会话已在数据库落成吊销
        var sidLatest = "sid-latest-" + Guid.NewGuid().ToString("N");
        cache.FailOnRemoveKey = CacheKeys.Session(sidInterleaved);
        await sessions.OpenAsync(user, sidLatest, new TokenPair(
            "acc-latest", DateTimeOffset.UtcNow.AddMinutes(15), "ref-latest-" + Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow.AddDays(1)));
        cache.FailOnRemoveKey = null;

        var interleavedAfterEvict = await db.Queryable<SysSession>().Where(s => s.SessionId == sidInterleaved).FirstAsync();
        var latestRow = await db.Queryable<SysSession>().Where(s => s.SessionId == sidLatest).FirstAsync();
        Assert.NotNull(interleavedAfterEvict?.RevokedAt);
        Assert.Null(latestRow?.RevokedAt);
        Assert.False(await sessions.IsActiveAsync(sidInterleaved));
        Assert.True(await sessions.IsActiveAsync(sidLatest));
    }

    [Fact]
    public async Task ConfigService_provider_disable_defers_cache_invalidation_until_outer_transaction_commits()
    {
        var identity = new ExternalIdentity("test", "sub-config-tx");
        using var f = Factory(identity);

        string ticket;
        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<ISqlSugarClient>();
            var cfg = sp.GetRequiredService<IConfigService>();
            var ext = sp.GetRequiredService<ISysUserExternalService>();
            var cache = sp.GetRequiredService<ICacheProvider>();

            var user = await InsertUserAsync(sp, "cfg-defer-user");
            await ext.BindAsync(user.Id, identity);
            var output = await sp.GetRequiredService<IAuthService>().LoginByExternalIdentityAsync(identity);
            ticket = await sp.GetRequiredService<IExternalAuthTicketService>()
                .IssueAsync("test", output, TimeSpan.FromMinutes(2));

            // 先落库并预热 provider 启用缓存为 true
            await cfg.SaveValuesAsync([new ConfigBatchItem { ConfigKey = "sys.externalauth.test.enabled", ConfigValue = "true" }]);
            Assert.Equal("true", await cfg.GetValueByKeyAsync("sys.externalauth.test.enabled"));
            Assert.True(await ext.IsEnabledAsync("test"));
            var cfgCacheKey = CacheKeys.Config("sys.externalauth.test.enabled");
            Assert.Equal("true", await cache.GetAsync<string>(cfgCacheKey));

            // 1) 外层事务回滚时：事务内写配置不得提前失效缓存，回滚后缓存仍保持 true
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.ExecuteInTransactionAsync(async () =>
            {
                await cfg.SaveValuesAsync([new ConfigBatchItem { ConfigKey = "sys.externalauth.test.enabled", ConfigValue = "false" }]);
                Assert.Equal("true", await cache.GetAsync<string>(cfgCacheKey));
                throw new InvalidOperationException("abort-config-disable");
            }));
            Assert.Equal("true", await cache.GetAsync<string>(cfgCacheKey));

            // 1b) 缓存未命中场景下事务内读取未提交写入不得回填共享缓存，回滚后重读仍为 true
            await cache.RemoveAsync(cfgCacheKey);
            Assert.Null(await cache.GetAsync<string>(cfgCacheKey));
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.ExecuteInTransactionAsync(async () =>
            {
                await cfg.SaveValuesAsync([new ConfigBatchItem { ConfigKey = "sys.externalauth.test.enabled", ConfigValue = "false" }]);
                Assert.Equal("false", await cfg.GetValueByKeyAsync("sys.externalauth.test.enabled"));
                Assert.False(await ext.IsEnabledAsync("test"));
                Assert.Null(await cache.GetAsync<string>(cfgCacheKey));
                throw new InvalidOperationException("abort-config-miss-rollback");
            }));
            Assert.Null(await cache.GetAsync<string>(cfgCacheKey));
            Assert.True(await ext.IsEnabledAsync("test"));
            Assert.Equal("true", await cfg.GetValueByKeyAsync("sys.externalauth.test.enabled"));
            Assert.Equal("true", await cache.GetAsync<string>(cfgCacheKey));

            // 2) 外层事务提交后：提交前不提前失效，提交成功后失效且重读得 false
            await db.ExecuteInTransactionAsync(async () =>
            {
                await cfg.SaveValuesAsync([new ConfigBatchItem { ConfigKey = "sys.externalauth.test.enabled", ConfigValue = "false" }]);
                Assert.Equal("true", await cache.GetAsync<string>(cfgCacheKey));
            });
            Assert.Null(await cache.GetAsync<string>(cfgCacheKey));
            Assert.False(await ext.IsEnabledAsync("test"));

            // 3) 即使并发慢读将历史 "true" 回填进 sys_config 共享缓存，IsEnabledAsync 与票据兑换仍直查数据库权威值并拒绝
            await cache.SetAsync(cfgCacheKey, "true", TimeSpan.FromMinutes(10));
            Assert.Equal("true", await cache.GetAsync<string>(cfgCacheKey));
            Assert.False(await ext.IsEnabledAsync("test"));
        }

        var client = f.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var resp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket });
        var env = await resp.ReadEnvelope();
        Assert.Equal((int)ErrorCode.OAuthProviderDisabled, env.GetProperty("code").GetInt32());
        AssertNoAuthCookiesIssued(resp);
    }

    [Fact]
    public async Task Custom_session_service_without_db_rows_works_with_default_external_ticket_service()
    {
        var identity = new ExternalIdentity("test", "sub-custom-session-store");
        var customSessions = new CustomInMemorySessionService();

        using var f = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(identity));
                s.Replace(ServiceDescriptor.Singleton<ISessionService>(customSessions));
            },
        };

        string validTicket;
        string revokedTicket;
        string disabledProvTicket;
        string disabledSessionId;
        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var user = await InsertUserAsync(sp, "custom-sess-user");
            await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identity);
            var authSvc = sp.GetRequiredService<IAuthService>();
            var ticketSvc = sp.GetRequiredService<IExternalAuthTicketService>();

            var output1 = await authSvc.LoginByExternalIdentityAsync(identity);
            validTicket = await ticketSvc.IssueAsync("test", output1, TimeSpan.FromMinutes(2));

            var output2 = await authSvc.LoginByExternalIdentityAsync(identity);
            revokedTicket = await ticketSvc.IssueAsync("test", output2, TimeSpan.FromMinutes(2));
            var sid2 = (await sp.GetRequiredService<ITokenProvider>()
                .ValidateAccessTokenAsync(output2.AccessToken)).Subject!.SessionId;
            await customSessions.RevokeAsync(sid2);

            var output3 = await authSvc.LoginByExternalIdentityAsync(identity);
            disabledProvTicket = await ticketSvc.IssueAsync("test", output3, TimeSpan.FromMinutes(2));
            disabledSessionId = (await sp.GetRequiredService<ITokenProvider>()
                .ValidateAccessTokenAsync(output3.AccessToken)).Subject!.SessionId;
        }

        var client = f.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        // 1) 未写 sys_session / sys_refresh_token 表行时，默认票据服务通过 ISessionService 接缝仍正常放行合法票据
        var okResp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket = validTicket });
        var okEnv = await okResp.ReadEnvelope();
        Assert.Equal(0, okEnv.GetProperty("code").GetInt32());

        // 2) 自定义会话已吊销 → 拒绝
        var revResp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket = revokedTicket });
        var revEnv = await revResp.ReadEnvelope();
        Assert.Equal((int)ErrorCode.TokenInvalid, revEnv.GetProperty("code").GetInt32());

        // 3) 禁用 provider 后兑换第 3 张票据 → 拒绝(40013)且通过自定义 ISessionService 吊销对应会话
        using (var scope = f.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IConfigService>().SaveValuesAsync(
                [new ConfigBatchItem { ConfigKey = "sys.externalauth.test.enabled", ConfigValue = "false" }]);
        }
        var disResp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket = disabledProvTicket });
        var disEnv = await disResp.ReadEnvelope();
        Assert.Equal((int)ErrorCode.OAuthProviderDisabled, disEnv.GetProperty("code").GetInt32());
        Assert.False(await customSessions.IsActiveAsync(disabledSessionId));
    }

    [Fact]
    public async Task LoginByExternalIdentityAsync_on_login_succeeded_failure_revokes_session_even_with_legacy_token_provider()
    {
        var identity = new ExternalIdentity("test", "sub-post-login-fail-cleanup");
        using var f = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(identity));
                s.Replace(ServiceDescriptor.Singleton<ITokenProvider, LegacyCustomTokenProvider>());
                s.Replace(ServiceDescriptor.Scoped<IAuthService, FailingOnLoginSucceededAuthService>());
            },
        };

        using var scope = f.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var user = await InsertUserAsync(sp, "post-login-fail-user");
        await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identity);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sp.GetRequiredService<IAuthService>().LoginByExternalIdentityAsync(identity));

        var session = await sp.GetRequiredService<ISqlSugarClient>().Queryable<SysSession>()
            .Where(s => s.UserId == user.Id).FirstAsync();
        Assert.NotNull(session);
        Assert.NotNull(session!.RevokedAt);
        Assert.False(await sp.GetRequiredService<ISessionService>().IsActiveAsync(session.SessionId));
    }

    [Fact]
    public async Task AllowOutputTokenReplacement_with_custom_session_service_without_refresh_binding_rejects_replaced_tokens()
    {
        var identity = new ExternalIdentity("test", "sub-custom-sess-replace-reject");
        var customSessions = new CustomInMemorySessionService();
        var hook = new ExternalExchangeHookController();

        using var f = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.AddSingleton(hook);
                s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(identity));
                s.Replace(ServiceDescriptor.Singleton<ISessionService>(customSessions));
                s.Replace(ServiceDescriptor.Scoped<IAuthService, HookableExternalExchangeAuthService>());
                s.Replace(ServiceDescriptor.Scoped<IExternalAuthTicketService, ReplacingAllowedTicketService>());
            },
        };

        string ticket;
        string originalSid;
        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var user = await InsertUserAsync(sp, "custom-replace-reject-user");
            await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identity);

            var output = await sp.GetRequiredService<IAuthService>().LoginByExternalIdentityAsync(identity);
            ticket = await sp.GetRequiredService<IExternalAuthTicketService>()
                .IssueAsync("test", output, TimeSpan.FromMinutes(2));
            originalSid = Assert.Single(customSessions.OpenedSessionIds);
            Assert.True(await customSessions.IsActiveAsync(originalSid));

            hook.OnExchange = t => t.Output with
            {
                AccessToken = "replaced-acc-" + Guid.NewGuid().ToString("N"),
                RefreshToken = "replaced-ref-" + Guid.NewGuid().ToString("N"),
            };
        }

        var client = f.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var resp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket });
        var env = await resp.ReadEnvelope();
        Assert.Equal((int)ErrorCode.TokenInvalid, env.GetProperty("code").GetInt32());
        AssertNoAuthCookiesIssued(resp);
        Assert.False(await customSessions.IsActiveAsync(originalSid));
    }

    [Fact]
    public async Task Custom_session_service_with_legacy_token_provider_preserves_session_tracking_and_revocation()
    {
        var identity = new ExternalIdentity("test", "sub-custom-sess-legacy-tok");
        var customSessions = new CustomInMemorySessionService();

        using var f = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(identity));
                s.Replace(ServiceDescriptor.Singleton<ISessionService>(customSessions));
                s.Replace(ServiceDescriptor.Singleton<ITokenProvider, LegacyCustomTokenProvider>());
            },
        };

        string validTicket;
        string revokedTicket;
        string disabledProvTicket;
        string sid1;
        string sid2;
        string sid3;
        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var user = await InsertUserAsync(sp, "custom-legacy-tok-user");
            await sp.GetRequiredService<ISysUserExternalService>().BindAsync(user.Id, identity);
            var authSvc = sp.GetRequiredService<IAuthService>();
            var ticketSvc = sp.GetRequiredService<IExternalAuthTicketService>();

            var output1 = await authSvc.LoginByExternalIdentityAsync(identity);
            validTicket = await ticketSvc.IssueAsync("test", output1, TimeSpan.FromMinutes(2));
            sid1 = customSessions.OpenedSessionIds[0];

            var output2 = await authSvc.LoginByExternalIdentityAsync(identity);
            revokedTicket = await ticketSvc.IssueAsync("test", output2, TimeSpan.FromMinutes(2));
            sid2 = customSessions.OpenedSessionIds[1];
            await customSessions.RevokeAsync(sid2);

            var output3 = await authSvc.LoginByExternalIdentityAsync(identity);
            disabledProvTicket = await ticketSvc.IssueAsync("test", output3, TimeSpan.FromMinutes(2));
            sid3 = customSessions.OpenedSessionIds[2];
        }

        var client = f.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        var okResp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket = validTicket });
        var okEnv = await okResp.ReadEnvelope();
        Assert.Equal(0, okEnv.GetProperty("code").GetInt32());
        Assert.True(await customSessions.IsActiveAsync(sid1));

        var revResp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket = revokedTicket });
        var revEnv = await revResp.ReadEnvelope();
        Assert.Equal((int)ErrorCode.TokenInvalid, revEnv.GetProperty("code").GetInt32());
        AssertNoAuthCookiesIssued(revResp);

        using (var scope = f.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IConfigService>().SaveValuesAsync(
                [new ConfigBatchItem { ConfigKey = "sys.externalauth.test.enabled", ConfigValue = "false" }]);
        }

        var disResp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket = disabledProvTicket });
        var disEnv = await disResp.ReadEnvelope();
        Assert.Equal((int)ErrorCode.OAuthProviderDisabled, disEnv.GetProperty("code").GetInt32());
        AssertNoAuthCookiesIssued(disResp);
        Assert.False(await customSessions.IsActiveAsync(sid3));

        // 4) 进入 IssueAsync 前取消请求（未落票据）：通过追踪器仍可反查并撤销已开出的自定义会话
        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            await sp.GetRequiredService<IConfigService>().SaveValuesAsync(
                [new ConfigBatchItem { ConfigKey = "sys.externalauth.test.enabled", ConfigValue = "true" }]);
            var authSvc = sp.GetRequiredService<IAuthService>();
            var ticketSvc = sp.GetRequiredService<IExternalAuthTicketService>();

            var output4 = await authSvc.LoginByExternalIdentityAsync(identity);
            var sid4 = customSessions.OpenedSessionIds[3];
            Assert.True(await customSessions.IsActiveAsync(sid4));

            using var canceledCts = new CancellationTokenSource();
            canceledCts.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                ticketSvc.IssueAsync("test", output4, TimeSpan.FromMinutes(2), canceledCts.Token));
            Assert.False(await customSessions.IsActiveAsync(sid4));
        }
    }

    [Fact]
    public async Task ConfigService_subclass_overriding_GetValueByKeyAsync_is_respected_by_external_provider_check()
    {
        var identity = new ExternalIdentity("test", "sub-cfg-subclass-override");
        using var f = new AdminAppFactory
        {
            Overrides = s =>
            {
                s.AddSingleton<IExternalAuthProvider>(new FakeExternalAuthProvider(identity));
                s.Replace(ServiceDescriptor.Scoped<IConfigService, OverrideGetValueConfigService>());
            },
        };

        string ticket;
        using (var scope = f.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var user = await InsertUserAsync(sp, "cfg-override-user");
            var ext = sp.GetRequiredService<ISysUserExternalService>();
            await ext.BindAsync(user.Id, identity);
            var output = await sp.GetRequiredService<IAuthService>().LoginByExternalIdentityAsync(identity);
            ticket = await sp.GetRequiredService<IExternalAuthTicketService>()
                .IssueAsync("test", output, TimeSpan.FromMinutes(2));

            // 库中无此配置行，但 ConfigService 子类覆写 GetValueByKeyAsync 返回 "false"；
            // GetFreshValueByKeyAsync 必须尊重子类覆写而非绕回基类读库返回 null（缺省启用）。
            Assert.False(await ext.IsEnabledAsync("test"));
        }

        var client = f.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var resp = await client.PostJson("/api/v1/auth/external/exchange", new { ticket });
        var env = await resp.ReadEnvelope();
        Assert.Equal((int)ErrorCode.OAuthProviderDisabled, env.GetProperty("code").GetInt32());
        AssertNoAuthCookiesIssued(resp);
    }

    private sealed class OverrideGetValueConfigService(
        IRepository<SysConfig> configs,
        ICacheProvider cache,
        AdminCacheOptions cacheOptions,
        IEventBus events)
        : ConfigService(configs, cache, cacheOptions, events)
    {
        public override Task<string?> GetValueByKeyAsync(string key) =>
            string.Equals(key, "sys.externalauth.test.enabled", StringComparison.Ordinal)
                ? Task.FromResult<string?>("false")
                : base.GetValueByKeyAsync(key);
    }

    private sealed class SessionFailureControl
    {
        public string? FailOnSessionId { get; set; }
        public bool MarkRevokedInDbBeforeThrow { get; set; }
    }

    private sealed class ControllableEnforceSessionService(
        IRepository<SysSession> sessions,
        IRepository<SysRefreshToken> refreshTokens,
        IRepository<SysUser> users,
        ITokenProvider? tokens,
        ICacheProvider cache,
        AdminSecurityOptions security,
        ISecurityPolicyProvider policy,
        ICurrentUser currentUser,
        TimeProvider time,
        SessionFailureControl control,
        IServiceScopeFactory scopeFactory,
        IRealtimePublisher? realtime = null,
        ISessionActivityTracker? activity = null,
        IReauthService? reauth = null)
        : SessionService(sessions, refreshTokens, users, tokens, cache, security, policy, currentUser, time, realtime, activity, reauth)
    {
        public override Task RevokeAsync(string sessionId)
        {
            if (string.Equals(sessionId, control.FailOnSessionId, StringComparison.Ordinal))
                return Task.FromException(new InvalidOperationException("enforce-revoke-db-failed"));

            return base.RevokeAsync(sessionId);
        }

        protected override async Task<bool> AnySessionActiveAsync(IReadOnlyCollection<string> sessionIds)
        {
            if (control.MarkRevokedInDbBeforeThrow
                && control.FailOnSessionId is { } targetSid
                && sessionIds.Contains(targetSid))
            {
                // 外层尝试事务已回滚释放连接锁；模拟并发请求 A 在独立作用域下已将旧会话提交吊销，随后执行真实库查询。
                using var concurrentScope = scopeFactory.CreateScope();
                var concurrentDb = concurrentScope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
                await concurrentDb.Updateable<SysSession>()
                    .SetColumns(s => s.RevokedAt == DateTime.UtcNow)
                    .Where(s => s.SessionId == targetSid && s.RevokedAt == null)
                    .ExecuteCommandAsync();
            }

            return await base.AnySessionActiveAsync(sessionIds);
        }
    }

    private sealed class ExternalExchangeHookController
    {
        public Func<ExternalAuthTicket, LoginOutput>? OnExchange { get; set; }
    }

    private sealed class HookableExternalExchangeAuthService(
        IRepository<SysUser> users,
        IPasswordHasher hasher,
        ITokenProvider tokens,
        ISessionService sessions,
        ILogService logService,
        ILoginLockService loginLock,
        ICaptchaService captcha,
        ISecurityPolicyProvider policy,
        ISmsOtpService smsOtp,
        ExternalExchangeHookController hook,
        IEnumerable<IExternalAuthProvider>? externalProviders = null,
        ISysUserExternalService? externalBindings = null,
        IRbacService? rbac = null,
        TimeProvider? time = null,
        IMfaPolicyService? mfaPolicy = null,
        IMfaChallengeService? mfaChallenge = null,
        AdminSecurityOptions? security = null)
        : AuthService(users, hasher, tokens, sessions, logService, loginLock, captcha, policy, smsOtp,
            externalProviders, externalBindings, rbac, time, mfaPolicy, mfaChallenge, security)
    {
        public override Task<LoginOutput> CompleteExternalTicketExchangeAsync(
            ExternalAuthTicket ticket,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(hook.OnExchange is null ? ticket.Output : hook.OnExchange(ticket));
    }

    private sealed class BlockingExternalExchangeAuthService(
        IRepository<SysUser> users,
        IPasswordHasher hasher,
        ITokenProvider tokens,
        ISessionService sessions,
        ILogService logService,
        ILoginLockService loginLock,
        ICaptchaService captcha,
        ISecurityPolicyProvider policy,
        ISmsOtpService smsOtp,
        IEnumerable<IExternalAuthProvider>? externalProviders = null,
        ISysUserExternalService? externalBindings = null,
        IRbacService? rbac = null,
        TimeProvider? time = null,
        IMfaPolicyService? mfaPolicy = null,
        IMfaChallengeService? mfaChallenge = null,
        AdminSecurityOptions? security = null)
        : AuthService(users, hasher, tokens, sessions, logService, loginLock, captcha, policy, smsOtp,
            externalProviders, externalBindings, rbac, time, mfaPolicy, mfaChallenge, security)
    {
        public override Task<LoginOutput> CompleteExternalTicketExchangeAsync(
            ExternalAuthTicket ticket,
            CancellationToken cancellationToken = default) =>
            throw new AdminException(ErrorCode.NoPermission);
    }

    private sealed class DenyingTicketService : IExternalAuthTicketService
    {
        public Task<string> IssueAsync(string provider, LoginOutput output, TimeSpan ttl, CancellationToken cancellationToken = default) =>
            Task.FromResult("denied");

        public Task<LoginOutput> ExchangeAsync(string ticket, CancellationToken cancellationToken = default) =>
            throw new AdminException(ErrorCode.NoPermission);
    }

    private sealed class LegacyAllowedTicketService(
        ICacheProvider cache,
        IEnumerable<IExternalAuthProvider> externalProviders,
        ISysUserExternalService externalBindings,
        IRepository<SysUser> users,
        ISessionService sessions,
        IRepository<SysRefreshToken> refreshTokens,
        IAuthService auth)
        : ExternalAuthTicketService(cache, externalProviders, externalBindings, users, sessions, refreshTokens, auth)
    {
        protected override bool AllowLegacyTicketWithoutProvider => true;
    }

    private sealed class ReplacingAllowedTicketService(
        ICacheProvider cache,
        IEnumerable<IExternalAuthProvider> externalProviders,
        ISysUserExternalService externalBindings,
        IRepository<SysUser> users,
        ISessionService sessions,
        IRepository<SysRefreshToken> refreshTokens,
        IAuthService auth,
        TimeProvider? time = null,
        ITokenProvider? tokens = null)
        : ExternalAuthTicketService(cache, externalProviders, externalBindings, users, sessions, refreshTokens, auth, time, tokens)
    {
        protected override bool AllowOutputTokenReplacement => true;
    }

    private sealed class FailingSetTicketCacheProvider : ICacheProvider
    {
        private static readonly string TicketPrefix = CacheKeys.OAuthTicket("");
        private readonly Dictionary<string, object?> _store = new(StringComparer.Ordinal);
        private readonly object _lock = new();
        public bool FailOnTicketSet { get; set; }

        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
        {
            lock (_lock) return Task.FromResult(_store.TryGetValue(key, out var v) ? (T?)v : default);
        }

        public Task SetAsync<T>(string key, T value, TimeSpan? expiry = null, CancellationToken cancellationToken = default)
        {
            if (FailOnTicketSet && key.StartsWith(TicketPrefix, StringComparison.Ordinal))
                return Task.FromException(new InvalidOperationException("cache-set-failed"));
            lock (_lock) _store[key] = value;
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
        {
            lock (_lock) _store.Remove(key);
            return Task.CompletedTask;
        }

        public Task<long> IncrementAsync(string key, TimeSpan? expiry = null, CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                var next = (_store.TryGetValue(key, out var v) && v is long l ? l : 0L) + 1;
                _store[key] = next;
                return Task.FromResult(next);
            }
        }

        public Task<T?> GetAndRemoveAsync<T>(string key, CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                if (!_store.Remove(key, out var v)) return Task.FromResult<T?>(default);
                return Task.FromResult((T?)v);
            }
        }
    }

    private sealed class JsonSimulatingCacheProvider : ICacheProvider
    {
        private readonly Dictionary<string, string> _store = new(StringComparer.Ordinal);
        private readonly object _lock = new();

        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                if (!_store.TryGetValue(key, out var json)) return Task.FromResult<T?>(default);
                return Task.FromResult(System.Text.Json.JsonSerializer.Deserialize<T>(json));
            }
        }

        public Task SetAsync<T>(string key, T value, TimeSpan? expiry = null, CancellationToken cancellationToken = default)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(value);
            lock (_lock) _store[key] = json;
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
        {
            lock (_lock) _store.Remove(key);
            return Task.CompletedTask;
        }

        public Task<long> IncrementAsync(string key, TimeSpan? expiry = null, CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                var next = (_store.TryGetValue(key, out var json) ? long.Parse(json) : 0L) + 1;
                _store[key] = next.ToString();
                return Task.FromResult(next);
            }
        }

        public Task<T?> GetAndRemoveAsync<T>(string key, CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                if (!_store.Remove(key, out var json)) return Task.FromResult<T?>(default);
                return Task.FromResult(System.Text.Json.JsonSerializer.Deserialize<T>(json));
            }
        }
    }

    private sealed class LegacyCustomTokenProvider : ITokenProvider
    {
        public TokenPair Create(TokenSubject subject) =>
            new(
                AccessToken: $"legacy-custom-acc:{subject.UserId}:{subject.SessionId}:{Guid.NewGuid():N}",
                ExpiresAt: DateTimeOffset.UtcNow.AddMinutes(30),
                RefreshToken: $"legacy-custom-ref:{subject.UserId}:{subject.SessionId}:{Guid.NewGuid():N}",
                RefreshExpiresAt: DateTimeOffset.UtcNow.AddDays(1));
    }

    private sealed class FailingSessionSetCacheProvider : ICacheProvider
    {
        private readonly Dictionary<string, object?> _store = new(StringComparer.Ordinal);
        private readonly object _lock = new();
        public bool FailOnSessionSet { get; set; }
        public string? FailOnRemoveKey { get; set; }

        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
        {
            lock (_lock) return Task.FromResult(_store.TryGetValue(key, out var v) ? (T?)v : default);
        }

        public Task SetAsync<T>(string key, T value, TimeSpan? expiry = null, CancellationToken cancellationToken = default)
        {
            if (FailOnSessionSet && key.StartsWith("session:", StringComparison.Ordinal))
                return Task.FromException(new InvalidOperationException("session-cache-set-failed"));
            lock (_lock) _store[key] = value;
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
        {
            if (string.Equals(key, FailOnRemoveKey, StringComparison.Ordinal))
                return Task.FromException(new InvalidOperationException("session-cache-remove-failed"));
            lock (_lock) _store.Remove(key);
            return Task.CompletedTask;
        }

        public Task<long> IncrementAsync(string key, TimeSpan? expiry = null, CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                var next = (_store.TryGetValue(key, out var v) && v is long l ? l : 0L) + 1;
                _store[key] = next;
                return Task.FromResult(next);
            }
        }

        public Task<T?> GetAndRemoveAsync<T>(string key, CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                if (!_store.Remove(key, out var v)) return Task.FromResult<T?>(default);
                return Task.FromResult((T?)v);
            }
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class CustomInMemorySessionService : ISessionService
    {
        private readonly Dictionary<string, (long UserId, bool Active)> _sessions = new(StringComparer.Ordinal);
        private readonly object _lock = new();
        public List<string> OpenedSessionIds { get; } = [];

        public Task OpenAsync(SysUser user, string sessionId, TokenPair pair)
        {
            lock (_lock)
            {
                _sessions[sessionId] = (user.Id, true);
                OpenedSessionIds.Add(sessionId);
            }
            return Task.CompletedTask;
        }

        public Task<bool> IsActiveAsync(string sessionId)
        {
            lock (_lock) return Task.FromResult(_sessions.TryGetValue(sessionId, out var entry) && entry.Active);
        }

        public Task<RefreshedSession> RefreshAsync(string refreshToken) =>
            throw new NotSupportedException();

        public Task RevokeAsync(string sessionId)
        {
            lock (_lock)
            {
                if (_sessions.TryGetValue(sessionId, out var entry))
                    _sessions[sessionId] = (entry.UserId, false);
            }
            return Task.CompletedTask;
        }

        public Task RevokeAllForUserAsync(long userId)
        {
            lock (_lock)
            {
                foreach (var kv in _sessions.Where(x => x.Value.UserId == userId).ToList())
                    _sessions[kv.Key] = (userId, false);
            }
            return Task.CompletedTask;
        }

        public Task<PagedList<OnlineSessionItem>> ListOnlineAsync(SessionPageInput input) =>
            Task.FromResult(new PagedList<OnlineSessionItem> { Total = 0, Items = [] });
    }

    private sealed class FailingOnLoginSucceededAuthService(
        IRepository<SysUser> users,
        IPasswordHasher hasher,
        ITokenProvider tokens,
        ISessionService sessions,
        ILogService logService,
        ILoginLockService loginLock,
        ICaptchaService captcha,
        ISecurityPolicyProvider policy,
        ISmsOtpService smsOtp,
        IEnumerable<IExternalAuthProvider>? externalProviders = null,
        ISysUserExternalService? externalBindings = null,
        IRbacService? rbac = null,
        TimeProvider? time = null,
        IMfaPolicyService? mfaPolicy = null,
        IMfaChallengeService? mfaChallenge = null,
        AdminSecurityOptions? security = null)
        : AuthService(users, hasher, tokens, sessions, logService, loginLock, captcha, policy, smsOtp,
            externalProviders, externalBindings, rbac, time, mfaPolicy, mfaChallenge, security)
    {
        protected override Task OnLoginSucceededAsync(SysUser user, TokenPair pair) =>
            throw new InvalidOperationException("post-login-hook-failed");
    }
}
