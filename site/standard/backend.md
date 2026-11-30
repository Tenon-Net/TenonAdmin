# Backend Standards

Following consistent layering, naming, data-access, and service-registration conventions when writing .NET 10 code in the TenonAdmin kernel or a business module lets new features work directly with the framework's permissions, auditing, multi-database support, and replaceability system. For more positive and negative examples, see [`docs/coding-standards.md`](https://github.com/Tenon-Net/TenonAdmin/blob/main/docs/coding-standards.md) in the repository.

::: tip Core Principle
TenonAdmin ships as NuGet packages so that business projects can replace any built-in capability without modifying the source code. Every new replaceable service must meet three requirements: define an interface, register with `TryAdd*`, and split multi-step workflows into `virtual` methods. See [Replaceability Design](/backend/replaceability) for details.
:::

## Layering and Dependency Boundaries

- Dependencies point strictly downward, with no upward or cross-layer shortcuts: `Core` (core contracts) ← `SqlSugar` (data access) ← `Services` (domain services and entities) ← `AspNetCore` (host integration) ← `TenonAdmin` (meta-package). If you are unsure where new code belongs, check [Architecture & Project Structure](/backend/architecture) first.
- Core packages take runtime dependencies on `SqlSugarCore` and `Microsoft.*` only. Do not pull other third-party frameworks into core packages.
- Keep data entities in the `Services` layer, not in the `SqlSugar` layer.
- Centralize each layer's dependency injection registrations in its own `*Setup.cs` file (`SqlSugarSetup` → `ServicesSetup` → `TenonAdminSetup`) instead of scattering them across multiple files.

## Service Design and Replaceability

Built-in service replaceability is locked by the automated `ReplaceabilityTests` suite. Follow these rules whenever you touch service code or DI wiring:

- **Register with `TryAdd*`**: Always register built-in replaceable services with `TryAddScoped`, `TryAddSingleton`, and similar `TryAdd*` methods—never bare `Add*`. This ensures a consumer registration placed before `AddTenonAdmin()` wins. Extension points that allow multiple implementations (such as seed data or external login providers) use `TryAddEnumerable` so registrations are deduplicated by implementation type.
- **Pick the right lifetime**: Register stateless components as `Singleton` (password hashers, captcha generators, file storage, cache providers, event bus). Register business services tied to a database session as `Scoped`.
- **Break workflows into `virtual` steps**: Define an `I*Service` interface first, mark key implementation methods as `virtual`, and split longer workflows into small, focused steps (such as `SessionService.EnforceConcurrencyAsync`) so business projects can subclass and override a single step.
- **Preserve external assembly scanning**: When modifying entity table-creation scanning or controller registration, preserve the `options.ApplicationAssemblies` pipeline (business entity table creation and MVC `AddApplicationPart`). Otherwise consumer modules will fail silently.
- **Directory and method conventions**: Organize services with one directory per service containing `I{X}Service.cs`, `{X}Service.cs`, and `{X}Models.cs`. Use `record` types for input and output models named `{X}Input`, `{X}PageInput`, and `{X}Output`. Prefer primary constructors for dependency injection, give async methods an `Async` suffix, and accept a `CancellationToken` on request-path async methods.

## Entities and Data Access

### Entity Definitions

- Define built-in entity classes under `Services/Entities/` (business projects place theirs in the entity directory of their own business assembly). Framework tables use the `Sys*` prefix.
- Choose the base class according to data-isolation needs: ordinary tables inherit from `BaseEntity` (snowflake primary key `Id`, create/update audit fields, and soft-delete flag `IsDelete`); tables requiring organization-level isolation inherit from `DataEntity` (which adds `CreateOrgId`).
- Primary key `Id` and create/update audit fields are populated automatically by framework AOP. Never assign them manually in business code.
- Store extensible attributes in `ExtJson` instead of repeatedly adding columns for temporary fields.
- Follow `Entities/SysDictType.cs` for mapping attributes: explicitly declare `[SugarTable]`, unique indexes `[SugarIndex(..., IsUnique = true)]`, and `[SugarColumn(Length = ..., ColumnDescription = ..., IsNullable = ...)]`.
- When a business field must not change after creation (such as `Code`), document that rule in comments and ignore the field in the service's update method. See [Data Layer, Entities & Auditing](/backend/data-layer) for details.

::: danger Never Bypass Automatic `CreateOrgId` Assignment
`CreateOrgId` on `DataEntity` anchors multi-organization data permissions. If it is empty, organization-scoped queries will never return that row. AOP populates this field from the current signed-in user automatically—do not manually overwrite or skip it in business code. See [Multi-Org Data Permissions](/backend/data-scope).
:::

### Repositories, Soft-Delete Uniqueness Checks, and Transactions

- Business services access data through an injected `IRepository<T>`. Use `.AsQueryable()` with `.ToPagedListAsync(current, size)` to return `PagedList<T>` for standard pagination. For bulk deletes, native transactions, or complex SQL, drop down to the underlying `ISqlSugarClient` via `.Db` (for example `Db.Deleteable<T>()` or `Db.Ado.UseTranAsync(...)`).
- Soft-delete and data-scope filters are registered as global query filters, so regular queries do not need manual `IsDelete == false` checks.
- **Include soft-deleted rows in uniqueness checks**: When checking whether a unique code or account already exists, call `.ClearFilter<ISoftDelete>().AnyAsync(...)`. Otherwise, if a soft-deleted row shares the same value, the check will pass and the insert will hit the database unique index, returning an unhandled 500 error.
- **Wrap multi-step writes in a transaction**: Use `Db.Ado.UseTranAsync(...)` for writes spanning multiple tables or steps so any failure rolls back the entire operation. Execute cache invalidation and event publishing **after** the transaction commits, preventing cache and database state from diverging on rollback.

## Controllers, Unified Responses, and Error Codes

- **Permissions**: Decorate role-protected endpoints with parameterless `[RolePermission]`. The permission code is derived automatically from the normalized route (for example `GET:/api/v1/sys/dict/type/page`)—never hardcode custom permission strings. Super administrators (`sadm`) bypass this check by default. Use `[ActiveSession]` for endpoints that require a valid login without granular permissions, and explicitly add `[AllowAnonymous]` for public endpoints (global authentication fallback is enabled by default).
- **Auditing and module switches**: Mark write endpoints that need audit trails with `[OperationLog(...)]`. Mark controllers that belong to a toggleable module with `[Module("X")]`; adding the module to `TenonAdmin:Api:DisabledModules` removes its routes and returns 404 without touching existing data. Deleting a system module record enforces two guards: a module with attached menus cannot be deleted (`ErrorCode.ModuleHasMenus`), and the built-in `system` module is permanently protected by a fixed ID (`ErrorCode.ModuleProtected`).
- **Unified response format**: Controllers can return a DTO directly and let `ResultEnvelopeFilter` wrap it into the standard envelope, though built-in controllers typically return `Result<T>.Ok(...)` explicitly to keep signatures and OpenAPI output clear (see `Controllers/DictController.cs`). See [Request Pipeline](/backend/request-pipeline) for the full execution order.
- **Validation and error codes**: Use `AdminException.ThrowIf(condition, ErrorCode.X)` or throw `AdminException(ErrorCode)` when business conditions fail; `AdminExceptionFilter` converts them into standard error responses. `ErrorCode` is a numeric enum (`Core/ErrorCode.cs`), and the backend never sends localized messages. Whenever you add a new error code, annotate it with `[MsgKey("error.<module>.<meaning>")]` (such as `error.dict.typeNotFound`) and add matching entries in both the Chinese and English frontend locale files. Missing entries fall back to `error.code.{number}` in the UI and fail `ErrorCodeLocaleConsistencyTests`.

## Caching, Events, and Logging

- **Caching pattern**: Follow read-through caching with explicit invalidation. Commit the transaction first, then call `RemoveAsync` to clear affected keys and publish domain events as needed (see `DictService.InvalidateAsync` publishing `DictChangedEvent`). The default `ChannelEventBus` works within a single process only. In multi-replica deployments, cache invalidation relies on shared Redis caching, and cross-instance events require replacing [`IEventBus`](/backend/event-bus) with a message queue.
- **Cache key management**: Keep all logical cache keys in `Core/CacheKeys.cs` instead of assembling scattered string literals in business code. The provider appends `TenonAdmin:Cache:KeyPrefix` (default `tenon:`) uniformly.
- **Enabling Redis caching**: For multi-instance shared caching, install the optional `TenonAdmin.Caching.Redis` package and call `AddTenonAdminRedisCache` **before** `AddTenonAdmin()`. The overload taking `IConfiguration` takes over only when `TenonAdmin:Cache:Provider=Redis` is set, falling back to in-memory caching otherwise; the overload taking a connection string takes effect immediately on call.
- **Logging**: Emit structured logs through standard `ILogger<T>`. Never write passwords, tokens, secrets, or other sensitive fields to logs.

## Seed Data, Naming, and Comments

- **Idempotent seed data**: Implement `ISeedData<TEntity>` and return initial rows from `HasData()` (return an empty collection to skip seeding). Seed records must use fixed IDs so startup inserts only missing rows without overwriting changes administrators made in the UI. `SyncOnUpgrade` defaults to `false` (enabled only on the kernel's `DefaultMenuSeed` and `DefaultModuleSeed` to sync built-in menus and modules across framework upgrades); never enable it on business data that users edit in the UI.
- **Reserved seed ID ranges**: Fixed seed IDs follow the ranges in `Core/TenonSeedIds.cs`: `[1, 999]` is reserved for the framework kernel, while business projects start at `1000` and must stay below the snowflake ID floor calculated at startup. Out-of-range, zero, or duplicate seed IDs are rejected at startup.
- **Naming and time**: Match namespaces to directory paths with one type per file, using standard suffixes `Sys*` (kernel entities), `I*` (interfaces), `*Service`, `*Provider`, `*Filter`, and `*Attribute`. Nullable reference types are enabled. Inject `TimeProvider` instead of calling `DateTime.Now` so expiration, rate-limiting, and scheduling logic remains deterministically testable (static seed initialization such as `SchemaVersionSeed` is the exception).
- **Centralized package versions**: Manage new or upgraded NuGet packages under `<PackageVersion>` in `backend/Directory.Packages.props` instead of specifying versions in individual `.csproj` files. Shared build and packaging metadata lives in `backend/Directory.Build.props`.
- **Code comments**: Document public types, interfaces, and members with `/// <summary>` covering responsibilities, parameter boundaries, and caveats. Write inline comments in Chinese to explain *why* the code is written that way (such as concurrency races, transaction ordering, or database dialect differences), rather than restating what the code literally does.

## Pre-Commit Checklist

Run through this minimal verification loop before committing changes:

1. Verify the change through a real HTTP endpoint or full host call path rather than testing only a single helper method.
2. Run the affected test classes and a `Release` build to catch compilation or regression issues.
3. Whenever endpoint paths or DTO shapes change, regenerate `schema.d.ts` for both the Vue and React frontends and run the contract-drift check.
4. Whenever you modify DI registrations, assembly scanning, or controller routing, run `ReplaceabilityTests`.

For exact test commands and multi-database verification steps, see [Contributing and Testing Guide](/community/contributing).
