# 配置多数据库连接

当业务需要把体积增长较快的日志表拆分到独立数据库，或者需要直接读取公司已有的老业务库、报表库时，可以在同一个后端进程中同时配置多个数据库连接。其中 `TenonAdmin:Database` 始终是主库，`TenonAdmin:AdditionalDatabases` 用来挂载一个或多个副库。

这和[快速开始](/zh/guide/getting-started)中的「切换数据库类型」不同：切换数据库是把唯一的主库从 SQLite 换成 MySQL 或 PostgreSQL；多数据库连接则是主库与多个副库在同一个应用里同时在线。

## 适用场景与边界

| 常见场景 | 推荐做法 |
| --- | --- |
| 业务审计日志或历史流水增长快，想与系统表分开存放 | 新增一个独立日志副库，代码里按连接名写入 |
| 需要直接读取已有老业务库、ERP 库或报表库 | 新增一个只读或业务副库，保持过滤器和审计拦截默认关闭 |
| 想把部分统计查询分流到只读从库 | 挂载从库连接名，在业务代码中显式指定走该连接查询 |

使用前需要明确框架的边界：

- `IRepository<T>` 和直接注入的 `ISqlSugarClient` 默认始终访问**主库**，框架不会根据实体类型自动切库，也不会按租户自动切库。
- 框架不提供跨库分布式事务，也不内置自动读写分离路由，这类策略由业务代码自行控制。

## 配置副库

### 通过 `appsettings.json` 配置

主库配置保持不变，在 `TenonAdmin:AdditionalDatabases` 数组中按需添加副库。下面的配置同时挂载了日志库 `Audit` 和已有业务库 `Legacy`：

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

后台 Worker 宿主调用 `AddTenonAdminWorker` 时，同样会读取这一组配置。

### 通过代码追加

也可以在 `Program.cs` 中调用 `AddTenonAdmin` 时追加连接：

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

### 字段说明

| 字段 | 必填 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `ConfigId` | 是 | 无 | 连接唯一名称（查重不区分大小写）。不能使用主库保留名 `TenonAdmin` |
| `DbType` | 是 | `Sqlite` | 可选 `Sqlite`、`MySql`、`SqlServer`、`PostgreSQL` |
| `ConnectionString` | 是 | 无 | 数据库连接串。使用 SQLite 相对路径时，按应用根目录解析并自动创建父目录 |
| `ApplySoftDeleteFilter` | 否 | `false` | 是否启用全局软删除过滤。老业务库通常没有 `IsDelete` 列，开启会导致查询报错 |
| `ApplyDataScopeFilter` | 否 | `false` | 是否启用机构数据范围过滤。外部库通常不需要 |
| `ApplyAuditAop` | 否 | `false` | 是否自动填充雪花主键和审计字段。关闭时插入数据需要自行赋值主键 |
| `SlowSqlMillis` | 否 | `0` | 慢 SQL 告警阈值（毫秒），`<= 0` 表示关闭 |

以下配置错误会在启动调用 `AddTenonAdmin` 时直接抛出 `InvalidOperationException`，方便尽早发现：

- 数组元素为 `null`
- `ConfigId` 为空白、重复（不区分大小写，如 `Audit` 与 `audit`）或占用了保留名 `TenonAdmin`
- `ConnectionString` 为空白
- `DbType` 无法识别

## 主库与副库的默认行为差异

为了避免影响已有外部数据库的表结构和数据查询，副库默认关闭了主库上的自动建表与全局拦截：

| 机制 | 主库 | 副库默认 |
| --- | --- | --- |
| 自动建表（CodeFirst）与种子数据 | 按主库配置执行 | **不执行**（无 `EnableCodeFirst` / `EnableSeed` 开关） |
| 软删除全局过滤 | 开启 | 关闭（按需设 `ApplySoftDeleteFilter: true`） |
| 机构数据范围过滤 | 开启 | 关闭（按需设 `ApplyDataScopeFilter: true`） |
| 雪花主键与审计字段自动填充 | 开启 | 关闭（按需设 `ApplyAuditAop: true`） |
| 失败 SQL 错误日志 | 开启 | 开启 |
| 慢 SQL 告警日志 | 读 `Database:SlowSqlMillis`（默认 1000） | 读副库自身的 `SlowSqlMillis`（默认 0） |

使用副库时请牢记以下四点：

1. **不要把副库实体放进 `options.ApplicationAssemblies`**。主库启用自动建表时会扫描 `ApplicationAssemblies` 中的实体，如果把副库实体加进去，会在主库里误建同名表。
2. **副库的建表、迁移和初始数据由业务自行管理**。开发环境可通过 `GetConnection("...").CodeFirst.InitTables(...)` 建表，生产环境建议走 DBA 脚本或团队现有的迁移流程。
3. **获取连接时传入的连接名需与配置的 `ConfigId` 一致**。虽然启动查重不区分大小写，但运行时 `GetConnection` 按你配置的原始名称匹配。
4. **不要在替换整个 `ISqlSugarClient` 后再依赖 `AdditionalDatabases`**。如果你在 `AddTenonAdmin()` 之前自行注册并替换了 `ISqlSugarClient`，框架会跳过内置数据库装配，多连接需要由你自行管理。

## 端到端示例：把业务日志拆分到独立数据库

下面完整演示如何把业务日志表 `biz_audit_log` 写入上面配置好的 `Audit` 副库。

### 1. 定义实体

把副库实体放在独立程序集，或确保它不在 `options.ApplicationAssemblies` 的扫描范围内：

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

### 2. 开发环境初始化建表

在开发阶段，可以在应用启动后的初始化任务中建一次表（生产环境请改为 DBA 建表脚本）：

```csharp
var auditDb = db.AsTenant().GetConnection("Audit");
auditDb.CodeFirst.InitTables<AuditLog>();
```

### 3. 在业务服务中读写副库

注入 `ISqlSugarClient`，通过 `db.AsTenant().GetConnection("Audit")`（或 `GetConnectionScope("Audit")`）切换到指定连接。

- 如果配置了 `ApplyAuditAop: true`，且插入对象的 `Id == 0`，框架会自动填入雪花主键。
- 如果 `ApplyAuditAop` 保持默认的 `false`，插入前需注入 `IIdGenerator` 手动生成主键（或使用数据库自增主键）。

```csharp
public class AuditLogService(ISqlSugarClient db, IIdGenerator idGenerator)
{
    public async Task WriteAsync(string message)
    {
        var auditDb = db.AsTenant().GetConnection("Audit");

        await auditDb.Insertable(new AuditLog
        {
            Id = idGenerator.NextId(), // 若未开启 ApplyAuditAop，须自行赋值主键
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

### 4. 验证结果

调用 `WriteAsync("hello")` 后，再调用 `GetLatestAsync()` 应能查到新写入的记录。同时检查主库，确认主库中没有误建 `biz_audit_log` 表；如果主库出现了这张表，请检查副库实体所在的程序集是否被误加入 `ApplicationAssemblies`。

## 相关阅读

- 主库的软删除、审计字段与雪花主键规则见[数据层与审计](/zh/backend/data-layer)。
- 多组织数据权限规则见[多组织数据权限](/zh/backend/data-scope)。
- 应用启动装配与配置结构见[后端架构与启动](/zh/backend/architecture)。
