# TenonAdmin 仓库架构与验证参考

处理后端架构、双前端接入、本地联调环境或 CI 流水线时按需查阅对应章节。全局产品契约与任务路由见 [AGENTS.md](../../AGENTS.md)。

## Commands

后端（在仓库根目录运行；解决方案是 `.slnx` 而非 `.sln`）：
```bash
dotnet build backend/TenonAdmin.slnx -c Release
dotnet test  backend/TenonAdmin.slnx                                                 # xUnit + WebApplicationFactory，默认 SQLite
dotnet test  backend/TenonAdmin.slnx --filter "FullyQualifiedName~DataScopeTests"    # 定向运行单个测试类/方法
dotnet run   --project backend/samples/MinimalHost                                   # 零配置启动 http://localhost:5100
```
示例宿主位于 `backend/samples/`：`MinimalHost`（全功能开发宿主）、`WorkerHost`（纯 Generic Host 后台任务节点）、`IntegrationSample` + `IntegrationMockPartner`（第三方集成端到端样板）。

其他数据库方言测试：
```bash
# MySQL
TENON_TEST_DBTYPE=MySql TENON_TEST_MYSQL="Server=127.0.0.1;Port=3306;User ID=root;Password=root;AllowPublicKeyRetrieval=true;SSL Mode=None;" dotnet test backend/TenonAdmin.slnx

# PostgreSQL（启用模板库克隆避免重复 CodeFirst）
TENON_TEST_DBTYPE=PostgreSQL TENON_TEST_POSTGRESQL="Server=127.0.0.1;Port=5432;User ID=postgres;Password=postgres;" TENON_TEST_POSTGRESQL_TEMPLATE=1 dotnet test backend/TenonAdmin.slnx
```
SQL Server 不要直接串行跑整套 `dotnet test`：启用 `TENON_TEST_SQLSERVER_TEMPLATE=1`（备份恢复独立测试库，CodeFirst 专项测试仍走原路径），并按 CI 用 `python3 scripts/test-backend-shard.py --shard 1..4 --count 4` 分四片运行；分片脚本自检可运行 `python3 -B scripts/test_backend_shard_test.py`。

前端（Node.js `>= 22.12`，分别在 `web/` 或 `web-react/` 下独立执行）：
```bash
npm run dev          # Vite 开发服（web 默认 :5173，dev.sh 下 :5175；web-react 固定 :5174），代理 /api 与 /openapi 到 :5100（可由 TENON_API_TARGET 覆盖）
npm run lint         # oxlint（lint:fix 自动修复）
npm run typecheck    # web: vue-tsc --noEmit；web-react: tsc --noEmit
npm test             # Vitest 单元测试（web-react 全量内存紧张时拆 3 片：npx vitest run --shard=1/3..3/3）
npm run build        # 类型检查 + Vite 生产构建（predev/prebuild 自动执行 gen:icons）
npm run gen:api      # 从运行中的后端重生成 src/api/schema.d.ts
npm run test:e2e     # Playwright E2E（第三方集成专项：npm run test:e2e:integration）
```

全栈契约与代理指令校验（在仓库根目录执行）：
```bash
git config core.hooksPath .githooks          # 每个克隆执行一次，启用 pre-push 钩子
node scripts/check-contract-drift.mjs        # 自起 Development MinimalHost 重生成双端 schema 并比对工作区
node scripts/check-agent-guidance.mjs        # 校验 AGENTS/skills/docs 入口元数据、相对链接与根标记
node --test scripts/check-agent-guidance.test.mjs
```

一键起停全套本地开发环境：macOS/Linux 用 `./dev.sh` 与 `./stop.sh`（日志在 `.dev/`）；Windows 用 `dev.bat` 与 `stop.bat`。

NuGet 依赖版本**集中管理**在 `backend/Directory.Packages.props`（`<PackageVersion>`），严禁在单个 `.csproj` 内写版本号；共享构建/打包元数据在 `backend/Directory.Build.props`。

## Backend architecture

**核心包分层**（依赖严格单向向下，越层即破契约）：

```text
TenonAdmin.Core        纯契约：接口(I*Provider/I*Service)、Options、Result<T>、ErrorCode、AdminException。零 SqlSugar / ASP.NET 依赖。
   ↑
TenonAdmin.SqlSugar    数据访问：ISqlSugarClient 单例(SqlSugarScope)、IRepository<>、实体基类、CodeFirst DatabaseInitializer、种子运行器。
   ↑
TenonAdmin.Services    领域层：Sys* 实体、*Service 实现、RBAC/数据范围/安全策略 Provider、事件总线、内置定时任务引擎。实体放本层，不放 SqlSugar 层。
   ↑
TenonAdmin.AspNetCore  宿主集成：AddTenonAdmin/MapTenonAdmin、JWT、[RolePermission]/[ActiveSession] 过滤器、信封/异常/操作日志过滤器、内置 Controllers、SignalR Hub。

TenonAdmin             元包：仅引用 AspNetCore，消费方安装此包拉齐内核全栈。
```

各层通过 `*Setup.cs` 扩展装配（`SqlSugarSetup` → `ServicesSetup` → `TenonAdminSetup`），`AddTenonAdmin` 是组合根。

**可选卫星包**（按需安装，保持核心四包仅依赖 `SqlSugarCore` + `Microsoft.*`）：
- `TenonAdmin.Caching.Redis`：`AddTenonAdminRedisCache(config)`（多副本部署必装；未配 `Provider=Redis` 时为空操作）。
- `TenonAdmin.Storage.S3`：`AddTenonAdminS3Storage(config)`（S3 兼容对象存储 `IFileStorage` + `IS3FilePresigner`，纯 BCL `HttpClient` + AWS SigV4；未配 `TenonAdmin:Upload:Provider=S3` 时为空操作）。
- `TenonAdmin.Excel`：`AddTenonAdminExcel()`（MiniExcel + OpenXml 导入导出编解码；未装时抛 `46001`）。
- `TenonAdmin.Email.MailKit`：`AddTenonAdminMailKit()`（复用 `TenonAdmin:Email`，补齐 465 端口 `SslOnConnect` 隐式 TLS）。
- `TenonAdmin.Auth.{WeCom,DingTalk,GitHub,WeChat}`：`AddTenonAdmin*Auth(config)`（外部登录 Provider；通用 OIDC 已内置于 `AspNetCore`）。
- `TenonAdmin.Workflow`：`AddTenonAdminWorkflow(config)` + `o.UseWorkflow()`（AI 原生人工审批、Webhook 节点、shadow-only AI 决策、Outbox；详见 `docs/workflow/README.md`）。
- `TenonAdmin.Integration`：`AddTenonAdminIntegration(config)` + `o.UseIntegration()`（开放接口 `[OpenApi]`、应用凭据与数据范围、出站 SSRF 防护、事务内可靠投递）。

所有 `AddTenonAdmin*` 扩展都必须在 `AddTenonAdmin()` **之前**调用，才能在 `TryAdd*` 中胜出。

**可替换性模型**（`ReplaceabilityTests` 与 `WorkflowReplaceabilityTests` 锁定的核心契约）：
- 内置可替换服务一律用 **`TryAdd*`** 注册，消费方前置注册同接口即覆盖；严禁改用裸 `Add*`。
- 长业务方法拆为细粒度 `virtual` 步骤（模板方法），消费方继承覆写单步即可；覆写含尾随可选构造参数的服务（如 `AuthService`）时须一并转发可选依赖，避免 MFA/SSO 等能力因 `null` 直通。
- 消费方程序集经 `options.ApplicationAssemblies` 并入：实体自动参与 CodeFirst 建表，控制器经 `AddApplicationPart` 挂载路由（`AddTenonAdminWorker` 同理扫描 `Services` 与业务实体）。修改扫描或路由注册时绝不能破坏此路径。

**请求管道**（已认证请求按序流经）：
1. **认证**：Microsoft JWT Bearer，保留原始 claim 名（`sub`、`sid`、`sadm`、`unique_name`）；401 统一塑形为信封码 `40006`。支持默认 body/localStorage 刷新令牌模式与可选 `HttpOnly` Cookie + 双提交 CSRF 模式（`Security:Session:CookieMode`）。
2. **授权与会话校验**：`[RolePermission]` 以规范化路由 `{METHOD}:/{route template}`（如 `GET:/api/v1/sys/position/page`）作为权限码，代码中无魔法权限串；超管（`sadm`）放行。`[RolePermission]` 与登录态通用 `[ActiveSession]` 均校验会话活跃态（强退即时生效，SignalR 连接同步校验）并解析当前用户机构数据范围写入 `IDataScopeContext`（走 `HttpContext.Items` 而非 `AsyncLocal`）。
3. **数据范围与资源边界**：除业务 `DataEntity` 全局过滤外，用户/机构管理受调用者机构范围约束，角色分配受 `SysRole.IsDelegatable` 与 `IRoleGrantPolicy` 约束，文件管理对非超管执行上传者归属隔离。
4. **信封、错误与大整数序列化**：`ResultEnvelopeFilter` 包装返回值为 `Result<T>`；业务异常 `AdminException(ErrorCode)` 由 `AdminExceptionFilter` 转为数字码 + `msgKey`（文案只在前端翻译）。MVC 与 SignalR 对 JS 安全整数范围内的 `long` 输出数字，超出范围输出十进制字符串。已鉴权写操作默认由 `OperationLogFilter` 记录审计日志（开放接口等通过 `ISkipOperationLogMetadata` 退出并改记入站日志）。

**数据层与零配置启动**：
- `SqlSugarScope` 线程安全单例，全局挂载软删（`ISoftDelete` → `IsDelete == false`）与机构数据范围（`IOrgScoped`/`DataEntity`）过滤器。SqlSugar 查询表达式中的布尔条件统一写 `flag == true`，避免在 SQL Server 谓词上下文报错。
- AOP 自动填充雪花 `Id`、`CreateTime`、`CreateUserId`、`CreateOrgId`（数据范围锚点）、`UpdateTime`、`UpdateUserId`。
- 雪花 `WorkerId` 来自 `TenonAdmin:Id:WorkerId`；未配置时单机走文件锁、共享库走 `sys_worker_lease` 唯一认领 `0–63` 并持续续租（显式重号启动即失败，租约未确认/丢失/过期时发号器拒绝继续发号；定时任务节点名亦由 `WorkerId` 派生）。
- 默认零配置运行 SQLite，启动时 `DatabaseInitializer` 在事务内执行 CodeFirst 建表/补列（已有表新增列必须 `IsNullable = true`）、校验表列完整性、幂等播种 `ISeedData<T>`（内核固定 ID `[1, 999]`，消费方 `>= 1000` 且小于 `SnowflakeIdGenerator.CurrentFloor()`），首次启动在控制台打印随机超管密码。支持 SQLite / MySQL / SqlServer / PostgreSQL 及同进程多库 `TenonAdmin:AdditionalDatabases`（显式必填 `DbType`，通过 `db.AsTenant().GetConnection(configId)` 访问，`IRepository<>` 始终走主库）。
- 探针与契约端点：`/health`（存活）、`/health/ready`（数据库+缓存）、`/openapi/v1.json`（仅 Development 暴露，供双前端生成契约）。

## Frontend architecture (`web/`)

Vue 3 `<script setup>` + Naive UI + Pinia（按需持久化）+ vue-router 4 + vue-i18n + VueUse。路径别名 `@` → `src`。Vue 通用写法遵循 [AGENTS.md：Vue 开发规范](../../AGENTS.md#vue-开发规范)。

- **契约生成与 `ApiId`**：`src/api/schema.d.ts` 由 `npm run gen:api` 从后端 OpenAPI 生成，禁止手改；`src/api/client.ts` 基于 `openapi-fetch` 封装。后端 `long` 标识统一使用 `ApiId`（`number | string`），禁止 `Number()` / `parseInt()` 强转。
- **内核自留地 vs 消费方扩展接缝**：`types/api.ts`、`api/index.ts`、`locales/{zh-CN,en-US}.ts` 归上游内核维护；消费方二开一律新建 `types/<模块>.ts`、`api/<域>.ts`（从 `api/index.ts` 导入 `unwrap` / `ApiError` / `pageParams` / `toPage`）与 `locales/ext/<locale>/<模块>.ts`（glob 自动合并）。这些导出原语与 `ext/` glob 属于产品接缝，站内无调用方也不得删除。
- **动态路由与权限**：`router/routes.ts` 仅含静态路由；登录后拉取后端菜单树注入内存态动态路由（支持多应用门户切换与 `views/**/detail.vue` 约定式详情路由），F5/深链由路由守卫调 `useModule().enterInitial()` 重建。按钮权限用响应式 `v-auth` 指令或 `authStore.hasPerm(...)`。
- **状态与主题**：Pinia stores 含 `auth`、`user`、`app`、`dict`、`tabs`。首访跟随系统深浅色，手动切换后持久化；登录页内置 5 套可切换皮肤（`aurora`、`split` 默认、`light-brand`、`product`、`spotlight`）；动效变量统一取自 `styles/motion.css`（`standard` / `light` / `off` 三档，尊重 `prefers-reduced-motion`）。设计规范见 `web/DESIGN.md`。
- **共享组件与图标**：写页面前先查 `web/COMPONENTS.md`（`ProTable`、`FormContainer`、`StatusSwitch`、字典套件、`ImageUpload`、`RichTextEditor`、`ImportWizard`、`CronEditor`、`useConfirm` 等）。`gen:icons` 自动生成首屏离线图标子集，新增后端菜单种子图标时同步更新 `web/scripts/icon-manifest.json`。单元测试与源码同目录（`src/**/*.spec.ts`，Vitest），E2E 在 `web/e2e/`（Playwright）。

## Frontend architecture (`web-react/`)

React 19 + Ant Design 6 + `@ant-design/pro-components` + zustand（持久化）+ react-router-dom 7 + react-i18next。路径别名 `@` → `src`。对接同一后端契约的第二套官方模板（开发端口固定 **5174**）。

- **自包含零共享（承重约束）**：`web-react/` 绝不从 `web/`、`web-shared` 或 `@shared` 导入任何代码（消费方 degit 单套模板即拥有全部源码，决策见 `docs/react-template-ledger.md`）。不要抽取跨模板共享包，文案与设计令牌有意双份维护。
- **契约生成与消费方接缝**：与 `web/` 对称——`src/api/schema.d.ts` 由自身 `npm run gen:api` 生成；ID 统一用 `ApiId`（`number | string`）；`types/api.ts`、`api/index.ts`、`locales/{zh-CN,en-US}.ts` 归内核维护，消费方扩展走独立 `types/<模块>.ts`、`api/<域>.ts`、`locales/ext/<locale>/<模块>.ts`（单花括号 `{name}` 插值）。
- **动态路由与权限**：基于后端菜单树派生路由并经 `useRoutes` 渲染（含 `views/**/detail.tsx` 约定式详情路由与缺失视图占位提示），`<RequireAuth>` 守卫登录态/强制改密/路由就绪；按钮权限用 `<Can code="VERB:/path">` 或 `useHasPerm()`。
- **Stores（zustand）**：`auth`、`user`、`app`、`dict`、`tabs`、`site`。**Selector 必须返回原始值或稳定引用**——在 selector 内返回新对象或新数组会导致无限重渲染。
- **Ant Design v6 与表格隔离**：antd v6 相对 v5 有多处属性改名（如 `variant` 替代 `bordered`、`styles.body` 替代 `bodyStyle`、`Select` 搜索收进 `showSearch` 对象），`tsc` 不一定报错，编码前先核对 v6 API。CRUD 页只依赖 `src/components/DataTable/`（`<DataTable>` 与 `<TreeTable>`），隔离底层 `pro-components`。注意 antd ProTable 列默认可搜索，无需搜索的列必须显式写 `search: false`。
- **登录皮肤、动效与组件索引**：登录页内置 4 套皮肤（`aurora` 默认、`split`、`light-brand`、`spotlight`）；动效令牌见 `styles/motion.css`，缓存页副作用配合 `useCachedPageActive()` 清理；新增菜单种子图标时同步更新 `web-react/scripts/icon-manifest.json`。全部共享组件与 hooks 契约集中维护在 `web-react/COMPONENTS.md`。

## CI

GitHub Actions 工作流位于 `.github/workflows/`，必过检查项随触发路径变化（以实际 workflow 与 PR checks 为准）：

- **`backend-ci.yml`**：改动 `backend/**`、`templates/**`、`scripts/sql/**` 或分片脚本时触发。
  - `build-test`：`[sqlite, mysql, sqlserver, postgres]` 四库矩阵（`fail-fast: false`，每腿均挂载 Redis 容器使 `RedisCacheTests` 真实执行）。push/PR 上 SQLite/MySQL/PostgreSQL 跑全量，SQL Server 按 `TEST_FILTER` 分 4 片跑方言敏感子集；`schedule`（每日构建，仅默认分支）与手动 `workflow_dispatch`（必填 40 位小写 `test_sha`，例如 `gh workflow run backend-ci.yml --ref dev -f test_sha="$(git rev-parse origin/dev)"`）下 SQL Server 四片跑无过滤全量。`source-identity.txt` 分别记录 workflow 定义 SHA 与实际被测源码 SHA。
  - `sqlserver-check`：汇总守门，全部矩阵腿通过才绿，防止单分片绿灯掩盖失败或取消分片。
  - `template-smoke`：执行 `templates/smoke-test.ps1`（隔离 `NUGET_PACKAGES`，校验 `dotnet new tenon-app` 精确版本还原与编译）。
- **`docker-smoke.yml`**：改动 `backend/**` 或 `web/**` 时运行 **`single`**（单容器建表、播种、签发令牌）与 **`multi`**（Caddy 后双副本 + Redis：跨副本强退即时生效、锁定阈值不翻倍、集群级限流、独立 `WorkerId`、真实客户端 IP）。不可将 `multi` 合并进 `single`。
- **`contract-drift.yml`**：校验提交的 `web/src/api/schema.d.ts` 与 `web-react/src/api/schema.d.ts` 与全新 `MinimalHost` OpenAPI 完全一致。
- **`web-ci.yml` / `web-react-ci.yml`**：两套前端各自独立运行 `lint` + 单元测试 + `build`；`web-react-ci` 额外将 Vitest 拆为 3 个 `--shard` 控制内存，并执行 Vite 开发服 SPA 回退与 `/@fs` 越界访问 `403` 安全冒烟。
- **`frontend-e2e.yml`**：`[web, web-react]` 矩阵各自拉起隔离后端与 Chromium，执行应用切换、RBAC 权限、工作流参与人及业务组件（`ImageUpload` / `RichTextEditor`）Playwright E2E。
- **`docs.yml`**：`site/` 运行 `lint:prose:selftest` → `lint:prose` → `docs:build`，合入 `main` 时自动部署 GitHub Pages。
- **`backend-release.yml`**：仅接受 `main` 分支上的 `v*` 标签，通过 `verify` 全套闸门后经 NuGet OIDC Trusted Publishing 推送包并创建 GitHub Release（随后须按 `skills/tenon-release.md` 覆写 CHANGELOG 正文并同步 Gitee 发行版）。

### SQL Server 测试性能与分片约定

每个集成测试使用独立数据库：SQLite/MySQL/PostgreSQL 建库代价极低，而 SQL Server 上反复执行 20+ 张表的 DDL 与 SqlSugar 元数据 SQL 编译开销显著。当前采用三层组合控制耗时并保持 100% 隔离与耐久性：
1. `DatabaseInitializer` 将 CodeFirst DDL 包在事务内执行；
2. `TENON_TEST_SQLSERVER_TEMPLATE=1` 先初始化一次模板库并压缩备份，普通宿主测试通过 `RESTORE ... WITH MOVE`（约 0.02–0.05s/库）克隆独立库，CodeFirst/生产闸门/同库重启专项测试仍走原始建表路径；
3. `scripts/test-backend-shard.py` 调用 VSTest 发现测试方法并稳定轮询拆成 4 个独立容器分片（同一 `Theory` 留在同片，新增测试自动纳入）。不要给全量 SQL Server 任务设置过短超时（低于 90 分钟可能误杀正常 nightly），单次 CI 波动较大时以本地固定基线或多次运行评估性能变化。
