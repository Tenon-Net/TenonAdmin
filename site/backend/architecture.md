# Architecture & Project Structure

Most business projects only need to install the `TenonAdmin` meta-package, call `AddTenonAdmin()`, and call `MapTenonAdmin()` to run a complete admin backend. Package dependency directions and directory layout only matter when you reuse the data layer on its own, install optional extension packages, or work directly in the kernel source code.

## Package Layers & Dependency Direction

TenonAdmin consists of 5 core packages and 14 optional extension packages. The core stack follows a strict one-way dependency chain—lower layers never reference upper layers:

```text
TenonAdmin.Core        Pure contracts: interfaces, Options, Result<T>, ErrorCode, AdminException
   ↑                   No SqlSugar or ASP.NET Core dependency
TenonAdmin.SqlSugar    Data access: SqlSugarScope singleton, IRepository<>, base entities, table/seed runner
   ↑
TenonAdmin.Services    Domain services: Sys* entities, service implementations, RBAC, data scope, event bus
   ↑
TenonAdmin.AspNetCore  Host integration: AddTenonAdmin / MapTenonAdmin, JWT, auth filters, built-in controllers
   ↑
TenonAdmin             Meta-package: references AspNetCore only; installing it pulls in the full core stack
```

Optional extension packages are not included by the meta-package and fall into two tiers:

- **Lightweight extensions (depend only on `TenonAdmin.Core`)**: `TenonAdmin.Caching.Redis`, `TenonAdmin.Storage.S3`, `TenonAdmin.Excel`, `TenonAdmin.Email.MailKit`, `TenonAdmin.Sms`, `TenonAdmin.Alerting.Webhook`, `TenonAdmin.Observability.OpenTelemetry`, and five external login packages (`TenonAdmin.Auth.WeCom`, `TenonAdmin.Auth.DingTalk`, `TenonAdmin.Auth.GitHub`, `TenonAdmin.Auth.WeChat`, `TenonAdmin.Auth.Feishu`). None of them pull in the full host stack; `TenonAdmin.Storage.S3`, `TenonAdmin.Sms`, `TenonAdmin.Alerting.Webhook`, and the five login packages depend only on `Microsoft.*` and call external endpoints over standard `HttpClient`.
- **Host-level feature packages (depend on `TenonAdmin.AspNetCore`)**: `TenonAdmin.Workflow` (approval workflows) and `TenonAdmin.Integration` (system integration & open APIs). Both register their own controllers and participate in the host pipeline, so you register their services and enable them explicitly in the options callback.

The responsibilities and runtime dependencies of every package are summarized below:

| Package | Role | Kernel Dependencies | Third-Party Runtime Dependencies |
| --- | --- | --- | --- |
| `TenonAdmin.Core` | Interface contracts, options, `Result<T>`, `ErrorCode`, `AdminException`, `IIdGenerator` | None | `Microsoft.*` only |
| `TenonAdmin.SqlSugar` | `SqlSugarScope` singleton, `IRepository<>`, `BaseEntity`, `DataEntity`, CodeFirst table sync, idempotent seeding | `Core` | `SqlSugarCore` |
| `TenonAdmin.Services` | `Sys*` system entities, domain services, RBAC, data scope, and [Event Bus](/backend/event-bus) | `SqlSugar`, `Core` | `SqlSugarCore` |
| `TenonAdmin.AspNetCore` | One-call host setup, JWT auth, authorization & response filters, built-in controllers | `Services`, `SqlSugar`, `Core` | `Microsoft.AspNetCore.*` |
| `TenonAdmin` (meta-package) | Convenience entry point pulling in the full core stack | `AspNetCore` | None |
| `TenonAdmin.Caching.Redis` (optional) | Distributed `ICacheProvider` backed by `StackExchange.Redis` | `Core` only | `StackExchange.Redis` |
| `TenonAdmin.Storage.S3` (optional) | S3-compatible `IFileStorage` and presigning via `HttpClient` + AWS SigV4 | `Core` only | `Microsoft.*` only |
| `TenonAdmin.Excel` (optional) | Excel read/write and template generation with dropdown options | `Core` only | `MiniExcel`, `DocumentFormat.OpenXml` |
| `TenonAdmin.Email.MailKit` (optional) | MailKit-based `IEmailSender` with implicit TLS on port 465 | `Core` only | `MailKit` (brings in `MimeKit`, `BouncyCastle.Cryptography`) |
| `TenonAdmin.Sms` (optional) | Pure-BCL Aliyun & Tencent Cloud `ISmsSender` via V3 HTTP signing | `Core` only | `Microsoft.*` only |
| `TenonAdmin.Auth.WeCom` (optional) | WeCom QR code and web login | `Core` only | `Microsoft.*` only |
| `TenonAdmin.Auth.DingTalk` (optional) | DingTalk QR code and web login | `Core` only | `Microsoft.*` only |
| `TenonAdmin.Auth.GitHub` (optional) | GitHub OAuth App login | `Core` only | `Microsoft.*` only |
| `TenonAdmin.Auth.WeChat` (optional) | WeChat Open Platform web app login | `Core` only | `Microsoft.*` only |
| `TenonAdmin.Auth.Feishu` (optional) | Feishu and Lark Open Platform OAuth2 login | `Core` only | `Microsoft.*` only |
| `TenonAdmin.Alerting.Webhook` (optional) | WeCom, DingTalk, and Feishu custom bot `IAlertSink` delivery | `Core` only | `Microsoft.*` only |
| `TenonAdmin.Observability.OpenTelemetry` (optional) | OpenTelemetry tracing, metrics, and OTLP / Console export | `Core` only | `OpenTelemetry.*` |
| `TenonAdmin.Workflow` (optional) | Approval workflow definitions, execution engine, tasks, and designer APIs | `AspNetCore` | `Microsoft.AspNetCore.*` |
| `TenonAdmin.Integration` (optional) | App credentials, open APIs, outbound calls, and reliable delivery | `AspNetCore` | `Microsoft.AspNetCore.*` |

::: tip Why are system entities placed in `TenonAdmin.Services`?
`TenonAdmin.SqlSugar` handles only generic repositories, entity base classes, and database initialization. Because concrete `Sys*` business entities rely on domain conventions, keeping them in `TenonAdmin.Services` preserves a clean, independent data layer with strict one-way dependencies.
:::

::: warning Core package dependency constraints
Third-party runtime dependencies in the core packages are strictly limited to `SqlSugarCore` and `Microsoft.*`. Both file logging (`FileLoggerProvider`) and Snowflake ID generation (`SnowflakeIdGenerator`) are lightweight built-in implementations, preventing extra dependency conflicts in consumer applications.
:::

### Choosing Packages by Scenario

- **Building a full admin backend**: Install the `TenonAdmin` meta-package.
- **Reusing only the data access layer**: Install `TenonAdmin.SqlSugar` and call `AddTenonAdminSqlSugar()`. This does not bring in JWT, MVC controllers, or other web components.
- **Adding Redis caching, S3 object storage, Excel import/export, SMS, external login, or observability & alerting**: Keep the `TenonAdmin` meta-package, install the extension package, and call its registration method **before** `AddTenonAdmin()` (for example, `AddTenonAdminRedisCache`, `AddTenonAdminS3Storage`, `AddTenonAdminExcel`, `AddTenonAdminSms`, `AddTenonAdminWebhookAlerting`, or `AddTenonAdminOpenTelemetry`). See [Object Storage (S3 / OSS / MinIO)](/guide/object-storage), [Excel Import & Export](/guide/import-export), [Security Hardening](/backend/security-hardening), [External Login (SSO)](/backend/external-login), and [Health Checks & Ops](/backend/ops) for setup details.
- **Enabling approval workflows or system integration**: Install `TenonAdmin.Workflow` or `TenonAdmin.Integration`, register its services before `AddTenonAdmin()`, and call `UseWorkflow()` or `UseIntegration()` inside the options callback. See [System Integration](/guide/integration) for details.

## Solution Directory Structure

`backend/TenonAdmin.slnx` organizes backend projects into three directories:

| Directory | Projects | Description |
| --- | --- | --- |
| `samples/` | `MinimalHost` | Zero-configuration sample host for quick local startup and manual verification |
| `src/` | All core and optional extension packages | Class library source code published to NuGet |
| `tests/` | `TenonAdmin.TestHost`, `TenonAdmin.Tests` | `TestHost` simulates a real consumer host; `Tests` is the xUnit automated test suite |

If you are reading the repository for the first time, jump straight to the relevant folder:

| Goal | Start Here | Notes |
| --- | --- | --- |
| Run the full backend API locally | `backend/samples/MinimalHost/Program.cs` | Minimal service registration and endpoint mapping |
| See how business entities and controllers plug in | `backend/tests/TenonAdmin.TestHost` | Shows how to wire a business module via `ApplicationAssemblies` |
| Inspect or modify a built-in layer | Matching package under `backend/src/` | Navigate by layer: contracts, data, domain, or web |
| Run automated regression tests | `backend/tests/TenonAdmin.Tests` | Covers auth, data scope, replaceability, and multi-database tests |

Repository-wide build files manage shared configuration:

- `backend/Directory.Packages.props`: Enables Central Package Management (`ManagePackageVersionsCentrally=true`). Individual `.csproj` files declare package names only, while versions live in one place.
- `backend/Directory.Build.props`: Configures `.NET 10`, nullable reference types, XML documentation generation, and SourceLink symbol packages so consumers can step directly into kernel source code while debugging. It also sets `IsPackable` to `false` by default, with only official packages under `src/` opting in.

To contribute changes or run the full multi-database test matrix, see [Contributing & Testing](/community/contributing).

## Startup Registration Order

Each layer exposes a static `*Setup.cs` extension entry point:

- `SqlSugarSetup.AddTenonAdminSqlSugar()` (`backend/src/TenonAdmin.SqlSugar/SqlSugarSetup.cs`)
- `ServicesSetup.AddTenonAdminServices()` (`backend/src/TenonAdmin.Services/ServicesSetup.cs`)
- `TenonAdminSetup.AddTenonAdmin()` (`backend/src/TenonAdmin.AspNetCore/TenonAdminSetup.cs`)

Typical business projects only call the top-level `AddTenonAdmin()` and `MapTenonAdmin()` methods in `Program.cs` without invoking lower layers directly:

```csharp
// backend/samples/MinimalHost/Program.cs
var builder = WebApplication.CreateBuilder(args);

// Optional: Redis cache registration must come before AddTenonAdmin();
// if Cache:Provider is not Redis, this call adds no runtime overhead.
builder.Services.AddTenonAdminRedisCache(builder.Configuration);

builder.Services.AddTenonAdmin(builder.Configuration);

var app = builder.Build();
app.MapTenonAdmin();
app.Run();
```

### Registration Steps Inside `AddTenonAdmin`

Calling `AddTenonAdmin` wires up the kernel in a fixed sequence:

1. **Bind configuration and register options**: Reads the `TenonAdmin` section from `appsettings.json`, runs any optional code configuration callback, and registers `TenonAdminOptions` along with each sub-options object as singletons. When nothing is configured, defaults apply everywhere so the host can start with zero config.
2. **Assign Snowflake worker ID and configure file logging**: If `TenonAdmin:Id:WorkerId` is not explicitly set, the kernel acquires a unique worker ID via a local file lock and the `sys_worker_lease` database table to prevent duplicate IDs across replicas (see [Data Layer, Entities & Auditing](./data-layer.md) for the full algorithm). When built-in file logging is enabled, it also verifies that the log directory does not fall inside static-asset directories such as `wwwroot` so log files cannot be fetched anonymously.
3. **Register HTTP context implementations**: Pre-registers `HttpContextCurrentUser` and `HttpContextDataScopeContext` via `TryAddSingleton`, replacing the data layer's `AsyncLocal`-based defaults so the current user and data scope flow accurately across each HTTP request.
4. **Wire the data layer and domain services**: Merges the built-in `Services` assembly with any consumer `ApplicationAssemblies`, then calls `AddTenonAdminSqlSugar` to prepare the primary database, additional databases, and entity table sync. If realtime notifications (`TenonAdmin:Realtime:Enabled`) are enabled, SignalR and the realtime publisher are registered here. Finally, `AddTenonAdminServices` registers all built-in domain services.
5. **Wire ASP.NET Core host capabilities**: Configures JWT signing key resolution, authentication and authorization, built-in OIDC external login, MVC controllers and global filters, CORS policies, reverse-proxy forwarded header validation, IP fixed-window rate limiting, OpenAPI document generation, and health check probes.

### Endpoints Mapped by `MapTenonAdmin`

`app.MapTenonAdmin()` maps the following endpoints in a single call:

- **System and business controllers**: Mapped via `MapControllers().RequireAuthorization()`. Every endpoint requires authentication by default unless explicitly decorated with `[AllowAnonymous]`.
- **Realtime notification hub**: When `TenonAdmin:Realtime:Enabled` is `true`, maps the SignalR hub automatically at the configured `HubPath`.
- **OpenAPI document**: Exposes `/openapi/v1.json` anonymously in the Development environment for frontend type generation; disabled in Production by default.
- **Health check probes**: Exposes `/health` (liveness only) and `/health/ready` (database and cache readiness) anonymously for container orchestration probes.

## Registering Your Business Assemblies

Register your application's entities and controllers with the kernel through `options.ApplicationAssemblies`. This property is configured in code and is not bound from JSON:

```csharp
builder.Services.AddTenonAdmin(builder.Configuration, options =>
{
    options.ApplicationAssemblies.Add(typeof(MyBusinessModule).Assembly);
});
```

Once registered, the kernel handles two things automatically:

- **Automatic table creation**: Entities in your business assemblies are passed to `DatabaseInitializer` alongside built-in entities and created automatically when CodeFirst is enabled.
- **Shared MVC pipeline**: Your business assemblies are attached to MVC via `AddApplicationPart`, so your controllers inherit built-in authentication, authorization, response wrapping, exception handling, and operation logging automatically.

For a complete walkthrough of creating a module, see [Build a Backend Module](/guide/business-module).

## Core `appsettings.json` Configuration Overview

All deployment-time settings live under the `TenonAdmin` section of `appsettings.json`, matching the `TenonAdminOptions` class (`backend/src/TenonAdmin.Core/Options/TenonAdminOptions.cs`). Below is a representative configuration layout:

```jsonc
{
  "TenonAdmin": {
    "Database": {
      "DbType": "Sqlite",
      "ConnectionString": "Data Source=./data/admin.db",
      "EnableCodeFirst": true
    },
    "Cache": {
      "Provider": "Memory",
      "KeyPrefix": "tenon:",
      "PermissionMinutes": 20
    },
    "Seed": {
      "AdminAccount": "superAdmin",
      "AdminPassword": ""
    },
    "Jwt": {
      "SecretKey": "replace-with-a-secret-key-at-least-32-bytes",
      "Issuer": "TenonAdmin",
      "ExpireMinutes": 120,
      "RefreshExpireMinutes": 10080
    },
    "Security": {
      "Session": {
        "Mode": "Multi",
        "MaxConcurrent": 0,
        "CookieMode": false
      },
      "LoginLock": {
        "MaxFailCount": 5,
        "LockMinutes": 10
      },
      "Captcha": {
        "Enabled": false,
        "Type": "char"
      },
      "RateLimit": {
        "Enabled": true,
        "WindowSeconds": 60,
        "PermitPerWindow": 300,
        "AuthPermitPerWindow": 20
      }
    },
    "Upload": {
      "RootPath": "uploads"
    },
    "Api": {
      "DisabledModules": []
    },
    "DemoMode": false,
    "Id": {
      "WorkerId": null
    },
    "Logging": {
      "File": {
        "Enabled": false,
        "Path": "logs"
      }
    }
  }
}
```

Each top-level section and its default behavior:

| Section | Options Class | Purpose & Defaults |
| --- | --- | --- |
| `Database` | `AdminDatabaseOptions` | Primary database type and connection string; defaults to local SQLite with CodeFirst enabled |
| `AdditionalDatabases` | `List<AdminDatabaseConnectionOptions>` | Secondary database connections, empty by default; see [Configure Multiple Databases](/guide/multi-database) |
| `Cache` | `AdminCacheOptions` | Cache provider and key prefix; defaults to in-memory `Memory` cache with prefix `tenon:` |
| `Seed` | `AdminSeedOptions` | Initial super-admin account and password created on first boot; if left blank, a random password is generated and logged once |
| `Jwt` | `AdminJwtOptions` | JWT signing secret, issuer, and token lifetimes; `SecretKey` is required in Production |
| `Security` | `AdminSecurityOptions` | Session mode, login lockout, CAPTCHA, rate limiting, SMS OTP, TOTP, and data protection key |
| `Upload` | `AdminUploadOptions` | Upload directory (resolved relative to `ContentRootPath`), size limit, and allowed extension list |
| `Excel` | `AdminExcelOptions` | Maximum row count and file size limits for Excel import/export |
| `Email` | `AdminEmailOptions` | SMTP server settings; logs messages to dev output only when `Host` is blank |
| `ExternalAuth` | `AdminExternalAuthOptions` | Callback base URL, frontend result path, and built-in OIDC provider list |
| `Api` | `AdminApiOptions` | Disabled built-in module list, CORS policy, and reverse-proxy forwarded header settings |
| `Realtime` | `AdminRealtimeOptions` | SignalR realtime push switch and hub path; disabled by default |
| `Jobs` | `AdminJobsOptions` | Scheduled job runner switch, node heartbeat lease, and outbound URL validation rules |
| `DemoMode` | `bool` | Read-only demo mode switch (`false` by default); blocks non-auth write requests when enabled |
| `Id` | `AdminIdOptions` | Snowflake worker ID (`null` by default for automatic assignment; manual range `0`–`63`), lock directory, and optional `Epoch` (default `2020-02-20T02:20:02Z`) |
| `Logging` | `AdminLoggingOptions` | Built-in file logger switch, directory, and retention days; disabled by default |

To trace how an HTTP request moves through authentication, permissions, data scope, and response wrapping, continue to [Request Pipeline](/backend/request-pipeline). For a production launch checklist, see [Deployment Guide](/guide/deployment/).
