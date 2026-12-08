# AGENTS.md —— 给 AI 编码助手的项目指引

本项目是基于 **TenonAdmin** 内核（NuGet 包）的后台宿主，由 `dotnet new tenon-app` 生成。全部后台基础能力（认证 / RBAC / 多机构数据权限 / 字典 / 配置 / 定时任务 / 日志 / 上传）来自内核包，**本项目只写业务模块**。

## 新增业务模块（标准流程）

参照 `Modules/` 下的 SampleDoc 四件套（实体 / IService / Service / Controller），复制改名：

1. **实体**：机构数据隔离继承 `DataEntity`，全局表继承 `BaseEntity`；`[SugarTable("biz_xxx")]`，唯一字段加 `[SugarIndex]`。审计字段（Id / CreateTime / CreateOrgId 等）由 AOP 自动填充，**不要重复定义**。已上线表后续补列时数据库必须可空（`[SugarColumn(IsNullable = true)]`）。启动时 CodeFirst 自动建表，没有迁移脚本。
2. **Service**：主构造注入 `IRepository<T>`；需要留覆写点的方法标 `virtual`；业务错误可抛 `AdminException((ErrorCode)自选数字)`——自选数字**从 60000 起步**集中成常量类，前端语言包加 `error.code.<数字>` 键即可翻译。唯一性查重用 `.ClearFilter<ISoftDelete>()` 纳入软删行；SqlSugar 查询谓词里的布尔标记统一写 `flag == true`，兼容 SQL Server。
3. **Controller**：`[ApiController]` + `[Route("api/v1/biz/xxx")]`；每个 action 挂 `[RolePermission]`；已鉴权写操作默认由全局过滤器记入操作日志，需要可读标题或记录 GET 导出时再加 `[OperationLog("描述")]`；返回 `Result<T>.Ok(...)` 或裸返回 DTO。
4. **注册**：`Program.cs` 追加 `builder.Services.TryAddScoped<IXxxService, XxxService>();`。`ApplicationAssemblies` 已挂本程序集 → 实体自动建表、控制器自动挂路由；**缺这一挂，表不建、接口 404**。

## 铁律（违反即坏）

- **权限码 = 规范化路由**（如 `POST:/api/v1/biz/product/add`，路径参数保留 `{id}` 占位）。代码里没有权限字符串——授权在后台「角色管理 → 授权菜单」按路由勾选；超管绕过。
- **菜单/页面在后台「菜单管理」UI 添加**，不手写路由代码；`component` 填前端 `views/` 相对路径；前端业务类型、API 与多语言分别新建在 `types/<模块>.ts`、`api/<域>.ts`、`locales/ext/<locale>/<模块>.ts`，不改内置共享文件。
- **ID 类型 `ApiId`**：后端 `long` 在 JS 安全整数范围内输出数字、超界输出十进制字符串；前端统一标为 `ApiId`（`number | string`），**禁止对 ID 调用 `Number()` / `parseInt()`**。
- **种子数据**（可选预置）：实现泛型 `ISeedData<T>`，固定 Id 必须 **`>= 1000`**（`TenonSeedIds.ConsumerMin`；`[1, 999]` 归内核且禁删），上限小于启动时动态雪花地板。在 `Program.cs` 用 `TryAddEnumerable(ServiceDescriptor.Transient<ISeedData, XxxSeed>())` 注册——内核不扫描程序集找种子，忘注册＝静默不执行。
- **错误只返回数字码**，不返回文案；前端按 `msgKey` 做 i18n。
- **替换或安装可选包**：在 `AddTenonAdmin()` **之前**注册同接口实现或调用可选包扩展（`AddTenonAdminRedisCache`、`AddTenonAdminS3Storage`、`AddTenonAdminExcel`、`AddTenonAdminMailKit`、`AddTenonAdminSms`、`AddTenonAdminWebhookAlerting`、`AddTenonAdminOpenTelemetry`、`AddTenonAdmin*Auth`、`AddTenonAdminWorkflow`、`AddTenonAdminIntegration`）；`TenonAdmin.Workflow` 与 `TenonAdmin.Integration` 还须在 `AddTenonAdmin` 配置回调内调用 `o.UseWorkflow()` / `o.UseIntegration()`。`dotnet new tenon-app` 可用 `--workflow` / `--excel` / `--redis` / `--s3` / `--mailkit` / `--otel` / `--alerting` / `--sms` / `--integration` 与 `--frontend vue|react` 一次性接线，不要 fork 内核。
- **部署与多副本**：配置都在 `appsettings.json` 的 `TenonAdmin` 节；生产必配 `Jwt:SecretKey`。未显式配置 `Id:WorkerId` 时自动经文件锁或 `sys_worker_lease` 认领唯一槽位（显式重号启动即拒）；多副本部署**必须**接入 `TenonAdmin.Caching.Redis`，否则跨副本强退、权限失效与集群限流不共享。

## 第三方接入（引用了 TenonAdmin.Integration 时）

- 开放接口：控制器挂 `[OpenApi]` 与 `[OpenApiDataScope(...)]`，路由以 `api/open/v{n}/` 开头，只返回专门的 DTO，不直接返回实体。端点默认拒绝，由超级管理员在「接入应用」里逐个授权。
- 调第三方：继承 `OutboundAdapterBase`（普通调用）或 `DeliveryAdapterBase`（可靠投递），不要自己 `new HttpClient`；秘密走环境变量或机密存储，不进 `appsettings.json` 或投递载荷。
- 数据库事务里不做网络调用。要与业务原子的外呼，在同一事务里调 `IDeliveryOutbox.EnqueueAsync` 入队；`SupportsIdempotency` 只在对方确实按幂等标识去重时才返回 `true`。
- 详见 `Integrations/README.md`（用 `--integration` 生成时才有）与内核仓库 `skills/wire-integration.md`。

## 详版指南

- 内核仓库 `skills/`（新模块全流程 / 建实体 / 后端 CRUD / 双前端页面 / 定时任务 / 导入导出 / 第三方集成 / 替换服务）：https://github.com/Tenon-Net/TenonAdmin/tree/main/skills
- 文档站：https://tenon.52moyu.net/
