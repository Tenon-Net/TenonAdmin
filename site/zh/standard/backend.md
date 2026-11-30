# 后端开发规范

在 TenonAdmin 内核或业务模块中编写 .NET 10 后端代码时，遵循统一的架构分层、命名、数据访问与服务注册约定，可以让新增功能直接融入框架的权限、审计、多数据库与可替换体系。更多正反示例也可以查阅仓库中的 [`docs/coding-standards.md`](https://github.com/Tenon-Net/TenonAdmin/blob/main/docs/coding-standards.md)。

::: tip 核心原则
TenonAdmin 以 NuGet 包形式分发，目标是让业务项目在不修改源码的前提下替换任意内置能力。凡是新增可替换服务，必须满足三点：面向接口定义、通过 `TryAdd*` 注册、把多步流程拆成 `virtual` 方法。详细机制见[可替换性设计原理](/zh/backend/replaceability)。
:::

## 分层与依赖边界

- 依赖方向严格自上而下，禁止跨层反向引用：`Core`（核心契约）← `SqlSugar`（数据访问）← `Services`（领域服务与实体）← `AspNetCore`（宿主集成）← `TenonAdmin`（元包）。拿不准落点时先查阅[架构分层与项目结构](/zh/backend/architecture)。
- 核心包的运行时依赖只包含 `SqlSugarCore` 和 `Microsoft.*`，不要在核心包中引入其他第三方框架。
- 数据实体统一放在 `Services` 层，不要放在 `SqlSugar` 层。
- 每一层的依赖注入装配集中写在各自的 `*Setup.cs` 中（`SqlSugarSetup` → `ServicesSetup` → `TenonAdminSetup`），避免注册逻辑散落在多个文件。

## 服务设计与可替换性

内置服务的可替换能力由自动化测试 `ReplaceabilityTests` 锁定，改动相关代码时需严格遵守以下约定：

- **统一使用 `TryAdd*` 注册**：内置可替换服务一律调用 `TryAddScoped`、`TryAddSingleton` 等方法，禁止使用裸 `Add*`。这样业务项目在 `AddTenonAdmin()` 之前注册同接口实现即可生效；允许多个实现并存的扩展点（如种子数据、外部登录提供者）使用 `TryAddEnumerable` 按实现类型去重。
- **合理选择生命周期**：无状态组件注册为 `Singleton`（如密码哈希、验证码生成器、文件存储、缓存提供者、事件总线）；与数据库会话关联的业务服务注册为 `Scoped`。
- **拆分为可覆写的 `virtual` 步骤**：每个服务先定义 `I*Service` 接口，实现类中的关键方法声明为 `virtual`，并将较长的业务流程拆成职责清晰的小步骤（例如 `SessionService.EnforceConcurrencyAsync`），方便业务项目继承后只覆写其中一步。
- **保留外部程序集扫描路径**：修改实体建表扫描或控制器注册逻辑时，必须保留 `options.ApplicationAssemblies` 的挂载链路（业务实体建表与 MVC `AddApplicationPart`），否则消费方模块会静默失效。
- **目录与方法约定**：按「一个服务一个目录」组织 `I{X}Service.cs`、`{X}Service.cs`、`{X}Models.cs`；输入输出模型使用 `record`，命名遵循 `{X}Input`、`{X}PageInput`、`{X}Output`。优先使用主构造函数注入依赖，异步方法统一带 `Async` 后缀，请求处理路径上的异步方法接收 `CancellationToken`。

## 实体与数据访问

### 实体定义

- 实体类定义在 `Services/Entities/` 目录（业务项目则放在各自业务程序集的实体目录中），框架内置表统一以 `Sys*` 命名。
- 按数据隔离需求选择基类：普通表继承 `BaseEntity`（包含雪花主键 `Id`、创建与更新审计字段、软删标记 `IsDelete`）；需要按组织机构隔离的表继承 `DataEntity`（额外包含 `CreateOrgId` 字段）。
- 主键 `Id` 和创建、更新审计字段由框架 AOP 自动填充，业务代码不要手动赋值。
- 扩展信息存放在 `ExtJson` 字段中，不频繁为临时属性新增数据库列。
- 实体特性标注参考 `Entities/SysDictType.cs`，明确声明 `[SugarTable]`、唯一索引 `[SugarIndex(..., IsUnique = true)]` 以及 `[SugarColumn(Length = ..., ColumnDescription = ..., IsNullable = ...)]`。
- 如果某个业务字段在创建后不允许修改（例如编码 `Code`），应在注释中写明，并在服务的更新方法中主动忽略该字段。详见[数据层、实体与审计](/zh/backend/data-layer)。

::: danger 不要绕过 CreateOrgId 自动赋值
`DataEntity` 的 `CreateOrgId` 是多组织数据权限的过滤基准。如果该字段为空，按机构范围查询时将永远查不到该行记录。该字段由 AOP 根据当前登录用户自动填充，业务代码不要手动覆盖或跳过。详见[多组织数据权限](/zh/backend/data-scope)。
:::

### 仓储、软删查重与事务

- 业务服务通过注入 `IRepository<T>` 访问数据。常规分页查询使用 `.AsQueryable()` 并配合 `.ToPagedListAsync(current, size)` 返回 `PagedList<T>`；需要执行批量删除、原生事务或复杂 SQL 时，可直接通过 `.Db` 访问底层 `ISqlSugarClient`（如 `Db.Deleteable<T>()`、`Db.Ado.UseTranAsync(...)`）。
- 软删过滤与数据范围过滤已经注册为全局查询过滤器，普通查询不需要重复手写 `IsDelete == false` 等条件。
- **唯一性查重必须包含已软删记录**：校验唯一编码或账号是否重复时，务必调用 `.ClearFilter<ISoftDelete>().AnyAsync(...)`。否则如果数据库里存在同名软删记录，业务查重放行后会直接撞上数据库唯一索引，导致接口抛出 500 异常。
- **多步写操作必须包裹事务**：涉及多张表或多步写入的操作统一使用 `Db.Ado.UseTranAsync(...)`，任一步失败自动整体回滚。缓存失效和事件发布必须放在事务提交**之后**执行，避免事务回滚后缓存与数据库状态不一致。

## 控制器、统一返回与错误码

- **权限控制**：受角色权限控制的接口标注无参 `[RolePermission]`，权限码自动取自规范化路由（例如 `GET:/api/v1/sys/dict/type/page`），代码中不硬编码自定义权限字符串，超级管理员（`sadm`）默认放行。仅需登录态、不走细粒度权限的接口标注 `[ActiveSession]`；允许匿名访问的接口必须显式标注 `[AllowAnonymous]`（框架默认开启全局鉴权兜底）。
- **审计与模块开关**：需要记录操作审计的写接口标注 `[OperationLog(...)]`。支持整体关闭的功能模块控制器标注 `[Module("X")]`，配置 `TenonAdmin:Api:DisabledModules` 后会移除对应路由并返回 404，不影响已有数据。系统模块记录删除时受两条守卫约束：存在下挂菜单的模块禁止删除（`ErrorCode.ModuleHasMenus`），内置 `system` 模块受固定 ID 永久保护（`ErrorCode.ModuleProtected`）。
- **统一响应格式**：控制器可直接返回 DTO，由 `ResultEnvelopeFilter` 自动包装为统一返回结构；内置控制器通常显式返回 `Result<T>.Ok(...)`，让接口签名与 OpenAPI 文档更清晰（参考 `Controllers/DictController.cs`）。完整处理顺序见[请求处理流程](/zh/backend/request-pipeline)。
- **参数校验与错误码**：业务条件不满足时统一使用 `AdminException.ThrowIf(条件, ErrorCode.X)` 或抛出 `AdminException(ErrorCode)`，由 `AdminExceptionFilter` 统一转为错误响应。`ErrorCode` 是纯数字枚举（`Core/ErrorCode.cs`），后端不下发本地化文本。新增错误码时必须同步标注 `[MsgKey("error.<模块>.<语义>")]`（如 `error.dict.typeNotFound`）并在前端中英文语言包中补充对应条目，否则前端会退回显示 `error.code.{数值}`，且后端测试 `ErrorCodeLocaleConsistencyTests` 会报错。

## 缓存、事件与日志

- **缓存模式**：遵循「读穿透 + 变更时显式失效」策略，数据变更后先提交事务，再调用 `RemoveAsync` 清除缓存并按需发布领域事件（参考 `DictService.InvalidateAsync` 发布 `DictChangedEvent`）。默认的 `ChannelEventBus` 仅在单进程内生效；多副本部署时，缓存失效依赖 Redis 共享缓存，跨实例事件则需要自行替换 [`IEventBus`](/zh/backend/event-bus) 对接消息队列。
- **缓存键管理**：所有缓存逻辑键集中在 `Core/CacheKeys.cs` 维护，不要在业务代码中拼接散落的字符串；键前缀由 `TenonAdmin:Cache:KeyPrefix`（默认 `tenon:`）统一追加。
- **启用 Redis 缓存**：多实例共享缓存时安装可选包 `TenonAdmin.Caching.Redis`，并在 `AddTenonAdmin()` **之前**调用 `AddTenonAdminRedisCache`。其中传入 `IConfiguration` 的重载仅在配置 `TenonAdmin:Cache:Provider=Redis` 时接管缓存，未配置时自动退回内存缓存；直接传入连接字符串的重载则调用即生效。
- **日志规范**：使用标准 `ILogger<T>` 输出结构化日志，严禁将密码、令牌、密钥等敏感字段写入日志。

## 种子数据、命名与注释

- **种子数据幂等性**：实现 `ISeedData<TEntity>`，在 `HasData()` 中返回初始记录（返回空集合表示不写入）。种子记录必须使用固定 ID，启动时仅插入缺失记录，不会覆盖管理员在后台修改过的数据。`SyncOnUpgrade` 默认为 `false`（仅内核 `DefaultMenuSeed` 和 `DefaultModuleSeed` 开启，用于在框架升级时同步内置菜单与模块），任何允许用户在界面编辑的业务数据都不要开启该开关。
- **种子 ID 保留区间**：固定种子 ID 须遵循 `Core/TenonSeedIds.cs` 的分段约定：框架内核使用 `[1, 999]`，业务项目从 `1000` 起编号，上限不得超过启动时刻计算出的雪花 ID 下限。越界、为 `0` 或重复的种子 ID 会在启动阶段直接报错拦截。
- **命名与时间获取**：命名空间与目录结构保持一致，一类型一文件；常见后缀遵循 `Sys*`（内核实体）、`I*`（接口）、`*Service`、`*Provider`、`*Filter`、`*Attribute`。启用可空引用类型；需要获取当前时间时注入 `TimeProvider`，避免直接调用 `DateTime.Now`，方便对过期、限流与调度逻辑编写确定性测试（`SchemaVersionSeed` 等静态种子初始化除外）。
- **包版本集中管理**：新增或升级 NuGet 依赖统一在 `backend/Directory.Packages.props` 的 `<PackageVersion>` 中维护，不要在单个 `.csproj` 中写版本号；公共构建与打包元数据维护在 `backend/Directory.Build.props`。
- **代码注释**：公共类型、接口与成员使用 `/// <summary>` 写明职责、参数边界与注意事项；行内注释统一用中文，只解释「为什么要这样写」（如并发竞争、事务顺序、数据库方言差异），不复述代码字面含义。

## 提交前检查

提交代码前，按以下清单完成最小验证闭环：

1. 从真实 HTTP 接口或完整宿主调用链路验证改动，不只测单个辅助方法。
2. 运行受影响的测试类并执行一次 Release 构建，确认无编译与回归问题。
3. 只要接口路径或 DTO 结构发生变化，重新生成 Vue 与 React 两套前端的 `schema.d.ts`，并运行契约漂移检查。
4. 改动依赖注入注册、程序集扫描或控制器路由时，务必补跑 `ReplaceabilityTests`。

具体的测试命令与多数据库验证方式见[参与贡献与测试说明](/zh/community/contributing)。
