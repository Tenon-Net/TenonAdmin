using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TenonAdmin.Core;

namespace TenonAdmin.Auth.Feishu;

/// <summary>
/// 飞书外部登录 provider（可选卫星包）。采用飞书 OAuth2 授权码流程：
/// 构造授权 URL → 回调带 <c>code</c> → POST <c>/open-apis/authen/v2/oauth/token</c> 换取
/// <c>user_access_token</c> → GET <c>/open-apis/authen/v1/user_info</c> 提取 <c>union_id</c>
/// （或回退 <c>open_id</c>）作为外部身份 <see cref="ExternalIdentity.Subject"/>。
/// <para><see cref="HttpClient"/> 由 DI 注入,便于测试替身与生命周期管理；网络与解析类异常统一映射为
/// <see cref="ErrorCode.OAuthExchangeFailed"/>。</para>
/// </summary>
public class FeishuExternalAuthProvider : IExternalAuthProvider
{
    public const string FixedCode = "feishu";
    public const string HttpClientName = "TenonAdmin.Auth.Feishu";
    public const string DefaultAuthorizeEndpoint = "https://accounts.feishu.cn/open-apis/authen/v1/authorize";
    public const string DefaultApiBaseUrl = "https://open.feishu.cn";

    private readonly FeishuAuthOptions _options;
    private readonly HttpClient _http;
    private readonly ILogger<FeishuExternalAuthProvider> _logger;
    private readonly string _authorizeEndpoint;
    private readonly string _apiBaseUrl;

    public FeishuExternalAuthProvider(
        FeishuAuthOptions options,
        HttpClient http,
        ILogger<FeishuExternalAuthProvider> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(logger);

        _options = options;
        _http = http;
        _logger = logger;
        _authorizeEndpoint = options.ResolveAuthorizeEndpoint().GetLeftPart(UriPartial.Path);
        _apiBaseUrl = options.ResolveApiBaseUrl();
    }

    /// <inheritdoc />
    public string Code => FixedCode;

    /// <inheritdoc />
    public string DisplayName =>
        string.IsNullOrWhiteSpace(_options.DisplayName) ? "飞书" : _options.DisplayName.Trim();

    /// <inheritdoc />
    public string? Icon => _options.Icon;

    /// <inheritdoc />
    public virtual Task<string> BuildAuthorizeUrlAsync(ExternalAuthorizeRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var sb = new StringBuilder(_authorizeEndpoint)
            .Append("?client_id=").Append(Uri.EscapeDataString(_options.AppId.Trim()))
            .Append("&redirect_uri=").Append(Uri.EscapeDataString(request.RedirectUri))
            .Append("&response_type=code")
            .Append("&state=").Append(Uri.EscapeDataString(request.State));

        if (!string.IsNullOrWhiteSpace(_options.Scope))
            sb.Append("&scope=").Append(Uri.EscapeDataString(_options.Scope.Trim()));

        return Task.FromResult(sb.ToString());
    }

    /// <inheritdoc />
    public virtual async Task<ExternalIdentity> ExchangeAsync(ExternalExchangeRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            var accessToken = await ExchangeCodeAsync(request.Code, request.RedirectUri, cancellationToken);
            return await FetchUserInfoAsync(accessToken, cancellationToken);
        }
        catch (AdminException)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException
                                       or InvalidOperationException or FormatException or OverflowException or ArgumentException)
        {
            // 不记录密钥、授权码、令牌或原始响应体；仅记录异常类型并统一返回 OAuth 交换失败
            _logger.LogWarning(ex, "Feishu OAuth exchange failed ({Type})", ex.GetType().Name);
            throw new AdminException(ErrorCode.OAuthExchangeFailed);
        }
    }

    /// <summary>授权码换取用户 <c>access_token</c>（飞书 <c>/open-apis/authen/v2/oauth/token</c>）。</summary>
    protected virtual async Task<string> ExchangeCodeAsync(string code, string redirectUri, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(new
        {
            grant_type = "authorization_code",
            client_id = _options.AppId.Trim(),
            client_secret = _options.AppSecret,
            code,
            redirect_uri = redirectUri,
        });

        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync($"{_apiBaseUrl}/open-apis/authen/v2/oauth/token", content, cancellationToken);
        var body = await resp.Content.ReadAsStringAsync(cancellationToken);
        if (!resp.IsSuccessStatusCode)
        {
            _logger.LogWarning("Feishu token HTTP {Status}", (int)resp.StatusCode);
            throw new AdminException(ErrorCode.OAuthExchangeFailed);
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            _logger.LogWarning("Feishu token payload is not a JSON object");
            throw new AdminException(ErrorCode.OAuthExchangeFailed);
        }

        if (root.TryGetProperty("code", out var codeEl))
        {
            if (codeEl.ValueKind != JsonValueKind.Number || !codeEl.TryGetInt32(out var apiCode) || apiCode != 0)
            {
                _logger.LogWarning("Feishu token rejected with code={Code}",
                    codeEl.ValueKind == JsonValueKind.Number ? codeEl.ToString() : codeEl.ValueKind.ToString());
                throw new AdminException(ErrorCode.OAuthExchangeFailed);
            }
        }

        if (root.TryGetProperty("error", out var errorEl)
            && errorEl.ValueKind != JsonValueKind.Null
            && (errorEl.ValueKind != JsonValueKind.String || !string.IsNullOrWhiteSpace(errorEl.GetString())))
        {
            _logger.LogWarning("Feishu token error={Error}",
                errorEl.ValueKind == JsonValueKind.String ? errorEl.GetString() : errorEl.ValueKind.ToString());
            throw new AdminException(ErrorCode.OAuthExchangeFailed);
        }

        var token = NonEmptyStringProp(root, "access_token");
        if (string.IsNullOrEmpty(token))
        {
            _logger.LogWarning("Feishu token response missing access_token");
            throw new AdminException(ErrorCode.OAuthExchangeFailed);
        }

        return token;
    }

    /// <summary>凭 <c>user_access_token</c> 拉取登录用户信息（飞书 <c>/open-apis/authen/v1/user_info</c>）。</summary>
    protected virtual async Task<ExternalIdentity> FetchUserInfoAsync(string accessToken, CancellationToken cancellationToken)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{_apiBaseUrl}/open-apis/authen/v1/user_info");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var resp = await _http.SendAsync(req, cancellationToken);
        var body = await resp.Content.ReadAsStringAsync(cancellationToken);
        if (!resp.IsSuccessStatusCode)
        {
            _logger.LogWarning("Feishu user_info HTTP {Status}", (int)resp.StatusCode);
            throw new AdminException(ErrorCode.OAuthExchangeFailed);
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            _logger.LogWarning("Feishu user_info payload is not a JSON object");
            throw new AdminException(ErrorCode.OAuthExchangeFailed);
        }

        if (!root.TryGetProperty("code", out var codeEl)
            || codeEl.ValueKind != JsonValueKind.Number
            || !codeEl.TryGetInt32(out var apiCode)
            || apiCode != 0)
        {
            _logger.LogWarning("Feishu user_info rejected with code={Code}",
                root.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number ? c.ToString() : "invalid");
            throw new AdminException(ErrorCode.OAuthExchangeFailed);
        }

        if (!root.TryGetProperty("data", out var dataEl) || dataEl.ValueKind != JsonValueKind.Object)
        {
            _logger.LogWarning("Feishu user_info missing data object");
            throw new AdminException(ErrorCode.OAuthExchangeFailed);
        }

        var subject = NonEmptyStringProp(dataEl, "union_id") ?? NonEmptyStringProp(dataEl, "open_id");
        if (string.IsNullOrEmpty(subject))
        {
            _logger.LogWarning("Feishu user_info missing union_id and open_id");
            throw new AdminException(ErrorCode.OAuthExchangeFailed);
        }

        var displayName = NonEmptyStringProp(dataEl, "name") ?? NonEmptyStringProp(dataEl, "en_name");
        var email = NonEmptyStringProp(dataEl, "email") ?? NonEmptyStringProp(dataEl, "enterprise_email");
        var phone = NonEmptyStringProp(dataEl, "mobile");

        return new ExternalIdentity(FixedCode, subject, displayName, email, phone);
    }

    private static string? NonEmptyStringProp(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            return null;
        var text = value.GetString()?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }
}
