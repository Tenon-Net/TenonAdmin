# 数据层、实体与审计

TenonAdmin 的数据层基于 SqlSugar 构建，默认通过进程内的 `SqlSugarScope` 管理连接，并自动接管雪花主键生成、审计字段填充、软删除过滤与机构数据隔离。业务代码只需关注自身字段，同时在需要绕过仓储或手动拼 SQL 时清楚对应的边界即可。

## 实体基类选型

设计业务表时，先根据两个问题选择基类：数据是否需要按机构隔离、删除后是否需要恢复。选错基类不仅影响表字段，还会直接改变全局查询过滤器和 `DeleteAsync` 的行为。

五个基类的继承关系如下：

```text
PrimaryId                 仅含雪花主键 Id
  └─ AuditEntity          + 审计字段（CreateTime / CreateUserId / UpdateTime / UpdateUserId）
       ├─ BaseEntity      + 软删除（IsDelete，实现 ISoftDelete）
       │    └─ DataEntity + 机构归属（CreateOrgId，实现 IOrgScoped）
       └─ OrgAuditEntity  + 机构归属（CreateOrgId，实现 IOrgScoped）
```

| 基类 | 审计字段 | 软删除 | 机构隔离 | 支持 `IRepository<T>` | 典型用途 |
| --- | --- | --- | --- | --- | --- |
| `PrimaryId` | 无 | 无 | 无 | 否 | 纯关联表、主从结构的明细子表，通常通过 `ISqlSugarClient` 随主表在同一事务中读写 |
| `AuditEntity` | 有 | 无 | 无 | 是（`DeleteAsync` 为**物理删除**） | 确需彻底删除、又需保留创建与更新痕迹的表，如只增日志表、可真删的关联表 |
| `BaseEntity` | 有 | 有 | 无 | 是（`DeleteAsync` 为**软删除**） | 默认业务表基类，适合不按机构隔离的全局表，如字典、系统配置、机构树 |
| `DataEntity` | 有 | 有 | 有 | 是（`DeleteAsync` 为**软删除**） | 需要按机构数据范围隔离、且删除后可恢复的业务表，如客户、订单 |
| `OrgAuditEntity` | 有 | 无 | 有 | 是（`DeleteAsync` 为**物理删除**） | 需要按机构隔离、但必须物理删除的业务表 |

::: tip 实体属性不要使用 C# `required` 修饰符
`IRepository<TEntity>`、`ISeedData<TEntity>` 以及 SqlSugar 的泛型写方法均带有 `new()` 约束，声明了 `required` 成员的实体无法满足该约束。必填字符串字段请使用非空默认值（如 `public string Name { get; set; } = "";`），由数据库列的 `NOT NULL` 约束保证非空语义。
:::

## 泛型仓储 `IRepository<TEntity>`

`IRepository<TEntity>` 是业务服务访问主库的标准入口，约束为 `where TEntity : AuditEntity, new()`。框架以开放泛型方式自动注册，任意继承自 `AuditEntity` 及其子类的实体都可以直接通过构造函数注入使用，无需逐个登记。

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

常用方法说明：

- **查询**：`AsQueryable`、`GetByIdAsync`、`GetFirstAsync`、`AnyAsync`，均自动应用软删除与机构数据范围过滤器。
- **写入**：`InsertAsync`、`InsertRangeAsync`、`UpdateAsync`，自动触发审计字段填充。
- **删除与恢复**：`DeleteAsync`（按实体是否实现 `ISoftDelete` 自动执行软删除或物理删除）、`HardDeleteAsync`（始终执行物理删除）、`RestoreAsync`（恢复已软删除记录）。
- **原生能力**：需要联表、复杂聚合、批量写入或显式事务时，可直接通过 `repo.Db` 调用底层 `ISqlSugarClient` API。

::: warning 绕过仓储直接写库时需自行校验权限
仓储对实现 `IOrgScoped` 的实体（`DataEntity`、`OrgAuditEntity`）内置了写路径范围检查，越权修改或删除其他机构的记录会返回 0 行。如果直接调用 `repo.Db.Updateable`、`repo.Db.Deleteable` 或执行原生 SQL，将绕过这层保护，必须自行校验记录归属。详细机制见[多组织数据权限](/zh/backend/data-scope)。
:::

## 软删除、唯一索引释放与恢复

### 全局软删除过滤

软删除过滤器在初始化 `SqlSugarScope` 时按 `ISoftDelete` 接口统一注册：

```csharp
client.QueryFilter.AddTableFilter<ISoftDelete>(e => e.IsDelete == false);
```

所有实现 `ISoftDelete` 的实体（即 `BaseEntity` 与 `DataEntity` 及其子类）在查询时都会自动排除已软删除记录。如果确实需要查询回收站或已删除记录，在查询链上显式调用 `.ClearFilter<ISoftDelete>()` 即可。

如果列表里意外查出了已删除数据，优先检查两处：实体是否真正实现了 `ISoftDelete` 接口（仅定义同名 `IsDelete` 属性不会触发过滤器），以及查询链路中是否调用过 `ClearFilter`。

### 唯一索引冲突释放与恢复检测

软删除记录仍保留在数据库表中。如果表上存在唯一索引字符串列（由 `[SugarIndex(..., IsUnique = true)]` 声明），直接标记 `IsDelete = true` 会导致原值长期占用唯一约束，后续无法再新建同编码或同名称的记录。

`SqlSugarRepository<TEntity>` 在删除与恢复时自动处理这一问题：

1. **软删除时自动释放唯一列**：`DeleteAsync` 会扫描实体上的唯一索引字符串列。如果存在这类列，仓储会在同一事务内先为这些列的值追加 `_del_{id}` 后缀，再将 `IsDelete` 置为 `true`，同时显式刷新 `UpdateTime` 与 `UpdateUserId`。
2. **恢复时自动还原并检测冲突**：`RestoreAsync(id)` 会先查出已软删除记录，去掉唯一列的 `_del_{id}` 后缀，再检查还原后的值是否已被现存记录占用。若发生冲突，直接抛出业务异常 `ErrorCode.RecycleUniqueConflict`；无冲突时再在同一事务内写回原值并将 `IsDelete` 置回 `false`。
3. **非软删实体的行为**：对 `AuditEntity` 或 `OrgAuditEntity` 这类未实现 `ISoftDelete` 的实体，调用 `DeleteAsync` 会直接物理删除，调用 `RestoreAsync` 会抛出 `NotSupportedException`。
4. **显式物理删除**：即使实体支持软删除，在数据清理或合规删除等场景下，仍可调用 `HardDeleteAsync(id)` 彻底移除数据行。该方法对 `IOrgScoped` 实体同样执行机构范围检查。

## 审计字段自动填充

`SqlSugarScope` 注册了 `Aop.DataExecuting` 钩子，在插入或更新实体对象时自动补齐基础字段，业务代码不需要手动赋值：

| 字段 | 触发时机 | 生效范围 | 填充规则 |
| --- | --- | --- | --- |
| `Id` | 插入 | `PrimaryId` 及所有子类 | `Id == 0` 时自动生成雪花 ID；显式给定值（如种子数据）原样保留 |
| `CreateTime` | 插入 | `AuditEntity` 及所有子类 | 未设置时自动填当前时间 |
| `CreateUserId` | 插入 | `AuditEntity` 及所有子类 | 自动填当前登录用户 ID；无登录上下文（如后台任务）则留空 |
| `CreateOrgId` | 插入 | `IOrgScoped`（`DataEntity`、`OrgAuditEntity`） | 未设置时从 `ICurrentUser.OrgId` 自动填充，作为机构数据范围锚点 |
| `UpdateTime` | 整行更新 | `AuditEntity` 及所有子类 | 每次整行更新自动刷新为当前时间 |
| `UpdateUserId` | 整行更新 | `AuditEntity` 及所有子类 | 有登录上下文时自动记录操作人 ID |

::: warning 按列更新不会触发 `UpdateByObject` 审计钩子
`Aop.DataExecuting` 的更新分支只对整对象更新（如 `repo.UpdateAsync(entity)`）生效。如果直接调用 `Db.Updateable<T>().SetColumns(...)` 按列局部更新，需要同步记录更新时间或操作人时，请一并设置 `UpdateTime` 与 `UpdateUserId`。
:::

## 雪花 ID 与 `WorkerId` 配置

实体主键由 `IIdGenerator` 生成，默认实现是内置雪花算法 `SnowflakeIdGenerator`。其 64 位结构如下：

```text
┌─1 bit─┬────────41 bit────────┬───6 bit───┬───6 bit───┐
│ 符号 0 │ 相对纪元的毫秒时间戳    │  机器号    │  毫秒内序列  │
└───────┴──────────────────────┴───────────┴───────────┘
```

- **适配 JavaScript 安全整数**：时间戳（41 位）加机器号（6 位）加序列号（6 位）共 53 位，生成的 ID 始终小于 `2^53`，落在浏览器 `Number.MAX_SAFE_INTEGER` 范围内，不会发生前端精度丢失。默认布局最多支持 64 个节点、单机每毫秒生成 64 个 ID。如果替换为自定义发号器或业务 DTO 中存在超过安全整数范围的 `long`，序列化会自动回退为十进制字符串。
- **种子数据 ID 约定**：内核保留 `[1, 999]` 给内置种子数据，业务项目的自定义种子建议从 `1000` 起使用固定小整数。启动时 `DatabaseInitializer` 会自动校验种子 ID 是否重复以及是否落在安全区间内，避免与运行时生成的雪花 ID 冲突。
- **单机与多副本节点号分配**：
  - **自动分配（推荐默认）**：未配置 `WorkerId` 时，完整宿主启动后会在主库的 `sys_worker_lease` 表中自动申请并续约可用节点号（0 到 63），同时持有本机文件锁防止同机多进程冲突。若租约失效或过期，发号器会拒绝发号以防主键撞号。
  - **显式固定节点号**：在 Kubernetes StatefulSet 等拥有固定实例序号的环境中，可通过配置直接指定节点号（0 到 63）：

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

文件锁默认保存在 Windows 的 `%ProgramData%\TenonAdmin\workerid` 或 Linux 的 `/var/lock/tenonadmin/workerid`，目录不可写时会回退到系统临时目录，也可通过 `TenonAdmin:Id:WorkerIdLockDir` 指定目录。

- **自定义纪元（可选）**：默认纪元为 `2020-02-20T02:20:02Z`（对齐 Yitter 默认纪元）。如果从其他雪花发号系统迁移且仅基准时间不同，可通过 `TenonAdmin:Id:Epoch` 覆盖（建议使用带 `Z` 或显式时区偏移的 ISO-8601 字符串，避免不同服务器时区导致偏移）。配置后发号器与启动期种子地板校验会同步使用该纪元，且 `WorkerId` 租约守卫继续生效。

::: warning 谨慎修改已发号生产库的雪花纪元
纪元至少需早于当前 UTC 时间 1 毫秒且不超过 41 位毫秒容量上限（约 69.7 年）。对已存在数据的生产库改晚纪元会缩小生成号段与种子地板，可能导致新主键与历史数据冲突或按 `Id` 排序错位，仅在确认既有号段不重叠的迁移场景下使用。
:::

时钟安全方面，若检测到 5 毫秒以内的微小时间回拨，发号器会短暂等待时钟追平；超过 5 毫秒则直接抛出异常拒绝发号，避免生成重复主键。

## 连接管理与多数据库

`ISqlSugarClient` 以线程安全的 `SqlSugarScope` 单例注册。默认连接主库，其 `ConfigId` 固定为 `TenonAdmin`，并自动开启软删除过滤、机构数据范围过滤、审计 AOP 以及 SQL 诊断日志（日志类别为 `TenonAdmin.Sql`，自动记录执行失败的 SQL 与超过阈值的慢 SQL）。

如果业务需要额外连接日志库、统计库或遗留业务库，可在 `TenonAdmin:AdditionalDatabases` 中声明副库，再通过 `db.AsTenant().GetConnection("配置名")` 获取对应连接。注意 `IRepository<T>` 始终访问主库，副库的表也不会参与主库的自动建表与种子初始化。完整配置项与示例见[配置多数据库](/zh/guide/multi-database)。

想了解机构数据范围的过滤逻辑与多角色合并规则，请继续阅读[多组织数据权限](/zh/backend/data-scope)；如需了解数据层在整体分层中的位置，见[后端架构](/zh/backend/architecture)。
