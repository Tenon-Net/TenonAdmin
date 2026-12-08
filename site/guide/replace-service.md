# Replace Built-in Services

When the default file storage, authentication check, cache provider, or built-in endpoint does not fit your requirements, register your own implementation directly in the host project instead of modifying framework source code. Decide how much behavior you need to change first, then pick the lightest extension point so you do not end up copying whole services for a small tweak.

## Choosing an Extension Approach

| Requirement | Extension Approach | Typical Examples |
| --- | --- | --- |
| Replace an entire capability | Register your interface implementation before `AddTenonAdmin()` | Replace `IPasswordHasher`, `IFileStorage`, or `ICacheProvider` |
| Change a single step in a built-in flow | Subclass the built-in service and override the `virtual` method | Customize credential validation, captcha selection, or upload validation |
| Add a new plugin to an extensible collection | Append an implementation via `TryAddEnumerable` | Add an `IAdminJob` scheduled job or an `IExternalAuthProvider` external login |
| Discard a built-in API module and own its routes | Disable the built-in controller via `Api:DisabledModules` and add your own controller on the same route | Take over the dictionary module `/api/v1/sys/dict` |

Put all service registrations in the host project's `Program.cs` and keep your custom classes in separate files within your application project. To see how the kernel keeps these extension points stable across upgrades, read [Replaceability Design](/backend/replaceability).

## Registration Order: `TryAdd*` vs. `Add*`

Understanding registration order comes down to two rules:

1. **The kernel registers all default services with `TryAdd*`.** `TryAddSingleton` and `TryAddScoped` only register a service if no implementation is already present in the DI container. When you register your implementation **before** `AddTenonAdmin()`, the kernel detects the existing registration and skips its built-in default automatically.
2. **Place custom registrations before `AddTenonAdmin()` whenever possible.** Doing so keeps both single-service replacements and collection additions predictable, without leaving unused default registrations in the container.

If your startup structure forces you to register something **after** `AddTenonAdmin()`, watch out for two differences:

- Calling `TryAdd*` after `AddTenonAdmin()` will **silently do nothing**, because the built-in default is already registered.
- Calling `Add*` after `AddTenonAdmin()` usually makes the last registration win, but leaves both registrations in the container. A cleaner approach is to call `services.Replace(...)` explicitly and match the original service's lifetime (for example, keep `Scoped` if the built-in service is `Scoped`).

```csharp
// Recommended: register before AddTenonAdmin()
builder.Services.AddSingleton<IPasswordHasher, Argon2PasswordHasher>();
builder.Services.AddTenonAdmin(builder.Configuration);

// If you must register after AddTenonAdmin(): override explicitly with Replace
builder.Services.AddTenonAdmin(builder.Configuration);
builder.Services.Replace(ServiceDescriptor.Singleton<IPasswordHasher, Argon2PasswordHasher>());
```

## Option 1: Replace an Entire Interface Implementation

When you need to swap out an underlying technology completely, implement the interface and register it before `AddTenonAdmin()`. The example below replaces `IPasswordHasher` (the hash algorithm body is abbreviated; when switching hash algorithms in production, make sure existing password hashes remain verifiable):

```csharp
public sealed class Argon2PasswordHasher : IPasswordHasher
{
    public string Hash(string password) => /* compute hash */;

    public bool Verify(string password, string hashedPassword) => /* verify hash */;
}

// Program.cs
builder.Services.AddSingleton<IPasswordHasher, Argon2PasswordHasher>();
builder.Services.AddTenonAdmin(builder.Configuration);
```

Common full-interface replacement points:

| Interface | Default Implementation | Common Use Cases |
| --- | --- | --- |
| `IPasswordHasher` | `Pbkdf2PasswordHasher` | Switch to Argon2 or BCrypt |
| `ICacheProvider` | `MemoryCacheProvider` | Switch to Redis (the `TenonAdmin.Caching.Redis` package uses this exact mechanism) |
| `IFileStorage` | `LocalFileStorage` | Store files in Alibaba Cloud OSS, AWS S3, MinIO, or other object storage (for S3-compatible stores, install `TenonAdmin.Storage.S3`—see [Object Storage (S3 / OSS / MinIO)](/guide/object-storage)) |
| `ISmsSender` | `LoggingSmsSender` | Integrate a production SMS provider for verification codes (for Aliyun and Tencent Cloud, install the pure-BCL `TenonAdmin.Sms` package—see [Security Hardening](/backend/security-hardening)) |
| `IEmailSender` | `LoggingEmailSender` / `SmtpEmailSender` | Integrate a custom email gateway (for implicit TLS on port 465, the `TenonAdmin.Email.MailKit` package uses this exact mechanism) |
| `ISensitiveFieldMasker` | `DefaultSensitiveFieldMasker` | Customize masking formats for phone numbers, email addresses, ID cards, and bank cards |
| `IAuthService` | `AuthService` | Take full control over login and token issuance |
| `IDataScopeProvider` | `DataScopeProvider` | Customize multi-organization data-scope rules |
| `IIdGenerator` | `SnowflakeIdGenerator` | Customize ID generation while keeping `long` primary keys |

For the complete list of replaceable interfaces, inspect `backend/src/TenonAdmin.Services/ServicesSetup.cs` and `backend/src/TenonAdmin.SqlSugar/SqlSugarSetup.cs`. Every interface registered with `TryAdd*` can be replaced the same way.

## Option 2: Subclass a Built-in Service and Override a `virtual` Method

Implementing an entire service from scratch often means rewriting working logic you do not want to touch. The kernel splits key service workflows into `protected virtual` steps so you can inherit from the built-in class, override only the step you need to change, and keep the rest of the base implementation.

For example, subclassing `CaptchaService` lets you customize only how the captcha generator is selected while keeping issuance, caching, and one-time verification untouched:

```csharp
public sealed class CustomCaptchaService(
    IEnumerable<ICaptchaProvider> providers,
    ICacheProvider cache,
    IConfigService config,
    AdminSecurityOptions security)
    : CaptchaService(providers, cache, config, security)
{
    protected override async Task<ICaptchaProvider> ResolveProviderAsync()
    {
        // Example: prefer the math captcha provider, falling back to base logic if unavailable
        return providers.FirstOrDefault(p => p.Type == "math")
            ?? await base.ResolveProviderAsync();
    }
}

// Program.cs: register before AddTenonAdmin() with the same lifetime as the base service (Scoped)
builder.Services.AddScoped<ICaptchaService, CustomCaptchaService>();
builder.Services.AddTenonAdmin(builder.Configuration);
```

Other frequently customized services also expose fine-grained `protected virtual` hooks:

- `AuthService`: override `ValidateUserAsync` to integrate LDAP or enterprise directory auth; override `BuildLoginOutput` to add fields to the login response; override `CheckSmsSecondFactorAsync` to adjust when SMS second-factor verification triggers (see [Security Hardening & MFA](/backend/security-hardening)).
- `FileService`: override `ValidateUploadAsync` to add custom file-type checks or antivirus scanning; override `PersistAsync` to customize how files are written and recorded.
- `DashboardService`: override `RoleCountAsync`, `UserCountAsync`, or `TrendAsync` to change dashboard summary metrics.

::: tip Handling Long Constructors
For services with many dependencies such as `AuthService`, you do not need to copy constructor parameters by hand. After inheriting from the base class, use your IDE's generate-constructor shortcut to forward all parameters. Keep optional parameters forwarded as well so future upgrades or extensions do not accidentally bypass MFA, external login, or other security checks.
:::

Before overriding a method, decide whether you are **extending** the base step or **replacing** it: call `base.Xxx()` and adjust the result if you are extending, or return your own result directly if you are replacing. After upgrading TenonAdmin packages, check base method signatures and re-test critical paths such as login and authorization.

## Option 3: Append to a Collection Interface

Some extension points support multiple active implementations at once, and the framework collects and dispatches all of them at runtime. Register these with `TryAddEnumerable` so duplicate implementation types are ignored automatically. These registrations work either before or after `AddTenonAdmin()`.

Common collection extension points:

- **Scheduled job handlers (`IAdminJob`, `Scoped`)**: once registered, the job becomes available for configuration and scheduling in the job management UI. See [Scheduled Jobs](/guide/scheduled-jobs).
- **External login providers (`IExternalAuthProvider`, `Singleton`)**: integrate an internal SSO server or third-party OAuth2 provider. See [External Login (SSO)](/backend/external-login).
- **Captcha generators (`ICaptchaProvider`, `Singleton`)**: add slider or custom image captcha types.

Example of registering a business scheduled job:

```csharp
using Microsoft.Extensions.DependencyInjection.Extensions;

public sealed class OrderArchiveJob(IRepository<BizOrder> orders) : IAdminJob
{
    public string Name => "Biz.OrderArchive";

    public async Task ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken)
    {
        // Archive orders and pass cancellationToken to all async calls
    }
}

// Program.cs
builder.Services.TryAddEnumerable(ServiceDescriptor.Scoped<IAdminJob, OrderArchiveJob>());
builder.Services.AddTenonAdmin(builder.Configuration);
```

## Option 4: Disable a Built-in Controller and Take Over Its Route

If a built-in module's HTTP API does not fit your application at all, disable its built-in controller and provide your own controller on the same route in your application assembly.

Set `Api.DisabledModules` in the `AddTenonAdmin` options (or in `appsettings.json` under `TenonAdmin:Api:DisabledModules`), and make sure your application assembly is added to `ApplicationAssemblies`:

```csharp
builder.Services.AddTenonAdmin(builder.Configuration, options =>
{
    options.ApplicationAssemblies.Add(typeof(Program).Assembly);
    options.Api.DisabledModules = ["Dict"];
});
```

Once disabled, the framework stops registering routes for the built-in dictionary controller (if you disable it without adding a replacement, requests to those routes return `404`). You can then register your own controller on the same route:

```csharp
[ApiController]
[Route("api/v1/sys/dict")]
public class CustomDictController : ControllerBase
{
    // Implement dictionary endpoints for your business needs
}
```

Only built-in controllers decorated with `[Module("<ModuleName>")]` can be disabled. Supported values are: `Dict`, `Upload`, `Notice`, `Log`, `Config`, `Dashboard`, `Job`, `Monitor`, `Cache`, `Security`, and `ExternalAuth`. Keep these constraints in mind:

- Configure the **module name**, not the URL route. For example, disabling the file upload endpoints under `/api/v1/sys/file` requires `"Upload"`.
- Core controllers—authentication, users, organizations, roles, menus, and portal—cannot be disabled.
- `Api:DisabledModules` is a startup-time controller routing switch and is unrelated to the "Portal Module Management" menu grouping in the admin UI.

## Verifying Your Changes

1. **Service replacement & overrides**: call the real HTTP endpoint to verify that your implementation runs, and confirm that permission checks, error codes, and logging still work as expected.
2. **Controller takeover**: in Development, inspect `/openapi/v1.json` to confirm the disabled built-in endpoints are gone and your custom endpoints appear instead.
3. **New business tables & seed data**: if you are building a complete business module with entities, CRUD endpoints, permissions, and seed data, see [Build a Backend Module](/guide/business-module).
