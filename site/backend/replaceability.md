# Replaceability Design

TenonAdmin ships as NuGet packages so you can customize the kernel deeply without modifying its source code. Swapping the password hashing algorithm, plugging in a real SMS provider, adjusting a single step of the login flow, or taking over a built-in route with your own controller all happen inside your application project. For step-by-step instructions and full code examples, see [Replace Built-in Services](/guide/replace-service); the sections below explain how the kernel implements and protects these extension points.

## Four Extension Mechanisms at a Glance

Depending on the scope of your customization, the kernel offers four complementary mechanisms:

| Customization Goal | Underlying Mechanism | Typical Scenarios |
| --- | --- | --- |
| Replace an entire service interface | Pre-registration priority via `TryAdd*` | Custom password hasher, Redis cache, SMS/email sender, file storage |
| Adjust one step inside a service flow | Template methods + `virtual` steps | Adding custom fields to login output, extra validation before/after login |
| Replace or retire a built-in API route | Module disabling convention + `ApplicationAssemblies` | Disabling the built-in dictionary module and taking over its routes |
| Add business entities, APIs, or plug-ins | `ApplicationAssemblies` + `TryAddEnumerable` | Adding a business module, custom CAPTCHA provider, or custom SSO provider |

## Mechanism 1: Pre-Registration Priority with `TryAdd`

Internally, the kernel registers every replaceable service with `TryAddSingleton`, `TryAddScoped`, or other `TryAdd*` methods instead of `Add*`.

`TryAdd*` means "skip this registration if the DI container already has one for the same service interface." As a result, any implementation you register **before** calling `AddTenonAdmin()` wins, and the kernel skips its default implementation.

Both the domain and data layers follow this contract:

```csharp
// backend/src/TenonAdmin.Services/ServicesSetup.cs
services.TryAddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
services.TryAddScoped<IAuthService, AuthService>();
services.TryAddScoped<IPermissionProvider, RbacPermissionProvider>();
services.TryAddScoped<IDataScopeProvider, DataScopeProvider>();
services.TryAddScoped<IUserService, UserService>();

// backend/src/TenonAdmin.SqlSugar/SqlSugarSetup.cs
services.TryAdd(ServiceDescriptor.Scoped(typeof(IRepository<>), typeof(SqlSugarRepository<>)));
```

Optional packages such as `TenonAdmin.Caching.Redis`, `TenonAdmin.Storage.S3`, `TenonAdmin.Excel`, `TenonAdmin.Email.MailKit`, and `TenonAdmin.Sms` work the exact same way: registering their Redis cache, S3 storage, Excel, MailKit email, or Aliyun/Tencent Cloud SMS sender implementations before `AddTenonAdmin()` causes the kernel to skip the default in-memory cache, local disk storage, placeholder, or logging sender automatically.

::: warning Registration order determines whether a replacement takes effect
Register custom services **before** `AddTenonAdmin()`. If you register them afterward, the built-in service is already in the container, so a later `TryAdd*` does nothing and startup does not throw an error. After wiring a replacement, resolve the target interface once or exercise the code path to verify it is active.
:::

### Single-Implementation Replacement vs. Multi-Implementation Appending

Not every interface is a one-to-one replacement. For extension points designed to hold multiple implementations side by side, the kernel uses `TryAddEnumerable` (deduplicated by implementation type) or collection injection, appending your implementation to the collection rather than overriding built-in ones:

- **CAPTCHA providers (`ICaptchaProvider`)**: Pre-registering a custom provider adds it alongside the built-in `char`, `path`, and `math` generators; `TenonAdmin:Security:Captcha:Type` selects which one runs.
- **Seed data (`ISeedData`)**: Seeders in your business assemblies run in order alongside built-in seeders without replacing them.
- **External login providers (`IExternalAuthProvider`)**: Vendor packages and custom login implementations register together and coexist by their unique `Code`.
- **Alert sinks (`IAlertSink`)**: `TenonAdmin.Alerting.Webhook` and custom Feishu, email, or ticketing alert sinks coexist side by side and receive both job `Panic` alerts and integration delivery attention alerts.

### Special Notes on `IIdGenerator`

`IIdGenerator` also supports pre-registration replacement (for example, switching to GUID v7 or a custom ID service). When you keep the default Snowflake implementation, startup first acquires a `WorkerIdAssignment` node lease and binds the generator via `SnowflakeIdGenerator.ForAssignment(...)`. If that lease expires or is released, the generator refuses to issue further IDs to prevent duplicate primary keys across replicas.

## Mechanism 2: Template Methods Split into `virtual` Steps

Core services with multi-step flows (such as authentication and user management) split long methods into focused `virtual` protected or public steps. When you only need to tweak part of the flow, inherit from the built-in service, override the step you care about, and pre-register your subclass instead of copying the entire class.

For example, subclassing `AuthService` and overriding only `BuildLoginOutput` lets you append custom fields to the login payload while keeping lockout checks, CAPTCHA validation, token issuance, and session management handled by the base class.

::: tip Constructor parameters when inheriting built-in services
When subclassing a built-in service, match its current constructor signature and forward all dependencies to `base(...)`. Some services append optional trailing parameters for backward compatibility across versions; omitting them in a subclass still compiles, but the corresponding optional capability (such as TOTP verification) will remain inactive.
:::

## Mechanism 3: Business Assembly Discovery & Module Disabling

Registering your assemblies through `options.ApplicationAssemblies` includes their entities in CodeFirst table creation and attaches their controllers to the shared MVC pipeline via `AddApplicationPart` (see [Architecture & Project Structure](/backend/architecture#registering-your-business-assemblies)).

When you need to take over a built-in module's routes completely, use `options.Api.DisabledModules`. Internally, `DisabledModuleConvention` removes built-in controllers decorated with the matching `[Module("...")]` attribute during MVC application-model construction, freeing those routes for your own controllers:

```csharp
builder.Services.AddTenonAdmin(builder.Configuration, options =>
{
    options.ApplicationAssemblies.Add(typeof(MyModule).Assembly);
    options.Api.DisabledModules = ["Dict"]; // Disable built-in Dict module so a custom controller can own its routes
});
```

If you declare the same route without disabling the built-in module first, startup succeeds, but incoming requests to that route throw `AmbiguousMatchException`.

## Automated Contract Test Coverage

To keep future kernel releases from breaking these extension points, `backend/tests/TenonAdmin.Tests/ReplaceabilityTests.cs` maintains **17 core replaceability contract tests** covering the most common consumer scenarios:

| Test Category | Cases | What Is Verified |
| --- | --- | --- |
| Core infrastructure & messaging swaps | 4 | Replacing `IPasswordHasher`, `ISmsSender`, `IEmailSender`, and `IRealtimePublisher` resolves to consumer implementations |
| Core service & job pre-registration (`TryAdd`) | 3 | Pre-registered `IPasswordHasher`, `IAuthService`, `IFileService`, `IJobService`, `IJobHandlerResolver`, and `JobSchedulerService` win over built-ins, and consumer `IAdminJob` implementations are discovered and listed automatically |
| Excel import/export interface swaps | 5 | Independent replacement of `IExcelReader`, `IExcelWriter`, `IExcelTemplateBuilder`, `IImportRunner`, and `IDictTextResolver` |
| Template overrides & multi-provider appending | 2 | Overriding a single `virtual` step on `AuthService` takes effect; custom `IExternalAuthProvider` appends to the provider collection |
| Module disabling, route takeover & idempotent seeding | 3 | Disabled modules return 404; custom controllers can take over disabled routes; business seeds insert on first boot and stay idempotent on restart |

Host-level optional packages `TenonAdmin.Workflow` and `TenonAdmin.Integration` also maintain their own replaceability contract tests so their services follow the same `TryAdd*` priority guarantee.

Ready to replace a service or override a step in your own project? Continue to [Replace Built-in Services](/guide/replace-service).
