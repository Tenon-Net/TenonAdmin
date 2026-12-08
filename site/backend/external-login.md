# External Login (SSO)

TenonAdmin includes built-in standard OIDC single sign-on plus five official provider packages: `TenonAdmin.Auth.WeCom` (WeCom), `TenonAdmin.Auth.DingTalk` (DingTalk), `TenonAdmin.Auth.GitHub` (GitHub), `TenonAdmin.Auth.WeChat` (WeChat Open Platform), and `TenonAdmin.Auth.Feishu` (Feishu & Lark). For security, external accounts do not automatically create local users on first login—an administrator creates the local account first and the user binds it. If your enterprise identity provider already governs employee onboarding and offboarding, you can enable auto-provisioning per provider in system configuration.

## Supported Providers & Registration

The six external login providers are delivered as one built-in implementation plus five optional vendor packages:

| Provider `Code` | Package | Config Section | Use Case |
| --- | --- | --- | --- |
| Custom (default `oidc`) | Built-in (`TenonAdmin.AspNetCore`) | `TenonAdmin:ExternalAuth:Oidc` | Standard OIDC: Keycloak, Microsoft Entra, Authing, Auth0, etc. |
| `wecom` | `TenonAdmin.Auth.WeCom` | `TenonAdmin:ExternalAuth:WeCom` | WeCom desktop QR code and web OAuth login |
| `dingtalk` | `TenonAdmin.Auth.DingTalk` | `TenonAdmin:ExternalAuth:DingTalk` | DingTalk desktop QR code and web OAuth login |
| `github` | `TenonAdmin.Auth.GitHub` | `TenonAdmin:ExternalAuth:GitHub` | GitHub OAuth App login |
| `wechat` | `TenonAdmin.Auth.WeChat` | `TenonAdmin:ExternalAuth:WeChat` | WeChat Open Platform web app QR code login |
| `feishu` | `TenonAdmin.Auth.Feishu` | `TenonAdmin:ExternalAuth:Feishu` | Feishu and international Lark OAuth2 code flow login |

Built-in OIDC reuses ASP.NET Core's `Microsoft.IdentityModel.*` stack for discovery document fetching, JWKS retrieval, and `id_token` signature validation. All five vendor packages depend only on `TenonAdmin.Core` and `Microsoft.*`, talking to provider APIs over standard `HttpClient` without extra vendor SDKs.

Install only the vendor packages you actually need and call their registration methods in `Program.cs` **before** `AddTenonAdmin()`. Each package coexists with built-in OIDC by its `Code`. If the corresponding app identifier (`CorpId`, `AppKey`, `ClientId`, or `AppId`) is left empty in config, registration skips cleanly so no broken buttons appear on the login page:

```csharp
var builder = WebApplication.CreateBuilder(args);

// Register only the installed external login packages (must come before AddTenonAdmin)
builder.Services.AddTenonAdminWeComAuth(builder.Configuration);
builder.Services.AddTenonAdminDingTalkAuth(builder.Configuration);
builder.Services.AddTenonAdminGitHubAuth(builder.Configuration);
builder.Services.AddTenonAdminWeChatAuth(builder.Configuration);
builder.Services.AddTenonAdminFeishuAuth(builder.Configuration);

builder.Services.AddTenonAdmin(builder.Configuration);

var app = builder.Build();
app.MapTenonAdmin();
app.Run();
```

## Configuration: Separating Credentials from Runtime Policies

To keep client secrets out of application database tables, external login splits configuration into deployment-time connection credentials and runtime operational policies.

### 1. Connection Credentials (`appsettings.json`)

The callback base URL, frontend result path, and provider client credentials come from `appsettings.json` or environment variables. Secrets stay strictly server-side and are never exposed to the browser:

```jsonc
{
  "TenonAdmin": {
    "ExternalAuth": {
      "CallbackBaseUrl": "https://admin.example.com",
      "FrontendResultPath": "/oauth/callback",
      "Oidc": [
        {
          "Code": "keycloak",
          "DisplayName": "Corporate SSO",
          "Icon": "ph:shield-check-duotone",
          "Authority": "https://sso.example.com/realms/corp",
          "ClientId": "tenon-admin",
          "ClientSecret": "your-oidc-client-secret",
          "Scopes": "openid profile email",
          "UsePkce": true
        }
      ],
      "WeCom": {
        "Code": "wecom",
        "DisplayName": "WeCom",
        "Icon": "ph:qr-code-duotone",
        "CorpId": "wwxxxxxxxxxxxxxxxx",
        "AgentId": "1000002",
        "CorpSecret": "your-wecom-corp-secret"
      },
      "DingTalk": {
        "Code": "dingtalk",
        "DisplayName": "DingTalk",
        "Icon": "ph:qr-code-duotone",
        "AppKey": "dingxxxxxxxxxxxxxxxx",
        "AppSecret": "your-dingtalk-app-secret"
      },
      "GitHub": {
        "DisplayName": "GitHub",
        "Icon": "mdi:github",
        "ClientId": "Ov23liXXXXXXXXXXXXXX",
        "ClientSecret": "your-github-client-secret"
      },
      "WeChat": {
        "DisplayName": "WeChat",
        "Icon": "ic:baseline-wechat",
        "AppId": "wxxxxxxxxxxxxxxxxx",
        "AppSecret": "your-wechat-app-secret"
      },
      "Feishu": {
        "DisplayName": "Feishu",
        "AppId": "cli_xxxxxxxxxxxxxxxx",
        "AppSecret": "your-feishu-app-secret"
      }
    }
  }
}
```

Configuration notes:

- **`CallbackBaseUrl`**: Public base URL of the backend used to assemble the `redirect_uri` sent to identity providers. If omitted, it is inferred from the incoming request; always set it explicitly behind a reverse proxy so an internal host address does not cause redirect URI mismatches.
- **`FrontendResultPath`**: Frontend route redirected to after callback processing; defaults to `/oauth/callback`.
- **HTTPS requirement in Production**: Built-in OIDC allows `http://` discovery endpoints only in Development and enforces `https://` in Production.
- **Fixed codes and international endpoints**: `GitHub` always uses `github`, `WeChat` always uses `wechat`, and `Feishu` always uses `feishu` (with `AuthorizeEndpoint` and `ApiBaseUrl` configurable for international Lark deployments); `Oidc`, `WeCom`, and `DingTalk` allow customizing `Code`.

### 2. Runtime Policies (`sys_config`)

Whether a provider is visible on the login screen, whether first-time login auto-provisions accounts, and which default roles/organization new users receive live in `sys_config` and take effect immediately when edited in the admin UI. Keys are scoped by provider `code`:

| Config Key | Default | Description |
| --- | --- | --- |
| `sys.externalauth.{code}.enabled` | Enabled | Controls whether the provider appears on the login page and accepts auth requests |
| `sys.externalauth.{code}.provisioning` | Deny | Whether to auto-create a local account when no binding exists on first login |
| `sys.externalauth.{code}.defaultRoleIds` | Empty | Default role ID list assigned to auto-provisioned accounts |
| `sys.externalauth.{code}.defaultOrgId` | Empty | Default organization ID assigned to auto-provisioned accounts |

When no `sys_config` keys are set, the default behavior is "provider enabled + auto-provisioning denied." All keys are read centrally by `ISysUserExternalService`.

## Provisioning & Account Binding Policies

The `sys_user_external` table maps external identities to local users via a unique index on `(Provider, Subject)`. When an external user signs in for the first time without an existing binding, behavior follows the provider's `provisioning` setting:

- **Deny auto-provisioning (default, recommended)**: Returns `OAuthAccountNotBound` (`40016`). An administrator creates the local user with roles and organization first, and the user binds their external identity from their profile page. This prevents unknown external accounts from entering the admin panel unexpectedly.
- **Allow auto-provisioning (JIT)**: Automatically creates a local user with a random placeholder password (without forcing a password change) and assigns the roles and organization from `defaultRoleIds` and `defaultOrgId`. **Enable this only when your identity provider already manages employee onboarding, offboarding, and org governance.** Always configure default roles and organization beforehand and test the resulting permissions with a fresh test account.

The method that resolves an external identity to a local user is `virtual`. If you need custom matching logic—such as automatically linking to an existing local account by corporate email—subclass the service and override that step instead of editing kernel source code.

## Complete Login Flow & Endpoint Reference

All external login endpoints are mounted under `/api/v1/auth/external`:

| Endpoint | Auth Requirement | Purpose |
| --- | --- | --- |
| `GET /api/v1/auth/external/providers` | Anonymous | Lists currently enabled providers (`code`, display name, and icon only—no secrets) for login buttons |
| `GET /api/v1/auth/external/providers/all` | Role permission | Admin view of all registered providers and their enabled status |
| `GET /api/v1/auth/external/{provider}/authorize` | Anonymous | Generates one-time `state` and validation parameters, then 302-redirects to the provider's consent screen |
| `GET /api/v1/auth/external/{provider}/callback` | Anonymous | Handles the provider callback, validates identity, issues a one-time ticket, and 302-redirects to the frontend result page |
| `POST /api/v1/auth/external/exchange` | Anonymous | Exchanges the one-time `ticket` from the frontend result page for standard auth tokens |
| `GET /api/v1/auth/external/bindings` | Active session | Lists external accounts bound to the currently signed-in user |
| `POST /api/v1/auth/external/{provider}/bind` | Active session | Starts binding an external account for the currently signed-in user |

### Redirect & Ticket Exchange Example

Both `authorize` and `callback` are full-page browser redirects—**do not call them with `fetch` or Axios**. The complete flow runs as follows:

1. Clicking an external login button navigates the browser directly to `/api/v1/auth/external/{provider}/authorize`.
2. The backend generates a one-time `state`, saves it to cache, sets a login-CSRF binding cookie, and responds with a 302 redirect to the identity provider's authorization page.
3. After the user approves access, the provider redirects back to `/api/v1/auth/external/{provider}/callback`. The backend atomically reads and deletes `state` via `cache.GetAndRemoveAsync`, verifies the browser binding cookie, exchanges the external identity, resolves the local `SysUser`, and calls `AuthService.CreateTokenAsync` to create the session (inheriting concurrent session limits, forced sign-out, Cookie mode, and refresh token rotation automatically).
4. Instead of placing access tokens directly in the redirect URL, the callback generates a one-time `ticket` in cache and 302-redirects to the frontend result page (default `/oauth/callback`):

```text
On success: GET /oauth/callback?ticket=<one-time-ticket>
On failure: GET /oauth/callback?error=40015
```

5. The frontend result page reads `ticket` from the URL and exchanges it via JSON for real tokens:

```bash
curl -X POST http://localhost:5100/api/v1/auth/external/exchange \
  -H "Content-Type: application/json" \
  -d '{"ticket":"<one-time-ticket-from-callback>"}'
```

The response matches standard password login:

```json
{
  "code": 0,
  "data": {
    "accessToken": "eyJ...",
    "expiresAt": "...",
    "refreshToken": "...",
    "mustChangePassword": false
  }
}
```

`ticket` is also consumed atomically via `GetAndRemoveAsync` and works only once; resubmitting it returns `OAuthStateInvalid` (`40014`).

### Integration Troubleshooting

- **Hitting `authorize` does not trigger a 302 redirect**: Verify the provider package is registered in `Program.cs`, credentials in `appsettings.json` are complete, and `sys.externalauth.{code}.enabled` is enabled.
- **The provider never calls `callback`**: Verify `TenonAdmin:ExternalAuth:CallbackBaseUrl` matches the callback URL registered in the provider's developer console exactly.
- **Browser reaches the frontend result page, but `exchange` fails**: Make sure the frontend is not submitting the exchange request more than once; in multi-replica deployments, verify Redis caching is enabled so `state` and `ticket` are shared across nodes.

## Common Error Codes

| Code | Enum Name | Common Cause |
| --- | --- | --- |
| `40013` | `OAuthProviderDisabled` | The external login provider is disabled in system configuration |
| `40014` | `OAuthStateInvalid` | `state` or `ticket` is missing, expired, already consumed, or the browser binding cookie did not match |
| `40015` | `OAuthExchangeFailed` | User canceled authorization, or fetching user info from the provider failed |
| `40016` | `OAuthAccountNotBound` | External identity is not bound to any local account and auto-provisioning is disabled |
| `40017` | `OAuthAlreadyBound` | External identity is already bound to a different local account |

When adding or adjusting error messages, update the frontend/backend error code localization map following [API Contract & Error Codes](/frontend/api-contract).
