# Data Layer, Entities, and Auditing

TenonAdmin's data layer is built on SqlSugar. By default it manages connections through an in-process `SqlSugarScope` and automatically handles snowflake primary key generation, audit field population, soft-delete filtering, and organization data isolation. Business code can focus on domain fields, as long as you keep the boundaries in mind when bypassing the repository or writing raw SQL.

## Choosing an Entity Base Class

When designing a business table, start with two questions: does the data need organization-level isolation, and should deleted records remain recoverable? Choosing the wrong base class affects more than table columns—it changes both global query filters and how `DeleteAsync` behaves.

The five base classes form this inheritance hierarchy:

```text
PrimaryId                 Snowflake primary key Id only
  └─ AuditEntity          + Audit fields (CreateTime / CreateUserId / UpdateTime / UpdateUserId)
       ├─ BaseEntity      + Soft delete (IsDelete, implements ISoftDelete)
       │    └─ DataEntity + Organization ownership (CreateOrgId, implements IOrgScoped)
       └─ OrgAuditEntity  + Organization ownership (CreateOrgId, implements IOrgScoped)
```

| Base class | Audit fields | Soft delete | Org isolation | Supports `IRepository<T>` | Typical use |
| --- | --- | --- | --- | --- | --- |
| `PrimaryId` | No | No | No | No | Pure join tables or detail child tables, typically read and written alongside the parent table in the same transaction via `ISqlSugarClient` |
| `AuditEntity` | Yes | No | No | Yes (`DeleteAsync` performs a **physical delete**) | Tables that must be physically deleted while keeping creation/update trails, such as append-only logs or hard-deletable join tables |
| `BaseEntity` | Yes | Yes | No | Yes (`DeleteAsync` performs a **soft delete**) | Default base class for global tables without org isolation, such as dictionaries, system settings, and the org tree |
| `DataEntity` | Yes | Yes | Yes | Yes (`DeleteAsync` performs a **soft delete**) | Business tables requiring org data-scope isolation and recoverable deletion, such as customers and orders |
| `OrgAuditEntity` | Yes | No | Yes | Yes (`DeleteAsync` performs a **physical delete**) | Business tables requiring org isolation that must be physically deleted |

::: tip Do not use the C# `required` modifier on entity properties
`IRepository<TEntity>`, `ISeedData<TEntity>`, and SqlSugar's generic write methods carry a `new()` constraint, which entities with `required` members cannot satisfy. For mandatory string fields, use a non-null default (such as `public string Name { get; set; } = "";`) and rely on the database column's `NOT NULL` constraint to enforce non-null semantics.
:::

## Generic Repository `IRepository<TEntity>`

`IRepository<TEntity>` is the standard entry point for accessing the primary database, constrained to `where TEntity : AuditEntity, new()`. The framework registers it as an open generic automatically, so any entity inheriting from `AuditEntity` or its subclasses can be constructor-injected without per-entity registration.

```csharp
public class DeviceService(IRepository<Device> repo) : IDeviceService
{
    public Task<Device?> GetAsync(long id) => repo.GetByIdAsync(id);

    public Task<List<Device>> ListEnabledAsync() =>
        repo.AsQueryable()
            .Where(d => d.Enabled)
            .OrderByDescending(d => d.CreateTime)
            .ToListAsync();
}
```

Common operations:

- **Queries**: `AsQueryable`, `GetByIdAsync`, `GetFirstAsync`, and `AnyAsync` all apply soft-delete and org data-scope filters automatically.
- **Writes**: `InsertAsync`, `InsertRangeAsync`, and `UpdateAsync` automatically trigger audit field population.
- **Delete and restore**: `DeleteAsync` (soft-deletes or physically deletes based on whether the entity implements `ISoftDelete`), `HardDeleteAsync` (always physically deletes), and `RestoreAsync` (restores a soft-deleted record).
- **Native capabilities**: For joins, complex aggregations, bulk writes, or explicit transactions, call the underlying `ISqlSugarClient` API directly through `repo.Db`.

::: warning Validate ownership manually when bypassing the repository for writes
The repository includes a built-in write-path scope check for entities implementing `IOrgScoped` (`DataEntity`, `OrgAuditEntity`); attempts to modify or delete records from another organization return 0 affected rows. Calling `repo.Db.Updateable`, `repo.Db.Deleteable`, or raw SQL directly bypasses this guard, so you must verify record ownership yourself. See [Multi-Org Data Scope](/backend/data-scope) for details.
:::

## Soft Delete, Unique Index Release, and Restore

### Global Soft-Delete Filter

The soft-delete filter is registered once against the `ISoftDelete` interface when `SqlSugarScope` is initialized:

```csharp
client.QueryFilter.AddTableFilter<ISoftDelete>(e => e.IsDelete == false);
```

Every entity implementing `ISoftDelete` (`BaseEntity`, `DataEntity`, and their subclasses) automatically excludes soft-deleted rows from queries. When you genuinely need to query the recycle bin or deleted records, call `.ClearFilter<ISoftDelete>()` explicitly on the query chain.

If deleted rows unexpectedly show up in a list, check two things first: whether the entity actually implements `ISoftDelete` (merely declaring a property named `IsDelete` does not trigger the filter), and whether anything in the query pipeline called `ClearFilter`.

### Unique Index Conflict Release and Restore Check

Soft-deleted rows remain in the database table. If a table defines unique-indexed string columns (via `[SugarIndex(..., IsUnique = true)]`), simply flipping `IsDelete = true` leaves the original values occupying the unique constraint, preventing new records with the same code or name from being created.

`SqlSugarRepository<TEntity>` handles this automatically during deletion and restoration:

1. **Releasing unique columns on soft delete**: `DeleteAsync` scans the entity for unique-indexed string columns. If any exist, the repository appends a `_del_{id}` suffix to those column values within the same transaction before setting `IsDelete` to `true`, while explicitly refreshing `UpdateTime` and `UpdateUserId`.
2. **Restoring original values and checking conflicts**: `RestoreAsync(id)` fetches the soft-deleted record, strips the `_del_{id}` suffix from unique columns, and checks whether any active record already uses the restored values. On conflict, it throws `ErrorCode.RecycleUniqueConflict`; otherwise it writes back the original values and resets `IsDelete` to `false` in the same transaction.
3. **Behavior on non-soft-delete entities**: For entities that do not implement `ISoftDelete` (`AuditEntity`, `OrgAuditEntity`), `DeleteAsync` executes a physical delete directly, and `RestoreAsync` throws `NotSupportedException`.
4. **Explicit physical deletion**: Even when an entity supports soft deletion, you can call `HardDeleteAsync(id)` for data cleanup or compliance erasure to permanently remove the row. This method also enforces the org scope check for `IOrgScoped` entities.

## Automatic Audit Field Population

`SqlSugarScope` registers an `Aop.DataExecuting` hook that fills standard infrastructure fields when inserting or updating entity objects, so business code does not need to assign them manually:

| Field | Trigger | Applies to | Population rule |
| --- | --- | --- | --- |
| `Id` | Insert | `PrimaryId` and all subclasses | Generates a snowflake ID when `Id == 0`; preserves explicitly assigned values (such as seed data) as-is |
| `CreateTime` | Insert | `AuditEntity` and all subclasses | Sets the current timestamp when unset |
| `CreateUserId` | Insert | `AuditEntity` and all subclasses | Sets the current authenticated user's ID; leaves empty when there is no login context (such as background jobs) |
| `CreateOrgId` | Insert | `IOrgScoped` (`DataEntity`, `OrgAuditEntity`) | Populates from `ICurrentUser.OrgId` when unset, serving as the org data-scope anchor |
| `UpdateTime` | Full-row update | `AuditEntity` and all subclasses | Refreshes to the current timestamp on every full-row update |
| `UpdateUserId` | Full-row update | `AuditEntity` and all subclasses | Records the operator's ID when a login context is present |

::: warning Column-level updates do not trigger the `UpdateByObject` audit hook
The update branch of `Aop.DataExecuting` only runs on full-object updates (such as `repo.UpdateAsync(entity)`). When performing partial column updates with `Db.Updateable<T>().SetColumns(...)`, explicitly set `UpdateTime` and `UpdateUserId` as well if you need those audit fields updated.
:::

## Snowflake IDs and `WorkerId` Configuration

Primary keys are generated by `IIdGenerator`, backed by the built-in `SnowflakeIdGenerator` by default. Its 64-bit layout is:

```text
┌─1 bit──┬─────────41 bit─────────┬───6 bit───┬───6 bit───┐
│ sign 0 │ ms timestamp from epoch │ worker ID │ seq / ms  │
└────────┴─────────────────────────┴───────────┴───────────┘
```

- **JavaScript safe-integer compatibility**: Timestamp (41 bits) + worker ID (6 bits) + sequence (6 bits) totals 53 bits, so generated IDs always stay below `2^53`—within the browser's `Number.MAX_SAFE_INTEGER`—avoiding precision loss on the frontend. The default layout supports up to 64 nodes and 64 IDs per node per millisecond. If you replace the generator or return a `long` in a business DTO that exceeds the safe-integer range, serialization automatically falls back to a decimal string.
- **Seed data ID conventions**: The kernel reserves `[1, 999]` for built-in seed data; business projects should use fixed small integers starting from `1000` for custom seeds. At startup, `DatabaseInitializer` validates that seed IDs are unique and within the safe range so they never collide with runtime-generated snowflake IDs.
- **Worker ID allocation for single and multi-replica deployments**:
  - **Automatic allocation (recommended default)**: When `WorkerId` is not configured, a full host automatically leases and renews an available worker ID (0–63) in the primary database's `sys_worker_lease` table while holding a local file lock to prevent multi-process collisions on the same host. If the lease is lost or expires, the generator refuses to issue IDs to prevent primary-key collisions.
  - **Explicit fixed worker ID**: In environments with stable instance ordinals such as a Kubernetes StatefulSet, you can assign a worker ID (0–63) directly in configuration:

```json
{
  "TenonAdmin": {
    "Id": {
      "WorkerId": 3,
      "Epoch": "2025-03-04T00:00:00Z"
    }
  }
}
```

File locks are stored under `%ProgramData%\TenonAdmin\workerid` on Windows and `/var/lock/tenonadmin/workerid` on Linux by default, falling back to the system temp directory if the path is not writable. You can override the directory with `TenonAdmin:Id:WorkerIdLockDir`.

- **Custom epoch (optional)**: The default epoch is `2020-02-20T02:20:02Z` (matching Yitter's default epoch). When migrating from an existing Snowflake generator that differs only in its base timestamp, set `TenonAdmin:Id:Epoch` using an ISO-8601 timestamp with `Z` or an explicit UTC offset so local server timezones do not shift the value. Both ID generation and startup seed-floor validation read the configured epoch while keeping the `WorkerId` lease guard active.

::: warning Be cautious when changing the epoch on an existing database
The configured epoch must be at least 1 ms earlier than the current UTC time and within the 41-bit millisecond range (~69.7 years). Moving the epoch forward on a database that already holds generated IDs shrinks both the generated ID range and the startup seed floor, which can cause primary-key collisions or break `ORDER BY Id` ordering. Only change it when you have verified that historical and new ID ranges do not overlap.
:::

For clock safety, if the generator detects a minor clock rollback of up to 5 ms, it waits briefly for the clock to catch up; for rollbacks beyond 5 ms, it throws an exception immediately rather than risking duplicate IDs.

## Connection Management and Multiple Databases

`ISqlSugarClient` is registered as a thread-safe `SqlSugarScope` singleton. By default it connects to the primary database with `ConfigId` fixed to `TenonAdmin`, automatically enabling soft-delete filtering, org data-scope filtering, audit AOP, and SQL diagnostic logging (under category `TenonAdmin.Sql`, logging failed SQL statements and slow SQL exceeding the configured threshold).

If your application needs additional connections to a log, analytics, or legacy database, declare them under `TenonAdmin:AdditionalDatabases` and obtain a connection with `db.AsTenant().GetConnection("ConfigName")`. Keep in mind that `IRepository<T>` always targets the primary database, and secondary database tables do not participate in automatic table creation or seed initialization. See [Configure Multiple Databases](/guide/multi-database) for the full configuration reference and examples.

To learn how org data-scope filtering and multi-role merging work, continue to [Multi-Org Data Scope](/backend/data-scope). For where the data layer sits in the overall architecture, see [Backend Architecture](/backend/architecture).
