# Build a Backend Module

Using a minimal Document Management (`SampleDoc`) module as an end-to-end walkthrough, you will add an entity, service, controller, permissions, and seed data inside your own project. Once finished, regular users can only view and modify documents within their own data scope, and administrators can assign menus and permissions per role.

Before starting, make sure you have followed the [Quick Start](/guide/getting-started) and have either the sample or your own ASP.NET Core project running. All code below lives in your own business project and plugs into the framework via the `TenonAdmin` NuGet package—no changes to framework source code are needed.

::: tip If you are contributing to framework source
Only place entities and services in `TenonAdmin.Services` and controllers in `TenonAdmin.AspNetCore` when building TenonAdmin's own built-in system modules. For everyday business development, keep all code in your own project.
:::

## Reference source code

The main walkthrough is taken directly from the repository's test host, so you can inspect the complete files at any time:

- `backend/tests/TenonAdmin.TestHost/`: contains the `SampleDoc` entity, service, controller, `Program.cs` wiring, and seed data shown here—a clean reference for organization-scoped business modules.
- `backend/src/TenonAdmin.Services/Dict/`: the built-in dictionary module, useful as a reference for globally shared tables (not scoped by organization).
- `Modules/Crm/` in [tenon-example](https://github.com/Tenon-Net/tenon-example): the standalone reference app (also powering the live demo), with full CRM entities, endpoints, menu seeds, and frontend pages.

## Step 1: Define the entity and choose a base class

Before creating an entity class, decide whether its records should be isolated by organization:

- **No isolation needed** (e.g., dictionaries, global settings, announcement categories): inherit `BaseEntity`.
- **Organization isolation needed** (e.g., customers, contracts, business documents where each department sees only its own scope): inherit `DataEntity`. It adds a `CreateOrgId` column on top of `BaseEntity`, and framework queries automatically append filter conditions for the current user's data scope.

Create `SampleDoc.cs` in your project (see `backend/tests/TenonAdmin.TestHost/SampleDoc.cs`):

```csharp
using SqlSugar;
using TenonAdmin.SqlSugar;

namespace MyAdmin;

[SugarTable("sample_doc", TableDescription = "示例文档")]
public class SampleDoc : DataEntity
{
    [SugarColumn(Length = 128, ColumnDescription = "标题")]
    public string Title { get; set; } = "";
}
```

You do not need to declare or assign primary key or audit fields manually. On insert and update, the framework's database interceptors automatically populate `Id`, `CreateTime`, `CreateUserId`, `CreateOrgId`, `UpdateTime`, and `UpdateUserId`, leaving your code to focus on domain fields such as `Title`.

If a business rule requires a field to be unique, declare a unique index attribute directly on the entity:

```csharp
[SugarIndex("idx_sample_doc_title", nameof(Title), OrderByType.Asc, IsUnique = true)]
```

Whether uniqueness should be table-wide or scoped per organization depends on your domain rules.

## Step 2: Write the business service

Create the interface `ISampleDocService.cs` and implementation `SampleDocService.cs` (see `backend/tests/TenonAdmin.TestHost/SampleDocService.cs`):

```csharp
using SqlSugar;
using TenonAdmin.SqlSugar;

namespace MyAdmin;

public interface ISampleDocService
{
    Task<long> CreateAsync(string title);
    Task<IReadOnlyList<SampleDoc>> ListAsync();
    Task<bool> RenameAsync(long id, string title);
    Task<bool> DeleteAsync(long id);
}

public class SampleDocService(IRepository<SampleDoc> repo) : ISampleDocService
{
    public virtual async Task<long> CreateAsync(string title)
    {
        var doc = new SampleDoc { Title = title };
        await repo.InsertAsync(doc); // CreateOrgId is automatically populated from the current user's org
        return doc.Id;
    }

    public virtual async Task<IReadOnlyList<SampleDoc>> ListAsync() =>
        await repo.AsQueryable().OrderBy(d => d.Id).ToListAsync(); // Automatically filtered by current user's data scope

    public virtual async Task<bool> RenameAsync(long id, string title)
    {
        var doc = await repo.GetByIdAsync(id); // Returns null if missing or outside data scope
        if (doc is null) return false;
        doc.Title = title;
        return await repo.UpdateAsync(doc) > 0;
    }

    public virtual async Task<bool> DeleteAsync(long id)
    {
        if (await repo.GetByIdAsync(id) is null) return false;
        return await repo.DeleteAsync(id) > 0;
    }
}
```

Three key patterns are at work here:

1. **Query through `repo.AsQueryable()`**: the global filter automatically applies the current user's data scope, so you never write manual org-filtering `WHERE` clauses.
2. **Call `GetByIdAsync(id)` before modifying or deleting**: confirm the record is visible to the current user first, returning `false` if not. Because global query filters only apply to `SELECT`, writes rely on two layers of protection: checking visibility via `GetByIdAsync`, followed by `SqlSugarRepository` enforcing organization scope during `DataEntity` updates and deletes (unauthorized writes affect `0` rows). If you bypass the repository and call `Db.Updateable`, `Db.Deleteable`, or raw SQL directly, repository checks will not run and you must verify data ownership yourself.
3. **Mark service methods `virtual`**: if you need to extend or override a single step later, you can inherit the class and override just that method instead of duplicating the entire service.

## Step 3: Write the controller and permission attributes

Adding `[RolePermission]` to a controller action tells the framework to use the normalized request route as its permission code—no hand-typed permission strings required. Create `SampleDocController.cs` (see `backend/tests/TenonAdmin.TestHost/SampleDocController.cs`):

```csharp
using Microsoft.AspNetCore.Mvc;
using TenonAdmin.AspNetCore;
using TenonAdmin.Core;

namespace MyAdmin;

[ApiController]
[Route("api/v1/sample/doc")]
public class SampleDocController(ISampleDocService svc) : ControllerBase
{
    [HttpGet]
    [RolePermission]
    public async Task<Result<IReadOnlyList<SampleDoc>>> List() =>
        Result<IReadOnlyList<SampleDoc>>.Ok(await svc.ListAsync());

    [HttpPost]
    [RolePermission]
    [OperationLog("Create Document")]
    public async Task<Result<long>> Create([FromBody] SampleDocInput input) =>
        Result<long>.Ok(await svc.CreateAsync(input.Title));

    [HttpPut("{id}")]
    [RolePermission]
    [OperationLog("Update Document")]
    public async Task<Result<bool>> Rename(long id, [FromBody] SampleDocInput input) =>
        Result<bool>.Ok(await svc.RenameAsync(id, input.Title));

    [HttpDelete("{id}")]
    [RolePermission]
    [OperationLog("Delete Document")]
    public async Task<Result<bool>> Delete(long id) =>
        Result<bool>.Ok(await svc.DeleteAsync(id));
}

public record SampleDocInput(string Title);
```

A few practical details to keep in mind:

- **Permission code convention**: `[HttpGet]` maps to `GET:/api/v1/sample/doc`, and `[HttpPut("{id}")]` maps to `PUT:/api/v1/sample/doc/{id}`. Super administrators (whose token includes the `sadm` claim) bypass role permission checks automatically; regular users must have the matching route granted through a role.
- **Uniform response envelope**: actions can explicitly return `Result<T>.Ok(...)` or return a plain DTO—`ResultEnvelopeFilter` automatically wraps responses into the standard JSON envelope.
- **Server-side input validation**: `SampleDocInput` is kept minimal for illustration. In real modules, always validate required fields, string lengths (e.g., max 128 characters matching the entity), and domain rules on the server instead of relying solely on frontend validation.
- **Common optional attributes**:
  - `[OperationLog("Action Name")]`: records operation logs automatically and redacts sensitive parameters such as passwords (see built-in `UserController`).
  - `[Module("SampleDoc")]`: tags the controller with a module name so its routes can be toggled off via `Api:DisabledModules` in configuration (see built-in `SysLogController`).

## Step 4: Register the assembly and service in `Program.cs`

In your `Program.cs`, do two things: tell the framework about your application assembly, and register your business service (see `backend/tests/TenonAdmin.TestHost/Program.cs`):

```csharp
using Microsoft.Extensions.DependencyInjection.Extensions;
using TenonAdmin.AspNetCore;
using MyAdmin;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddTenonAdmin(builder.Configuration, o =>
{
    // Register the business assembly so entities participate in CodeFirst and controllers are mapped
    o.ApplicationAssemblies.Add(typeof(Program).Assembly);
});

// Register the business service with TryAddScoped so it can be replaced later if needed
builder.Services.TryAddScoped<ISampleDocService, SampleDocService>();

var app = builder.Build();
app.MapTenonAdmin();
app.Run();
```

For brand-new business services of your own, placing the registration before or after `AddTenonAdmin()` makes no difference. If you are replacing a built-in framework service, however, you must register it **before** `AddTenonAdmin()`. See [Replace Built-in Services](/guide/replace-service).

::: warning Forgetting `ApplicationAssemblies` leads to 404 responses
The framework discovers your business entities and controllers through `ApplicationAssemblies`. Without this line, your tables will not be created automatically and your controller routes will return `404`. If your entities or controllers live in separate class library projects, add those assemblies too.
:::

## Step 5: Verify endpoints and configure menu authorization

### 1. Check OpenAPI and basic endpoints

Start your project in the `Development` environment, open `http://localhost:5100/openapi/v1.json`, and search for `/api/v1/sample/doc`. Finding all four endpoints confirms that your assembly and controller are wired up.

Next, use a super administrator token to call the create and list endpoints and verify that a newly created title is saved and returned.

### 2. Configure menus and role permissions in the admin UI

For regular users to call the new endpoints, add a menu entry and grant permissions to a role in the admin UI:

1. Open **Menu Management** and create a new menu node:
   - Set **Type** to "Menu"
   - Set **Path** to `/sample/doc`
   - Set **Component** to `sample/doc/index` (relative frontend view path without `.vue` or `.tsx`)
   - Select `GET:/api/v1/sample/doc` as the permission route
2. To create button permissions in bulk or individually, open **Import Unmounted Routes** from the Menu Management toolbar (or **Batch Add from Routes** inside a page's Button Manager). The tool compares `GET:/api/v1/sys/menu/routes` against the current menu tree, groups endpoints by route prefix, suggests button titles and target pages, and submits through `POST /api/v1/sys/menu/batch-add` (seed `Id = 165`) inside one transaction—falling back to sequential per-item creation if only single-add permission is granted. Only "Menu" page nodes are offered as targets so imported buttons remain visible in Role Management, and sort values are normalized to non-negative integers. You can still add "Button" child nodes manually for `POST:/api/v1/sample/doc`, `PUT:/api/v1/sample/doc/{id}`, and `DELETE:/api/v1/sample/doc/{id}`.
3. Open **Role Management**, assign those menu and button permissions to a test role, and set the role's data scope (for example, "Own Org Only"). Permission changes take effect immediately.
4. Sign in with two regular accounts belonging to different organizations under that role and confirm that neither can see, rename, or delete the other's documents. Never validate permissions solely with a super administrator account, as it skips role permission checks.

If you configure a route prefix (`apiPrefix`) for your business application in **Module Management**—such as `sample` for `/api/v1/sample/...`—the route picker in Menu Management filters down to endpoints under that prefix by default, or shows all endpoints when left blank. This setting is only a UI filter and does not act as a security boundary.

## Write automated tests

Write HTTP-level integration tests with `WebApplicationFactory`: create test users in separate organizations, assign role permissions, send authenticated requests, and assert both expected responses and unauthorized access rejections. See `backend/tests/TenonAdmin.Tests/SampleDocScopeTests.cs` for a complete example.

Run the tests with:

```bash
dotnet test backend/TenonAdmin.slnx --filter "FullyQualifiedName~SampleDoc"
```

Before connecting to a production database, run your tests against both SQLite and MySQL to verify identical behavior across database dialects.

## Optional extensions

You now have a working minimal business module. As requirements grow, layer in the patterns below as needed.

### Pagination, duplicate checks, and caching

- **Pagination and sorting**: derive your query DTO from `PageInputBase` (providing `Current`, `Size`, `SortField`, and `SortOrder`), chain optional filters with `WhereIF(condition, expression)`, and finish with `.ToPagedListAsync(input.Current, input.Size)`. See `UserService.PageAsync` and `DictService.PageTypesAsync` for examples.
- **Unique field duplicate checks**: before inserting or updating a unique code, temporarily clear the soft-delete filter:
  ```csharp
  var exists = await repo.AsQueryable()
      .ClearFilter<ISoftDelete>()
      .AnyAsync(x => x.Code == input.Code);
  ```
  Otherwise, if a soft-deleted row with the same code exists in the database, your application-level check will miss it and the insert will fail on the database unique constraint.
- **Cache selectively**: ordinary paginated queries should hit the database directly. Reserve `ICacheProvider` read caching for frequently read, rarely changed data (such as dropdown dictionaries), and call `RemoveAsync` explicitly after creates, updates, or deletes (see `DictService.GetItemsByTypeAsync`). See [Backend Standards](/standard/backend) for more rules.

### Business error codes

Built-in modules use the `TenonAdmin.Core.ErrorCode` enum for numeric error codes, which the frontend translates into localized messages. Because `ErrorCode` is a framework enum, business projects cannot append values to it. In your project, you can either:

- Use return values (such as `bool` or a custom result type) to indicate "not found or access denied," as `SampleDocService` does above; or
- Define your own business exception type and translate it to the frontend's expected error envelope via a custom exception filter.

### Seed data

If a business table needs initial rows (or preset menu entries) inserted on startup, implement the generic `ISeedData<T>` interface and assign a fixed `Id` to each row so repeated startups stay idempotent. Do not implement the non-generic `ISeedData` marker interface directly, or startup will not recognize the target entity type.

Example (see `backend/tests/TenonAdmin.TestHost/SampleWidgetSeed.cs`):

```csharp
using TenonAdmin.Core;
using TenonAdmin.SqlSugar;

namespace MyAdmin;

public sealed class SampleWidgetSeed : ISeedData<SampleWidget>
{
    public IEnumerable<SampleWidget> HasData() =>
    [
        new() { Id = TenonSeedIds.ConsumerMin,     Name = "widget-a" },
        new() { Id = TenonSeedIds.ConsumerMin + 1, Name = "widget-b" },
    ];
}
```

The framework does not automatically scan business assemblies for seed classes, so register yours explicitly in `Program.cs`:

```csharp
builder.Services.TryAddEnumerable(ServiceDescriptor.Transient<ISeedData, SampleWidgetSeed>());
```

Follow these ID ranges when assigning fixed seed IDs:

| ID range | Purpose |
|---|---|
| `1` to `999` | Reserved for built-in framework seeds—do not use in business seeds |
| `1000` and up (`TenonSeedIds.ConsumerMin`) | Your business seed range; increment sequentially from `1000` per entity |
| Large 18–19 digit integers | Runtime Snowflake ID range—do not use in seeds to avoid primary key collisions |

When adding new seed rows later, continue incrementing from the highest ID ever used for that entity. Never reuse a previously deleted seed ID, or upgrading existing databases can collide with legacy rows.

Once catalogs, pages, and buttons are arranged in **Menu Management**, click **Export Seed Code** on the toolbar (or **Export Subtree Seed** in row actions) to generate a compilable `ISeedData<SysMenu>` C# class directly from the live tree:

- **ID strategy and Snowflake floor guard**: Choose between preserving valid consumer seed IDs (preventing drift on re-exports) or renumbering sequentially from a custom start ID (`>= 1000`, `TenonSeedIds.ConsumerMin`); allocation fails fast before reaching the backend's dynamic Snowflake ID floor.
- **Self-contained subtrees and keyword escaping**: When exporting a subtree whose custom parent was excluded, the generator promotes it to `ParentId = 0` with its inherited `ModuleId` so fresh databases never receive dangling parent references. Reserved C# keywords in namespace or class names are automatically `@`-escaped, ready to copy or download as `.cs` and register with `TryAddEnumerable`.

::: warning Seed ID collisions fail fast at startup
At startup, `DatabaseInitializer` validates all seed IDs for each entity. If it finds duplicate IDs, values inside the reserved `1–999` framework range, or out-of-range values, the application refuses to start and logs the exact seed class and ID so you can fix it immediately.
:::

> If you are maintaining built-in framework modules and modify fields on an existing built-in seed row, increment `SysSchemaVersion.Current` so existing databases sync the update. Adding brand-new seed rows in a business project does not require changing that version.

## Pre-commit checklist

- [ ] Selected the right entity base class for organization isolation (`DataEntity` when scoped) and avoided manually setting audit fields
- [ ] Marked service methods `virtual`; checked visibility with `GetByIdAsync` before updates/deletes; used `ClearFilter<ISoftDelete>()` for unique field duplicate checks
- [ ] Annotated controller endpoints with `[RolePermission]` and added `[OperationLog("...")]` on write actions that need an audit trail
- [ ] Added `o.ApplicationAssemblies.Add(...)` and registered business services in `Program.cs`
- [ ] Implemented generic `ISeedData<T>`, registered it in `Program.cs`, and kept fixed IDs unique starting from `1000`
- [ ] Verified menu authorization and data-scope isolation using a regular user account

## Next step: Build a frontend page for your API

Once your endpoints work and appear in `/openapi/v1.json`, build the matching admin page in your chosen frontend template:

- Using the Vue template (`web/`): [Build a Vue Page](/guide/frontend-page)
- Using the React template (`web-react/`): [Build a React Page](/guide/frontend-page-react)
