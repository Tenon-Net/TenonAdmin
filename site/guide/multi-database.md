# Configure Multiple Databases

When fast-growing log tables need their own database, or when your application has to read from an existing legacy or reporting database, you can attach multiple database connections to the same backend process. `TenonAdmin:Database` always defines the primary database, and `TenonAdmin:AdditionalDatabases` mounts one or more secondary connections alongside it.

Unlike switching the database provider in [Quick Start](/guide/getting-started)—which replaces the single primary database from SQLite to MySQL or PostgreSQL—multi-database configuration keeps the primary database and one or more secondary databases online at the same time in a single process.

## Use Cases & Boundaries

| Common Scenario | Recommended Approach |
| --- | --- |
| Audit logs or historical transaction records grow quickly and should live outside the system database | Add a dedicated log database and write to it by connection name |
| Read directly from an existing legacy, ERP, or reporting database | Add a read-only or business secondary connection with filters and audit AOP left off |
| Offload heavy reporting queries to a read replica | Register the replica connection name and explicitly query it in business services |

Keep the framework boundaries in mind before adopting multiple connections:

- `IRepository<T>` and the directly injected `ISqlSugarClient` always target the **primary database** by default. The framework does not auto-switch databases by entity type or tenant.
- The framework does not provide cross-database distributed transactions or automatic read/write splitting. Handle those patterns explicitly in your business code.

## Configuring Additional Databases

### Via `appsettings.json`

Leave the primary `Database` section as is and add entries under `TenonAdmin:AdditionalDatabases`. The example below attaches a dedicated `Audit` log database and an existing `Legacy` MySQL database:

```json
{
  "TenonAdmin": {
    "Database": {
      "DbType": "Sqlite",
      "ConnectionString": "Data Source=./data/admin.db",
      "EnableCodeFirst": true,
      "EnableSeed": true
    },
    "AdditionalDatabases": [
      {
        "ConfigId": "Audit",
        "DbType": "Sqlite",
        "ConnectionString": "Data Source=./data/audit.db",
        "ApplyAuditAop": true
      },
      {
        "ConfigId": "Legacy",
        "DbType": "MySql",
        "ConnectionString": "Server=127.0.0.1;Port=3306;Database=legacy;User ID=app;Password=***;",
        "ApplySoftDeleteFilter": false,
        "ApplyDataScopeFilter": false,
        "ApplyAuditAop": false
      }
    ]
  }
}
```

Background worker hosts calling `AddTenonAdminWorker` read the same configuration block.

### Via Code

You can also append connections in `Program.cs` when calling `AddTenonAdmin`:

```csharp
builder.Services.AddTenonAdmin(builder.Configuration, opt =>
{
    opt.AdditionalDatabases.Add(new AdminDatabaseConnectionOptions
    {
        ConfigId = "Audit",
        DbType = "Sqlite",
        ConnectionString = "Data Source=./data/audit.db",
        ApplyAuditAop = true,
    });
});
```

### Configuration Options

| Field | Required | Default | Description |
| --- | --- | --- | --- |
| `ConfigId` | Yes | None | Unique connection name (duplicate check is case-insensitive). Cannot use the reserved primary name `TenonAdmin` |
| `DbType` | Yes | `Sqlite` | Supported values: `Sqlite`, `MySql`, `SqlServer`, `PostgreSQL` |
| `ConnectionString` | Yes | None | Database connection string. Relative SQLite paths are resolved against the application root directory and parent folders are created automatically |
| `ApplySoftDeleteFilter` | No | `false` | Enable the global soft-delete filter. Legacy databases usually lack an `IsDelete` column, so enabling this will break queries |
| `ApplyDataScopeFilter` | No | `false` | Enable organization data-scope filtering. External databases typically do not need it |
| `ApplyAuditAop` | No | `false` | Auto-populate Snowflake primary keys and audit fields. When disabled, assign primary keys yourself before inserting |
| `SlowSqlMillis` | No | `0` | Slow SQL warning threshold in milliseconds; `<= 0` disables slow SQL warnings |

The following invalid settings throw `InvalidOperationException` immediately during `AddTenonAdmin` startup so problems surface early:

- Any `null` item in `AdditionalDatabases`
- Blank `ConfigId`, duplicate `ConfigId` (case-insensitive, such as `Audit` and `audit`), or the reserved name `TenonAdmin`
- Blank `ConnectionString`
- Unrecognized `DbType`

## Default Behavior: Primary vs. Additional Databases

To avoid altering schemas or breaking queries on external databases, secondary connections turn off automatic table creation and global interceptors by default:

| Mechanism | Primary Database | Secondary Database Default |
| --- | --- | --- |
| CodeFirst schema creation & seed data | Follows primary settings | **Disabled** (no `EnableCodeFirst` / `EnableSeed` switches) |
| Global soft-delete filter | Enabled | Disabled (set `ApplySoftDeleteFilter: true` if needed) |
| Organization data-scope filter | Enabled | Disabled (set `ApplyDataScopeFilter: true` if needed) |
| Auto Snowflake ID & audit fields | Enabled | Disabled (set `ApplyAuditAop: true` if needed) |
| Failed SQL error logging | Enabled | Enabled |
| Slow SQL warning logging | Reads `Database:SlowSqlMillis` (default `1000`) | Reads the connection's own `SlowSqlMillis` (default `0`) |

Keep four rules in mind when working with secondary databases:

1. **Do not include secondary-database entities in `options.ApplicationAssemblies`.** When CodeFirst is enabled on the primary database, it scans `ApplicationAssemblies` and creates tables for all discovered entities—including secondary entities would create those tables in the primary database by mistake.
2. **Manage secondary schemas, migrations, and seed data yourself.** In development you can call `GetConnection("...").CodeFirst.InitTables(...)`; in production use DBA scripts or your team's existing migration workflow.
3. **Pass the exact configured `ConfigId` when resolving a connection.** Startup duplicate checks are case-insensitive, but runtime `GetConnection` lookups match the exact name you configured.
4. **Do not rely on `AdditionalDatabases` if you replaced `ISqlSugarClient`.** If you register your own `ISqlSugarClient` before `AddTenonAdmin()`, the kernel skips its built-in database setup, and you are responsible for managing multiple connections yourself.

## End-to-End Example: Splitting Business Logs into a Dedicated Database

This walkthrough stores a business log table `biz_audit_log` in the `Audit` secondary database configured above.

### 1. Define the Entity

Place the entity in a separate assembly or make sure it is excluded from `options.ApplicationAssemblies`:

```csharp
using SqlSugar;

[SugarTable("biz_audit_log")]
public class AuditLog
{
    [SugarColumn(IsPrimaryKey = true)]
    public long Id { get; set; }

    [SugarColumn(Length = 512)]
    public string Message { get; set; } = "";

    public DateTime CreateTime { get; set; }
}
```

### 2. Initialize the Table in Development

During development, you can initialize the table once during application startup (switch to DBA scripts for production):

```csharp
var auditDb = db.AsTenant().GetConnection("Audit");
auditDb.CodeFirst.InitTables<AuditLog>();
```

### 3. Read and Write in a Business Service

Inject `ISqlSugarClient` and switch to the secondary connection with `db.AsTenant().GetConnection("Audit")` (or `GetConnectionScope("Audit")`).

- With `ApplyAuditAop: true`, the framework automatically assigns a Snowflake ID when inserting an entity whose `Id == 0`.
- With `ApplyAuditAop` left at its default `false`, inject `IIdGenerator` to generate the ID before inserting (or use a database identity column).

```csharp
public class AuditLogService(ISqlSugarClient db, IIdGenerator idGenerator)
{
    public async Task WriteAsync(string message)
    {
        var auditDb = db.AsTenant().GetConnection("Audit");

        await auditDb.Insertable(new AuditLog
        {
            Id = idGenerator.NextId(), // Assign Id explicitly when ApplyAuditAop is false
            Message = message,
            CreateTime = DateTime.Now,
        }).ExecuteCommandAsync();
    }

    public Task<List<AuditLog>> GetLatestAsync(int take = 20)
    {
        var auditDb = db.AsTenant().GetConnection("Audit");

        return auditDb.Queryable<AuditLog>()
            .OrderByDescending(x => x.Id)
            .Take(take)
            .ToListAsync();
    }
}
```

### 4. Verify the Result

Call `WriteAsync("hello")` and then `GetLatestAsync()`—the newly inserted record should be returned. Check the primary database as well to confirm that `biz_audit_log` was **not** created there; if it was, verify that the entity's assembly was not accidentally added to `ApplicationAssemblies`.

## Related Reading

- Soft delete, audit fields, and Snowflake primary key conventions on the primary database: [Data Layer, Entities & Auditing](/backend/data-layer).
- Multi-organization data permissions: [Multi-Org Data Permissions](/backend/data-scope).
- Startup assembly and configuration layout: [Architecture & Project Structure](/backend/architecture).
