# Security Hardening & MFA

Beyond core JWT authentication and session revocation, TenonAdmin includes built-in graphic CAPTCHA, SMS verification, TOTP two-factor authentication (2FA), login failure lockout, IP-based rate limiting, password policies, operation log masking, and a read-only demo mode. Most capabilities work out of the box and can be toggled at runtime in the configuration center without restarting the service. For the core login and session flow, see [Authentication, Sessions & Tokens](/backend/auth-security).

## Combined Security Configuration Example

Deployment-time security parameters live under `TenonAdmin:Security` in `appsettings.json` (alongside `TenonAdmin:Email` for SMTP and `TenonAdmin:DemoMode` for read-only mode). Below is a combined reference configuration showing common keys and their defaults:

```jsonc
{
  "TenonAdmin": {
    "DemoMode": false,
    "Email": {
      "Host": "",
      "Port": 587,
      "SecurityMode": "Auto",
      "EnableSsl": true,
      "From": "",
      "FromName": null,
      "User": null,
      "Password": null,
      "TimeoutMs": 15000
    },
    "Security": {
      "DefaultInitialPassword": null,
      "DataProtection": {
        "Key": "replace-with-base64-encoded-32-bytes-or-longer-key",
        "KeyVersion": 1
      },
      "Captcha": {
        "Enabled": false,
        "Type": "char"
      },
      "LoginLock": {
        "MaxFailCount": 5,
        "LockMinutes": 10
      },
      "RateLimit": {
        "Enabled": true,
        "WindowSeconds": 60,
        "PermitPerWindow": 300,
        "AuthPermitPerWindow": 20
      },
      "SmsOtp": {
        "MfaEnabled": false,
        "LoginEnabled": false,
        "CodeLength": 6,
        "TtlSeconds": 300,
        "ResendSeconds": 60,
        "MaxAttempts": 5,
        "DailySendLimitPerPhone": 10
      },
      "Totp": {
        "Enabled": false,
        "RequireForSuperAdmin": false,
        "Issuer": "TenonAdmin",
        "ChallengeTtlSeconds": 300,
        "ReauthWindowMinutes": 5,
        "RecoveryCodeCount": 10
      }
    }
  }
}
```

## Graphic CAPTCHA

`CaptchaService` ships with three SVG CAPTCHA generators that require no third-party graphics libraries. CAPTCHA is disabled by default for smoother local development and recommended in production based on exposure risk. Settings live under `TenonAdmin:Security:Captcha` (`AdminCaptchaOptions`):

| Config Key | Runtime Key | Default | Description |
| --- | --- | --- | --- |
| `Captcha:Enabled` | `sys.security.captcha.enabled` | `false` | Enables graphic CAPTCHA on login |
| `Captcha:Type` | `sys.security.captcha.type` | `char` | Generator type: `char` (character SVG), `path` (stroked glyph paths), `math` (arithmetic) |

Editing the `sys.security.captcha.*` keys in the configuration center takes effect immediately; when unset, the service falls back to `appsettings.json`.

**Single-use replay protection**: Each CAPTCHA ticket receives a GUID v7 ID and stores its answer in cache with a 2-minute TTL. Verification calls `cache.GetAndRemoveAsync` to atomically read and delete the entry, so every CAPTCHA can be attempted only once—preventing concurrent replay guessing regardless of whether the answer matched:

```csharp
var stored = await cache.GetAndRemoveAsync<string>(CacheKeys.Captcha(captchaId!));
AdminException.ThrowIf(stored is null, ErrorCode.CaptchaExpired); // 40002
AdminException.ThrowIf(!string.Equals(stored, code, StringComparison.OrdinalIgnoreCase),
    ErrorCode.CaptchaWrong); // 40003
```

To plug in slider, click-selection, or third-party behavioral CAPTCHAs, implement `ICaptchaProvider`, register it before `AddTenonAdmin()`, and point `Captcha:Type` at the new provider.

## SMS Verification & Passwordless Login

SMS verification supports two independent flows: SMS second-factor authentication during password login, and passwordless phone login. Both switches are independent, disabled by default, and can be toggled at any time on the Security Policy page in the configuration center:

| Runtime Key | Deployment Fallback Key | Default | Purpose |
| --- | --- | --- | --- |
| `sys.security.mfa.enabled` | `SmsOtp:MfaEnabled` | `false` | SMS MFA: requires an SMS code after password verification succeeds |
| `sys.security.smsLogin.enabled` | `SmsOtp:LoginEnabled` | `false` | SMS passwordless login: signs in directly with phone number + SMS code |

### SMS Second-Factor Flow

After lockout checks, graphic CAPTCHA, credentials, and password policy checks all pass, `AuthService.CheckSmsSecondFactorAsync` takes over:

1. Creates a one-time challenge ticket bound to the user ID in cache and sends an SMS code.
2. Returns `ErrorCode.SmsCodeRequired` (`40009`) with `challengeId`, `phoneMask`, and resend countdown in `args`. This code signals the next step and does not count as a failed login attempt.
3. The frontend prompts for the SMS code and submits it to `POST /api/v1/auth/login/sms` (or calls `POST /api/v1/auth/login/sms/resend` to resend) to obtain tokens.

::: warning Accounts without a bound phone number skip SMS MFA by default
When SMS MFA is enabled, accounts without a phone number can still sign in with a password alone so enabling the switch never locks out the initial super-admin or existing users. Users must bind a phone number in their profile or user management before SMS MFA triggers. If your policy requires blocking sign-in for accounts without a phone number, subclass `AuthService` and override `CheckSmsSecondFactorAsync`.
:::

### SMS Passwordless Login Flow

Passwordless login uses two endpoints: `POST /api/v1/auth/sms/send` dispatches the code (validating graphic CAPTCHA as well if enabled), and `POST /api/v1/auth/sms/login` verifies the phone number and code to issue tokens.

To prevent attackers from enumerating registered phone numbers via the send endpoint, requests for nonexistent numbers, disabled accounts, or phone numbers shared by multiple accounts still return the exact same response structure and apply cooldown limits without actually sending an SMS; any subsequent verification attempt uniformly returns `SmsCodeExpired` (`40011`).

::: tip Keep phone numbers unique
The `Phone` column does not have a unique index by default. Passwordless login requires a phone number to match exactly one enabled account; if multiple accounts share the same number, none of them can use SMS passwordless login. Enforce unique phone numbers in your user onboarding flow before enabling this feature.
:::

### Rate Limits & Connecting a Real SMS Provider

Anti-flooding limits are enforced server-side under `TenonAdmin:Security:SmsOtp` (`AdminSmsOtpOptions`):

| Option | Default | Description |
| --- | --- | --- |
| `CodeLength` | `6` | Number of cryptographically random digits in each SMS code |
| `TtlSeconds` | `300` | Lifetime of SMS codes and MFA challenges in seconds |
| `ResendSeconds` | `60` | Cooldown interval in seconds before resending to the same phone number |
| `MaxAttempts` | `5` | Maximum failed verification attempts per code before invalidation |
| `DailySendLimitPerPhone` | `10` | Maximum SMS messages sent per phone number per day |

Codes and rate-limit counters live in `ICacheProvider` and use atomic get-and-remove for single consumption. In multi-replica deployments, enable Redis caching so cooldowns and daily quotas apply cluster-wide.

The built-in `LoggingSmsSender` only writes codes to backend logs for local development. In production, install the pure-BCL `TenonAdmin.Sms` extension package (supporting Aliyun V3 `ACS3-HMAC-SHA256` and Tencent Cloud V3 `TC3-HMAC-SHA256` HTTP signing with zero cloud vendor SDKs) and register it **before** `AddTenonAdmin()`, mapping `purpose` (`mfa`, `login`) to your vendor SMS templates:

```csharp
builder.Services.AddTenonAdminSms(builder.Configuration);
builder.Services.AddTenonAdmin(builder.Configuration);
```

Configure the active provider and templates under `TenonAdmin:Sms` in `appsettings.json` (`Provider: "None"` falls back to the logging sender; supply secrets via environment variables):

```jsonc
{
  "TenonAdmin": {
    "Sms": {
      "Provider": "Aliyun",
      "Aliyun": {
        "AccessKeyId": "your-ak-id",
        "AccessKeySecret": "your-ak-secret",
        "SignName": "YourSign",
        "DefaultTemplateCode": "SMS_000000000",
        "Templates": { "login": "SMS_LOGIN_01", "mfa": "SMS_MFA_01" }
      }
    }
  }
}
```

For any other SMS provider or custom gateway, implement `ISmsSender` directly and register it **before** `AddTenonAdmin()`:

```csharp
builder.Services.AddSingleton<ISmsSender, CustomSmsSender>();
builder.Services.AddTenonAdmin(builder.Configuration);
```

SMS verification error codes:

| Code | Name | Description |
| --- | --- | --- |
| `40008` | `TooManyRequests` | Resend cooldown active or daily quota reached |
| `40009` | `SmsCodeRequired` | SMS second-factor step required (includes challenge parameters) |
| `40010` | `SmsCodeWrong` | Incorrect SMS code (`args` includes `attemptsLeft`) |
| `40011` | `SmsCodeExpired` | Code missing, expired, already consumed, or max attempts exceeded |
| `40012` | `SmsLoginDisabled` | SMS passwordless login is not enabled |

## TOTP Two-Factor Authentication (2FA)

TOTP (Time-based One-Time Password) is disabled by default and operates independently from SMS MFA—you can enable either or both. Once a user scans the QR code with an authenticator app, login requires a 6-digit code after password verification.

### Configuration & Runtime Switches

| Config Key | Type | Default | Description |
| --- | --- | --- | --- |
| `sys.security.totp.enabled` | Runtime key | `false` | Master TOTP switch; when off, binding, login checks, and recovery codes are rejected |
| `sys.security.totp.requireForSuperAdmin` | Runtime key | `false` | Forces super-admin accounts to enroll in TOTP |
| `TenonAdmin:Security:Totp:Enabled` | Deployment config | `false` | Deployment hard switch; when `true`, TOTP stays enabled and cannot be turned off from the UI |
| `TenonAdmin:Security:Totp:Issuer` | Deployment config | `TenonAdmin` | Issuer label shown in the authenticator app |
| `TenonAdmin:Security:Totp:ChallengeTtlSeconds` | Deployment config | `300` | Login TOTP challenge lifetime in seconds |
| `TenonAdmin:Security:Totp:ReauthWindowMinutes` | Deployment config | `5` | Validity window in minutes for high-risk re-authentication |
| `TenonAdmin:Security:Totp:RecoveryCodeCount` | Deployment config | `10` | Number of single-use recovery codes generated on binding |

In addition to global switches, User Management lets you set `ForceTotp` per account. Per-account enforcement takes effect only when the master TOTP switch is enabled.

### Self-Service Binding, Recovery Codes & High-Risk Re-Authentication

- **Self-service binding**: Signed-in users start binding on the Account Security page (`/personal/security`). Calling `POST /api/v1/auth/mfa/bind/start` verifies the current password and returns an `otpauth` QR URI plus a one-time secret; submitting the 6-digit code from the authenticator completes enrollment, persists the binding, and returns recovery codes **once** (only hashes are stored server-side).
- **Recovery codes & admin reset**: If a device is lost, a user can call `POST /api/v1/auth/mfa/recovery` (account, password, and an unused recovery code) to clear MFA, revoke active sessions, and re-bind; an administrator can also reset MFA via `POST /api/v1/sys/mfa/clear`.
- **High-risk re-authentication**: Sensitive endpoints such as permission changes, MFA resets, and session management can be marked with `[RequireReauth]`, requiring the caller to re-verify their password or TOTP via `POST /api/v1/auth/reauth` within `ReauthWindowMinutes`.
- **Encrypted secret storage**: User TOTP seeds are encrypted at rest via `ISecretProtector`. When enabling TOTP in production, explicitly configure `TenonAdmin:Security:DataProtection:Key` (a Base64 key decoding to at least 32 bytes) and `KeyVersion` (supporting gradual decryption during key rotation).

TOTP error codes during login:

| Code | Meaning | Recommended Frontend Handling |
| --- | --- | --- |
| `40018` | Account has TOTP bound; code required | Show the 6-digit TOTP input step and submit to `POST /api/v1/auth/login/totp` |
| `40019` | Invalid TOTP code | Show an error message and allow retry |
| `40020` | TOTP is required for this account but not yet bound | Prompt the user to navigate to the binding page |
| `40022` | Recovery code invalid or already used | Prompt for another recovery code or contact an admin to clear MFA |

## Login Failure Lockout

`LoginLockService` runs before credential verification—while an account is locked, even the correct password is rejected. Settings live under `TenonAdmin:Security:LoginLock` (`AdminLoginLockOptions`):

| Config Key | Runtime Key | Default | Description |
| --- | --- | --- | --- |
| `LoginLock:MaxFailCount` | `sys.security.loginLock.maxFailCount` | `5` | Consecutive wrong passwords before locking; `<= 0` disables lockout |
| `LoginLock:LockMinutes` | `sys.security.loginLock.lockMinutes` | `10` | Lockout duration in minutes (also the sliding expiry window for failure counts) |

Two safeguards prevent lockout abuse and bypasses:

- **Counts wrong passwords only**: Wrong CAPTCHA inputs, already-locked accounts, and disabled accounts do not increment the counter, preventing attackers from keeping legitimate users locked out indefinitely. Continued wrong passwords slide the lock window forward; waiting `LockMinutes` without attempts unlocks the account automatically.
- **Normalized account keys**: Lockout cache keys trim whitespace and lowercase the account name. Under case-insensitive database collations (such as MySQL's `utf8mb4_0900_ai_ci`), variants like `Admin`, `ADMIN`, and `admin ` hit the same counter and cannot bypass lockout by changing casing.

## API Rate Limiting

The kernel registers a fixed-window per-client-IP rate-limiting middleware automatically via `IStartupFilter`—no manual middleware wiring is required. Counters use `ICacheProvider`, so enabling Redis shares quotas across replicas automatically. Settings live under `TenonAdmin:Security:RateLimit` (`AdminRateLimitOptions`):

| Config Key | Runtime Key | Default | Description |
| --- | --- | --- | --- |
| `RateLimit:Enabled` | `sys.security.rateLimit.enabled` | `true` | Deployment hard switch; when `false`, rate limiting stays off regardless of database config |
| `RateLimit:WindowSeconds` | `sys.security.rateLimit.windowSeconds` | `60` | Fixed window duration in seconds |
| `RateLimit:PermitPerWindow` | `sys.security.rateLimit.permitPerWindow` | `300` | Maximum requests per IP per window across general endpoints |
| `RateLimit:AuthPermitPerWindow` | `sys.security.rateLimit.authPermitPerWindow` | `20` | Maximum requests per IP per window for auth endpoints (`/api/v1/auth/*`) |

::: warning Configure trusted proxy headers behind a reverse proxy
Behind Nginx, an API gateway, or a cloud load balancer, the app sees the proxy's IP directly, causing all users to share one rate-limit bucket. Enable `TenonAdmin:Api:ForwardedHeaders:Enabled = true` and explicitly list `KnownProxies` (proxy IPs) or `KnownNetworks` (for example, a container CIDR like `172.16.0.0/12`). For security, enabling forwarded headers without declaring any trusted source causes startup to fail so clients cannot spoof `X-Forwarded-For` to bypass rate limits.
:::

## Password Policies & Initial Passwords

### Password Complexity

`SecurityPolicyProvider.GetPasswordPolicyAsync()` enforces password strength, reading runtime keys from the configuration center first and falling back to defaults:

| Runtime Key | Default | Rule |
| --- | --- | --- |
| `sys.security.password.minLength` | `8` | Minimum password length |
| `sys.security.password.requireUpper` | `true` | Must contain an uppercase letter |
| `sys.security.password.requireLower` | `true` | Must contain a lowercase letter |
| `sys.security.password.requireDigit` | `true` | Must contain a digit |
| `sys.security.password.requireSpecial` | `false` | Must contain a special character |

Violations throw `ErrorCode.PasswordTooWeak` with the active rules in `args` so the frontend can display exact requirements.

### Periodic Password Expiration

The runtime key `sys.security.password.expireDays` (default `0`, meaning never expires) controls how long a password remains valid. When set above `0`, `AuthService.CheckPasswordExpiryAsync` compares `LastPasswordChangeTime` against the current time during login:

- **Expiration does not block login**: Expired accounts receive `MustChangePassword = true` in the login response so the frontend redirects them to the change-password screen; completing a self-service password change updates the timestamp and clears the flag.
- **Smooth rollout for existing accounts**: If an existing account has a null `LastPasswordChangeTime`, the first login backfills it with the current time so enabling the policy does not lock out or force immediate resets for all legacy users at once.

### Password History Reuse Prevention

The runtime key `sys.security.password.historyCount` (default `0`, disabled) blocks users from reusing recent passwords. When set to `N`, self-service password changes cannot match the current password or any of the last `N` previous passwords, returning `ErrorCode.PasswordReused` (`42025`) on a match. `IPasswordHistoryService` stores hashes only and prunes entries beyond `N`. Admin-initiated user creation and password resets record history without rejecting the admin-supplied initial password.

### Initial Passwords & First-Boot Super-Admin Password

- **Creating and resetting users**: `TenonAdmin:Security:DefaultInitialPassword` defaults to `null`. When left unset, the server generates a cryptographically random strong password each time and returns it once in the API response for the admin to hand off. Avoid setting a shared static initial password in production.
- **First-boot super-admin password**: Uses `TenonAdmin:Seed:AdminPassword` when configured; otherwise generates a strong random password and prints it once in the startup log when the account is created.

## Email Channel

`IEmailSender` is a replaceable email channel reserved for business modules—built-in kernel features do not send emails on their own. Settings live under `TenonAdmin:Email` (`AdminEmailOptions`), and the active implementation depends on whether `Host` is configured:

| `TenonAdmin:Email:Host` | Active Implementation | Behavior |
| --- | --- | --- |
| Blank (default) | `LoggingEmailSender` | Logs To, Cc, Bcc, subject, and the attachment list (never the body) for local development verification |
| Non-empty | `SmtpEmailSender` | Connects to the SMTP server via `System.Net.Mail` (default port `587`, STARTTLS enabled) |

### Sending a Message

Multiple recipients, Cc, Bcc, and attachments—the usual needs of an intranet project—go through `EmailMessage`:

```csharp
await emailSender.SendAsync(new EmailMessage
{
    To = ["a@corp.local", "b@corp.local"],
    Cc = ["leader@corp.local"],
    Bcc = ["audit@corp.local"],
    ReplyTo = "support@corp.local",
    Subject = "Monthly prevention plan",
    HtmlBody = "<p>Please see the attachment.</p>",
    TextBody = "Please see the attachment.",   // with HtmlBody, sends an HTML + plain-text alternative
    Attachments = [new EmailAttachment("report.xlsx", bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")],
});
```

Before sending, the kernel cleans all three recipient lists the same way: trims whitespace, drops blank entries, and de-duplicates case-insensitively across lists, so an address keeps only its highest-priority slot (To, then Cc, then Bcc). If no primary recipient is left, it throws `ArgumentException` and sends nothing. Subjects and attachment names are UTF-8 encoded, so non-ASCII text works as is.

The original `SendAsync(to, subject, htmlBody)` is unchanged, so existing callers need no edits.

### Options

| Key | Default | Description |
| --- | --- | --- |
| `Host` / `Port` | blank / `587` | SMTP server address and port |
| `From` | blank | Sender address |
| `FromName` | blank | Sender display name; blank shows the bare address |
| `User` / `Password` | blank | SMTP credentials; a blank or whitespace `User` skips authentication |
| `SecurityMode` | `Auto` | `Auto` follows `EnableSsl`; `None` is plaintext; `StartTls` requires STARTTLS; `SslOnConnect` is implicit TLS on port 465 and needs `TenonAdmin.Email.MailKit` |
| `EnableSsl` | `true` | Only applies when `SecurityMode` is `Auto`, so existing config files keep working |
| `TimeoutMs` | `15000` | Per-send timeout; throws `TimeoutException`; `0` or negative means no limit |

### Anonymous Intranet Relay

An intranet SMTP gateway that allows by source IP needs no account. Leave `User` blank and the kernel sends no SMTP AUTH, so an empty credential never trips the gateway:

```jsonc
{
  "TenonAdmin": {
    "Email": {
      "Host": "mail-relay.corp.local",
      "Port": 25,
      "SecurityMode": "None",
      "From": "noreply@corp.local",
      "FromName": "Prevention Plan System"
    }
  }
}
```

With `SecurityMode` set to `None` and a `User` configured, the credentials cross the network in plaintext, so use that only on a trusted network.

### Limits and Port 465

The built-in sender is based on the BCL: it supports plaintext and STARTTLS, but not implicit TLS on port 465 or OAuth2. A mail server that only opens port 465 needs the optional `TenonAdmin.Email.MailKit` package, enabled before `AddTenonAdmin()`:

```bash
dotnet add package TenonAdmin.Email.MailKit
```

```csharp
builder.Services.AddTenonAdminMailKit();   // must come before AddTenonAdmin()
builder.Services.AddTenonAdmin(builder.Configuration);
```

Configuration stays under `TenonAdmin:Email`; set `SecurityMode` to `SslOnConnect`:

```jsonc
{
  "TenonAdmin": {
    "Email": {
      "Host": "smtp.corp.local",
      "Port": 465,
      "SecurityMode": "SslOnConnect",
      "From": "noreply@corp.local",
      "User": "noreply@corp.local",
      "Password": "..."
    }
  }
}
```

The MailKit sender cleans recipients, applies the display name, supports anonymous relay and attachments, and enforces the timeout exactly as the built-in sender does; with a blank `Host` it also only logs. If `SecurityMode` is `SslOnConnect` but the package is not installed, the built-in sender throws `NotSupportedException` at send time and says how to install it.

OAuth2 and cloud email APIs are outside this package: implement `IEmailSender` yourself and register it before `AddTenonAdmin()`.

Custom implementations written before this upgrade, with only the old signature, keep working: when a message goes through the new entry point, the kernel calls the old method once per primary recipient. If the message carries Cc, Bcc, ReplyTo, or attachments, such an implementation throws `NotSupportedException`; add `SendAsync(EmailMessage, CancellationToken)` to support them.

## Operation Log Masking

`OperationLogFilter` logs all non-anonymous write operations by default. To keep passwords and credentials out of the log table, action arguments pass through `SensitiveDataMasker.Mask` before persistence:

```csharp
var paramJson = SensitiveDataMasker.Mask(context.ActionArguments);
```

Masking performs case-insensitive substring matching on property names: any field containing `password`, `pwd`, `secret`, `token`, or `credential` (such as `newPassword` or `access_token`) has its value recursively replaced with `***` across nested objects and arrays. Non-serializable arguments such as `IFormFile` are recorded as `<unserializable>` without affecting the request.

Login logs capture the raw submitted account name, client IP, User-Agent, and error code to help investigate brute-force attempts, but never record passwords.

## Sensitive Field Masking and Audited Reveal

Directory listings should not expose full phone numbers and email addresses by default, while authorized operators still need a way to inspect plaintext details under an audit trail:

- **Unified masking engine**: `TenonAdmin.Core` ships a stateless `DefaultSensitiveFieldMasker` (`ISensitiveFieldMasker`, registered via `TryAddSingleton` so custom implementations registered before `AddTenonAdmin()` win), handling `Phone`, `Email`, `IdCard`, `BankCard`, `Name`, and `Generic` values with Unicode code-point-safe slicing.
- **Masked listings & write protection**: `GET /api/v1/sys/user/page` always returns masked phone numbers and emails, while user details and exports gate plaintext visibility behind `GET:/api/v1/sys/user/{id}/sensitive` (seed button `Id = 167`). When a caller without reveal permission edits and saves a user row, the server preserves the stored plaintext instead of overwriting it with the masked value echoed back from the form.
- **Audited on-demand reveal**: The reveal endpoint `GET /api/v1/sys/user/{id}/sensitive` enforces organization data scope and records `[OperationLog("查看用户敏感信息")]`; both the Vue and React frontends wire this through the `SensitiveText` component with permission checks and auto-hide timers.

## Read-Only Demo Mode

When hosting a public live demo, enable Demo Mode so visitors can sign in and browse without modifying any data:

```jsonc
// appsettings.json, or set environment variable TenonAdmin__DemoMode=true
{
  "TenonAdmin": {
    "DemoMode": true
  }
}
```

When enabled, the kernel registers the global authorization filter `DemoModeFilter`: only `GET`, `HEAD`, `OPTIONS`, and `/api/v1/auth/*` (login, logout, token refresh, and other auth endpoints) pass through; every other `POST`, `PUT`, `PATCH`, or `DELETE` request returns HTTP 403 with error code `41002` (`DemoModeReadOnly`). Because enforcement happens by HTTP method during authorization, it applies to super-admins as well.
