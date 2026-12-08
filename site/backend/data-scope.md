# Multi-Org Data Scope

On the same customer list endpoint, a salesperson should see only the customers they entered, a department manager should see their department and subordinate teams, and a regional director might view both the South China and North China branches. TenonAdmin handles this row filtering automatically through a global query filter and repository write-path checks, so business queries never need per-role filter branches.

## Five Data-Scope Types and Merging Rules

Data scopes are assigned on roles (stored in `sys_role_data_scope`). The `DataScopeType` enum (`Core/Security/DataScopeType.cs`) defines five scope types:

| Value | Enum name | Meaning |
| --- | --- | --- |
| 1 | `All` | All data, unrestricted by organization |
| 2 | `Org` | Current org—covers the user's primary organization and all secondary memberships |
| 3 | `OrgAndChildren` | Current org and below—primary plus secondary organizations and all their descendants |
| 4 | `Self` | Self only—data created by the current user |
| 5 | `Custom` | Custom orgs—an explicitly configured set of organization IDs |

A user can hold multiple roles at once and also belong to additional departments via the secondary-membership table `sys_user_org` (`SysUserOrg`, with optional secondary `PositionId`). Effective visibility is merged using a **union (widest-wins)** rule:

- If any enabled role has `All`, the user is unrestricted and can access all data.
- Otherwise, the kernel unions the organization ID sets across roles: `Org` adds the primary organization (`SysUser.OrgId`) and all secondary organizations, `OrgAndChildren` expands primary and secondary organizations along with all descendants, and `Custom` adds the configured organization IDs.
- If any enabled role has `Self`, a "created by self" condition is unioned on top of the organization set above.
- `SysUser.OrgId` remains the `CreateOrgId` anchor for newly created records and user-management boundary checks; filtering the user list by organization matches both primary and secondary assignments, delete guards block removing occupied orgs or positions, and hard deletion cleans up associated `SysUserOrg` rows.

Here is what different roles see when querying the same customer table:

- **Salesperson**: Holds only a `Self` role, so they only see customers whose `CreateUserId` equals their own ID.
- **Department manager**: Holds an `OrgAndChildren` role, so they see customers created under their department and all subordinate teams.
- **Cross-region director**: Holds two roles—an `Org` role (primary org: East China Branch) and a `Custom` role (South China Branch and North China Branch). The merged visibility is the union of all three branches; because no `Self` role is assigned, the extra "created by self" condition is not included.

::: tip Default policy when no scope is configured
If a user has no enabled roles, or their roles have no data scope configured, the kernel falls back to "self only" (empty org set, `IncludeSelf = true`) rather than opening access to all data, preventing accidental data leaks from missing configuration.
:::

## Enabling Data Scope on a Business Entity

Protecting a business table with multi-org data scope takes two steps.

### Step 1: Inherit an Org-Scoped Base Class

Inherit from `DataEntity` for tables that need both organization isolation and soft deletion, or from `OrgAuditEntity` for tables that need organization isolation with physical deletion. Both base classes implement `IOrgScoped` and include the `CreateOrgId` anchor column:

```csharp
[SugarTable("biz_customer")]
public class Customer : DataEntity
{
    public string Name { get; set; } = "";
    public string Phone { get; set; } = "";
}
```

Global tables that do not need org isolation—such as dictionaries, system settings, and the organization tree itself—continue inheriting from `BaseEntity` and are unaffected by the data-scope filter.

### Step 2: Query Normally Through `IRepository<T>`

Business services write ordinary queries with no manual organization checks:

```csharp
public class CustomerService(IRepository<Customer> repo) : ICustomerService
{
    public Task<List<Customer>> ListActiveAsync() =>
        repo.AsQueryable()
            .Where(c => c.Status == 1)
            .OrderByDescending(c => c.CreateTime)
            .ToListAsync();
}
```

When a request runs, the kernel appends the active scope predicate to the generated SQL automatically (for example, `AND (CreateOrgId IN (...) OR CreateUserId = ...)`). The customer list in the [tenon-example](https://github.com/Tenon-Net/tenon-example) reference app follows this exact pattern if you want to compare the entity definition and query code side by side.

### Automatic Population of `CreateOrgId`

`CreateOrgId` records the organization the creator belonged to at creation time, and business code does not need to set it on insert. The audit AOP hook in `SqlSugarSetup` reads `ICurrentUser.OrgId` (populated from the access token's `org` claim) and fills it in automatically.

::: warning Visibility when `CreateOrgId` is null
If the token flow was bypassed or the creator's account does not belong to any organization, `CreateOrgId` will be stored as `null`. Users querying with an org-based scope (`Org`, `OrgAndChildren`, `Custom`) will not match that row and will not see it. Make sure every business account subject to org isolation is assigned to an organization.
:::

## Dual Protection: Query Filters and Write-Path Guards

Data scope protects both reads and writes so a user cannot bypass a filtered list by guessing a primary key to update or delete another organization's record.

### Global Query Filter

`SqlSugarSetup` registers a single table filter for all entities implementing `IOrgScoped`:

```csharp
client.QueryFilter.AddTableFilter<IOrgScoped>(e =>
    scope.Current.IsUnrestricted == true
    || (e.CreateOrgId != null && scope.Current.OrgIds.Contains(e.CreateOrgId.Value))
    || (scope.Current.IncludeSelf == true && e.CreateUserId == scope.Current.UserId));
```

The three branches correspond to unrestricted access, matching the allowed organization set, and matching records created by the current user.

::: details Filter implementation notes
- **Matched by interface**: SqlSugar's `AddTableFilter<T>` matches only an interface or an exact entity type—not a base class—which is why the framework covers both `DataEntity` and `OrgAuditEntity` through the `IOrgScoped` interface.
- **Explicit boolean comparisons**: The properties on `scope.Current` are evaluated locally into constants before being spliced into SQL. Writing `== true` explicitly keeps the generated SQL compatible with SQL Server, which does not accept a bare boolean scalar in a `WHERE` clause.
:::

### Repository Write-Path Guard

SqlSugar's global table filters apply only to queries (`SELECT`), not to primary-key updates or deletes. To close that gap, `SqlSugarRepository<TEntity>` runs a built-in scope check before `UpdateAsync`, `DeleteAsync`, and `HardDeleteAsync`:

1. For entities implementing `IOrgScoped`, the repository first executes an existence check through the globally filtered query path to verify the target row falls within the current user's data scope.
2. If the record belongs to another organization, the write is rejected and returns 0 affected rows.

As a best practice, business services should still call `repo.GetByIdAsync(id)` before updating or deleting so they can return a clear business error when the record does not exist or is outside the caller's scope.

::: warning Validate ownership when bypassing the repository for writes
If business code skips `IRepository<T>` and calls `Db.Updateable`, `Db.Deleteable`, or raw SQL directly, the repository write-path guard does not run. Always verify that the target record belongs to the current user's data scope before executing direct writes.
:::

## Resolution Cache and Request Context

### Scope Resolution and Caching

`IDataScopeProvider.ResolveAsync(userId)` loads the user's roles and organization tree, merges them into an immutable `DataScopeResult`, and caches the result per user:

```csharp
public sealed record DataScopeResult
{
    public bool IsUnrestricted { get; init; }
    public IReadOnlyCollection<long> OrgIds { get; init; } = [];
    public bool IncludeSelf { get; init; }
    public long UserId { get; init; }

    public static readonly DataScopeResult Unrestricted = new() { IsUnrestricted = true };
    public static DataScopeResult Restricted(IReadOnlyCollection<long> orgIds, bool includeSelf, long userId) => ...;
}
```

Whenever role permissions, user-role assignments, or the organization hierarchy change, the affected cache entries are automatically invalidated. Because `DataScopeResult` is defined as a `record` with `init` properties, it serializes cleanly with `System.Text.Json` into Redis for reuse across nodes in multi-instance deployments.

### Passing Scope Within a Request

The resolved scope reaches the global query filter through `IDataScopeContext`, using an implementation suited to the execution environment:

- **HTTP requests (`HttpContextDataScopeContext`)**: Stores `DataScopeResult` in `HttpContext.Items`. Because the scope is resolved and written inside an authorization filter, an `AsyncLocal` set after an `await` inside the filter would not flow back out to the outer MVC pipeline, leaving controllers and services unable to see it. Storing it in `HttpContext.Items` keeps it reliably readable across the entire request pipeline.
- **Non-HTTP contexts (`DataScopeContext`)**: Background jobs, startup initialization, and seed execution fall back to an `AsyncLocal`-based implementation. When no scope is explicitly set, `Current` defaults to `DataScopeResult.Unrestricted`.

::: warning Do not protect custom business endpoints with `[Authorize]` alone
For HTTP requests, `[RolePermission]` and `[ActiveSession]` resolve and write the data scope into `IDataScopeContext` during authorization. If a custom business endpoint only carries ASP.NET Core's bare `[Authorize]` attribute, no scope is written and queries fall back to unrestricted access.
:::

## Troubleshooting Inactive Data Scopes

Call the same list endpoint with two ordinary accounts that have different data scopes—their results should differ, while a super-admin or an `All`-scope account sees the complete dataset. If every account returns the exact same rows, check in this order:

1. Does the entity inherit `DataEntity` or `OrgAuditEntity` (implementing `IOrgScoped`)?
2. Is `CreateOrgId` populated on the rows in the database rather than all `null`?
3. Is the endpoint decorated with `[RolePermission]` or `[ActiveSession]` so `IDataScopeContext` is populated before entering the controller?
4. If list queries filter properly but updates or deletes still cross organization boundaries, check whether the write path bypasses `IRepository<T>` by calling `Db.Updateable`, `Db.Deleteable`, or raw SQL directly.

## Extending or Replacing the Provider

If your application needs isolation along a different dimension—such as a tenant column or project group—you can replace the default `IDataScopeProvider`. Both `ResolveAsync` and `ComputeAsync` on `DataScopeProvider` are `virtual`, so you can either subclass it to override just the computation logic or write a full replacement and register it before `AddTenonAdmin()`. See [Service Replaceability](/backend/replaceability) for details.
