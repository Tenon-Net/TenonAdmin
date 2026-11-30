# Authentication, Sessions & Tokens

TenonAdmin authenticates requests with short-lived JWT access tokens backed by revocable server-side sessions. Local development starts with zero configuration; before moving to production, the only mandatory setting is a JWT signing secret of at least 32 bytes. Session modes, concurrency limits, and timeout policies all ship with defaults that you can tighten based on your security posture.

For a pre-launch security checklist, see [Deployment Guide](/guide/deployment/); for graphic CAPTCHA, login lockout, rate limiting, TOTP 2FA, password policies, and log masking, see [Security Hardening & MFA](/backend/security-hardening); for third-party single sign-on, see [External Login (SSO)](/backend/external-login).

## Checklist by Deployment Stage

| Deployment Stage | Required | Optional |
| --- | --- | --- |
| Local development | Note the random super-admin password printed on first boot; development automatically generates a temporary signing key at `data/dev-jwt.key` | Cookie sessions, concurrency limits, idle timeouts |
| Single-replica production | Explicitly set `TenonAdmin:Jwt:SecretKey` to at least 32 bytes | Cookie sessions, concurrency limits, idle & absolute timeouts |
| Multi-replica production | Complete single-replica setup and enable Redis shared caching for active session state | Combine with SignalR push for forced sign-out notices; tighten concurrent session limits |

Security settings fall into two categories: `appsettings.json` (or environment variables) defines the deployment baseline and usually requires a restart to change, while `sys.security.*` keys in the configuration center are runtime policies that take effect immediately on save.

## Login Flow & Password Verification

A standard username-and-password login runs through these steps in order:

1. Check whether the account is locked out due to repeated failed attempts.
2. If graphic CAPTCHA is enabled, validate and atomically consume the CAPTCHA challenge.
3. Look up the account and verify the password.
4. Check password expiration (if expired, mark password change as required without blocking this sign-in).
5. If SMS second-factor or TOTP is enabled, trigger the corresponding second-factor step.
6. Create a server-side session and issue an access token and refresh token.

**Password hashing and account enumeration protection**: The default `Pbkdf2PasswordHasher` stores salted PBKDF2 hashes. During credential checks (`AuthService.ValidateUserAsync`), both missing accounts and wrong passwords return the same `ErrorCode.PasswordWrong`. When an account does not exist, the service still runs an equivalent-cost dummy hash verification so response content and timing cannot be used to enumerate valid accounts.

## JWT Access Tokens & Refresh Tokens

Tokens are split into two distinct roles (see `Core/Security/ITokenProvider.cs`):

- **Access Token**: Short-lived JWT that is not stored in the database and travels in the `Authorization: Bearer <token>` header.
- **Refresh Token**: Long-lived token whose SHA-256 hash is stored in the database, supporting rotation and revocation.

Deployment-time settings live under `TenonAdmin:Jwt` (`AdminJwtOptions`):

```jsonc
{
  "TenonAdmin": {
    "Jwt": {
      "SecretKey": "replace-with-a-strong-secret-at-least-32-bytes",
      "Issuer": "TenonAdmin",
      "ExpireMinutes": 120,
      "RefreshExpireMinutes": 10080
    }
  }
}
```

| Config Key | Default | Description |
| --- | --- | --- |
| `TenonAdmin:Jwt:SecretKey` | `null` | Signing secret, at least 32 bytes long |
| `TenonAdmin:Jwt:Issuer` | `TenonAdmin` | Token issuer (`iss` claim) |
| `TenonAdmin:Jwt:ExpireMinutes` | `120` | Default access token lifetime in minutes |
| `TenonAdmin:Jwt:RefreshExpireMinutes` | `10080` | Default refresh token lifetime in minutes (7 days) |

### Signing Key Resolution Rules

At startup, `JwtKeyResolver` determines the signing key as follows:

- **`SecretKey` is configured**: Used as-is. If the key is shorter than 32 bytes, startup fails immediately to reject weak secrets.
- **`SecretKey` is missing in Production**: Startup fails immediately so multiple replicas can never generate divergent random keys and sign users out randomly.
- **`SecretKey` is missing in Development**: Generates a 64-byte key, persists it to `{ContentRoot}/data/dev-jwt.key`, and logs a notice to the console. The key stays consistent across restarts so active dev tokens remain valid.

::: warning Production requires an explicit signing key
Never reuse a development-generated key in production and never commit real secrets to source control. Inject the secret through the `TenonAdmin__Jwt__SecretKey` environment variable or a secret manager.
:::

### Token Validation Parameters & Runtime Lifetimes

`TenonAdminSetup.cs` customizes JWT validation as follows:

- `MapInboundClaims = false`: Preserves raw claim names (`sub`, `sid`, `sadm`, `org`, etc.).
- `ValidateAudience = false`: Skips audience checks for single-host admin backends.
- `ValidateLifetime = true`: Enforces strict token expiration checks.
- `ClockSkew = TimeSpan.FromSeconds(30)`: Tightens clock skew from the default 5 minutes down to 30 seconds.
- `NameClaimType = unique_name`: Maps the login account name to `User.Identity.Name`.

Access and refresh token lifetimes can also be adjusted dynamically in the configuration center. When issuing tokens, `ISecurityPolicyProvider.GetSessionTtlAsync()` reads database settings first and falls back to `TenonAdmin:Jwt` if unset:

| Runtime Config Key | Fallback Default |
| --- | --- |
| `sys.security.session.accessMinutes` | `TenonAdmin:Jwt:ExpireMinutes` |
| `sys.security.session.refreshMinutes` | `TenonAdmin:Jwt:RefreshExpireMinutes` |

## Server-Side Sessions & Forced Sign-Out

`SessionService` manages session lifecycles. Each login creates a GUID v7 `sessionId` written to the JWT's `sid` claim; online user listings, token refreshes, and forced sign-outs all key off this ID. The database session table is the source of truth, cache accelerates per-request checks, and all timestamps are stored in UTC.

### How Forced Sign-Out Takes Effect Immediately

Every protected request decorated with `[RolePermission]` or `[ActiveSession]` calls `ISessionService.IsActiveAsync(sid)` to verify the session is still active (see [Request Pipeline](/backend/request-pipeline)). When an administrator kicks a session from Online Users (`RevokeAsync`), or disables/deletes a user (`RevokeAllForUserAsync`), the server immediately marks the session and associated refresh tokens as revoked in the database and evicts the cache entry:

```csharp
public virtual async Task RevokeAsync(string sessionId)
{
    // 1. Set RevokedAt on the session record
    // 2. Mark associated refresh tokens as Status = Revoked
    // 3. Evict cache so the very next request returns HTTP 401
    await cache.RemoveAsync(CacheKeys.Session(sessionId));
}
```

Even if a kicked user's access token has not expired yet, their next request immediately receives HTTP 401. Super-admins are subject to the exact same check.

### Single-Instance Memory vs. Multi-Replica Redis

- **Single instance (default memory cache)**: Session cache lives in process memory, so forced sign-out takes effect immediately on that node.
- **Multi-replica deployment (Redis shared cache)**: Install and enable `TenonAdmin.Caching.Redis`. If replicas keep using in-process memory cache, kicking a user on Node A leaves Node B treating the session as active until its local cache entry expires. With Redis enabled, evicting a session cache key applies cluster-wide immediately.

### Refresh Token Rotation & Replay Protection

Every token refresh (`SessionService.RefreshAsync`) uses a conditional update to transition the submitted refresh token from `Active` to `Used` and issues a fresh refresh token. If an already-used refresh token is presented again, the server treats it as a token leak or replay attack, revokes the entire session, and forces re-authentication.

### Concurrent Session & Timeout Policies

Session restrictions live under `TenonAdmin:Security:Session` (`AdminSessionOptions`):

```jsonc
{
  "TenonAdmin": {
    "Security": {
      "Session": {
        "Mode": "Multi",
        "MaxConcurrent": 0,
        "IdleMinutesNormal": 0,
        "IdleMinutesMfa": 0,
        "AbsoluteHours": 0,
        "ActivityThrottleSeconds": 60
      }
    }
  }
}
```

| Config Key | Default | Description |
| --- | --- | --- |
| `Mode` | `Multi` | `Multi` allows multiple simultaneous sessions; `Single` automatically revokes older sessions when the user signs in again |
| `MaxConcurrent` | `0` | Maximum concurrent sessions per user; when `> 0`, oldest sessions are revoked once exceeded; `0` means unlimited |
| `IdleMinutesNormal` | `0` | Idle timeout in minutes for regular users; `0` disables idle expiration |
| `IdleMinutesMfa` | `0` | Idle timeout in minutes for users with TOTP enabled; `0` inherits `IdleMinutesNormal` |
| `AbsoluteHours` | `0` | Maximum lifetime of a single session in hours; `0` means the session expires only with its refresh token |
| `ActivityThrottleSeconds` | `60` | Minimum interval in seconds between database writes updating last-active time when idle timeout is enabled |

Concurrent session trimming inserts the new session first and then converges in the database by keeping the newest `N` sessions. Because it does not rely on single-node in-memory locks, concurrent logins across multiple replicas converge consistently.

## HttpOnly Cookie Session Mode & CSRF Protection

By default, login and refresh endpoints return both the access token and refresh token in the JSON body, which suits standard SPA setups. To prevent frontend JavaScript from ever accessing the refresh token, enable Cookie Session Mode (deployment-time setting; requires a restart):

```jsonc
{
  "TenonAdmin": {
    "Security": {
      "Session": {
        "CookieMode": true,
        "CookieDomain": null
      }
    }
  }
}
```

Enabling `CookieMode = true` changes token handling in four ways:

- **Refresh token lives only in an HttpOnly cookie**: The server writes the refresh token into the `HttpOnly` cookie `tenon_rt` and omits `refreshToken` from the login and refresh JSON responses.
- **Double-submit CSRF protection**: The server also sets a JavaScript-readable `tenon_csrf` cookie. Clients must echo its value in the `X-Tenon-CSRF` header on write requests, and the server validates the header against the cookie in constant time to block CSRF.
- **Response flags and built-in frontend support**: Login responses include `sessionMode: "cookie"` and `csrfRequired: true`. Both the Vue and React templates already configure `credentials: 'include'` and forward `X-Tenon-CSRF`, keeping access tokens in memory only and silently refreshing via the `HttpOnly` cookie on page reload.
- **Authorization header stays unchanged**: Business APIs still authenticate with `Authorization: Bearer <accessToken>` and per-request `sid` validation; cookies carry only the refresh token and CSRF token.

When frontend and backend sit behind the same origin or reverse proxy, leave `CookieDomain` as `null` (current host). For cross-subdomain deployments, set `CookieDomain` explicitly (for example, `.example.com`) alongside HTTPS and credentialed CORS settings.

## Related Documentation

- To configure graphic CAPTCHA, SMS verification, TOTP 2FA, login lockout, rate limiting, password policies, and log masking, continue to [Security Hardening & MFA](/backend/security-hardening).
- To integrate OIDC, WeCom, DingTalk, GitHub, or WeChat Open Platform login, see [External Login (SSO)](/backend/external-login).
