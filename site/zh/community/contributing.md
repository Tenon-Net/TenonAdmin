# 参与贡献与测试说明

向 TenonAdmin 提交改动时，所有日常 PR 一律以 `dev` 为目标分支（`main` 仅用于发版合并），并按改动范围跑通对应的构建、代码检查与自动化测试。改动后端 OpenAPI 契约时，需要同步验证 `web/` 与 `web-react/` 两套前端模板。

## 准备开发环境

仓库包含三个可独立开发和验证的部分：`backend/`（.NET 10 内核与扩展包）、`web/`（Vue 3 + Naive UI 模板）和 `web-react/`（React 19 + Ant Design 6 模板）。两套前端对接同一套后端 API，彼此不共享源码。

1. Fork 仓库并克隆到本地，从 `dev` 分支切出自己的功能或修复分支。
2. 报告缺陷或提交需求请通过 GitHub Issues 选择对应模板（Bug report、Feature request 或 Question）。安全漏洞请走文末的私密报告渠道。

需要同时启动后端与两套前端时，可在仓库根目录执行一键脚本：macOS 与 Linux 运行 `./dev.sh`（停止用 `./stop.sh`），Windows 运行 `dev.bat`（停止用 `stop.bat`）。脚本会分别在 `5100`（后端）、`5174`（React）和 `5175`（Vue）端口启动服务，并将日志输出到 `.dev/` 目录。

## 常用构建与校验命令

### 后端（在仓库根目录执行）

解决方案文件是 `.slnx` 格式，不是 `.sln`：

```bash
dotnet build backend/TenonAdmin.slnx -c Release
dotnet test backend/TenonAdmin.slnx                                              # 默认使用 SQLite
dotnet test backend/TenonAdmin.slnx --filter "FullyQualifiedName~DataScopeTests" # 运行单个测试类
dotnet run --project backend/samples/MinimalHost                                 # 零配置启动，监听 http://localhost:5100
```

### Vue 前端（在 `web/` 下执行，默认端口 `5175`）

```bash
npm run dev          # 启动 Vite，自动将 /api 与 /openapi 代理到后端 :5100（可用 TENON_API_TARGET 覆盖）
npm run lint         # oxlint 静态检查（npm run lint:fix 自动修复）
npm run typecheck    # vue-tsc --noEmit 类型检查
npm test             # vitest run 单元测试
npm run build        # 类型检查 + 生产构建
npm run gen:api      # 从运行中的后端 /openapi/v1.json 重新生成 src/api/schema.d.ts
```

### React 前端（在 `web-react/` 下执行，默认端口 `5174`）

```bash
npm run dev
npm run lint
npm run typecheck
npm test
npm run build        # tsc --noEmit && vite build
npm run gen:api
```

::: warning 不要手动编辑 `schema.d.ts`
`web/src/api/schema.d.ts` 与 `web-react/src/api/schema.d.ts` 均由后端 OpenAPI 自动生成。修改后端接口或 DTO 后，在仓库根目录运行 `node scripts/check-contract-drift.mjs`，脚本会自动拉起测试宿主并核对两份前端契约是否一致。
:::

## 依赖版本与构建配置管理

仓库在 `backend/` 根目录通过两份 MSBuild 文件统一管理依赖和打包属性：

- **`backend/Directory.Packages.props`**：开启了中心化包版本管理（`ManagePackageVersionsCentrally=true`）。所有 `.csproj` 只需写 `<PackageReference Include="..." />`，版本号统一在 `<PackageVersion>` 中维护。部分传递依赖会在此显式锁定到已修复安全漏洞的版本，升级依赖时请留意注释说明。
- **`backend/Directory.Build.props`**：统一配置 `TargetFramework`（`net10.0`）、可空引用类型（`Nullable`）、隐式全局引用（`ImplicitUsings`）、XML 注释生成（同时屏蔽 `CS1591` 警告）以及 NuGet 元数据与 SourceLink 符号包。文件默认将 `IsPackable` 设为 `false`，仅 `src/` 下正式发布的 NuGet 包显式开启打包，示例和测试项目不会被误打包。

## 后端测试基础设施与多数据库矩阵

### 测试项目分工

`backend/tests/` 下包含主测试套件和若干模拟真实消费方的测试宿主：

- **`TenonAdmin.Tests`**：基于 xUnit 与 `WebApplicationFactory` 的自动化测试套件，覆盖认证、RBAC、数据权限、缓存、导入导出、定时任务、可替换性与扩展包回归用例。
- **`TenonAdmin.TestHost`**：最小化的业务宿主，通过 `options.ApplicationAssemblies.Add(typeof(Program).Assembly)` 接入自己的业务实体、种子数据与控制器（如 `SampleWidget`、`SampleDoc`、`CustomDictController`），用来从消费方视角验证真实挂载链路。
- **`TenonAdmin.WorkflowTestHost` / `TenonAdmin.IntegrationTestHost`**：分别用于验证可选工作流包（`TenonAdmin.Workflow`）和系统集成包（`TenonAdmin.Integration`）的宿主集成与回归行为。

### 多数据库测试与隔离库机制

`backend/tests/TenonAdmin.Tests/TestDb.cs` 负责按环境变量切换测试数据库。不设置环境变量时默认使用 SQLite；切换到其他数据库时，传入 `TENON_TEST_DBTYPE` 以及不含 `Database` 的服务器级连接字符串即可：

| 数据库 | `TENON_TEST_DBTYPE` | 连接字符串环境变量 |
| --- | --- | --- |
| SQLite（默认） | 留空 | 无需配置 |
| MySQL | `MySql` | `TENON_TEST_MYSQL` |
| PostgreSQL | `PostgreSQL` | `TENON_TEST_POSTGRESQL` |
| SQL Server | `SqlServer` | `TENON_TEST_SQLSERVER`（本地无受信证书时需带 `TrustServerCertificate=True;Encrypt=False`） |

本地针对 MySQL 运行全量测试示例：

```bash
TENON_TEST_DBTYPE=MySql \
TENON_TEST_MYSQL="Server=127.0.0.1;Port=3306;User ID=root;Password=root;AllowPublicKeyRetrieval=true;SSL Mode=None;" \
dotnet test backend/TenonAdmin.slnx
```

针对非 SQLite 数据库，`TestDb` 会为每个测试上下文派生独立数据库以实现隔离：

- **确定性库名**：库名由测试传入的 `identity` 字符串计算 SHA-256 哈希，格式化为 `tenon_it_<前 16 位十六进制>`。相同 `identity` 始终映射到同一个库，因此「同一数据库二次启动幂等性」这类用例也能稳定运行；不同用例则各自独立、互不干扰。
- **自动建库与删库**：由于 SqlSugar 的 CodeFirst 只负责建表而不负责建库，`TestDb` 会在框架初始化之前，使用原生数据库驱动（`MySqlConnection`、`NpgsqlConnection`、`SqlConnection`）直连服务器完成测试库的创建与清理。
- **可选模板库加速**：全量跑外部数据库测试时，可按需开启 `TENON_TEST_MYSQL_TEMPLATE=1`、`TENON_TEST_POSTGRESQL_TEMPLATE=1` 或 `TENON_TEST_SQLSERVER_TEMPLATE=1`，让普通集成测试从一次性初始化好的模板结构克隆或恢复，显著缩短执行时间。

### 可替换性契约测试

`backend/tests/TenonAdmin.Tests/ReplaceabilityTests.cs` 维护了 **17 项核心可替换性契约测试**，用来保障消费方的自定义扩展路径不被后续重构破坏，涵盖：

- 基础服务与通知渠道替换（`IPasswordHasher`、`ISmsSender`、`IEmailSender`、`IRealtimePublisher`）。
- 核心服务与定时任务前置注册优先（验证 `TryAdd*` 语义以及业务 `IAdminJob` 自动发现）。
- Excel 导入导出各核心接口替换（`IExcelReader`、`IExcelWriter`、`IExcelTemplateBuilder`、`IImportRunner`、`IDictTextResolver`）。
- 继承内置服务覆写单个 `virtual` 步骤，以及 `IExternalAuthProvider` 多实现追加注册。
- 通过 `DisabledModules` 禁用内置模块、消费方控制器接管同一路由，以及业务种子首次写入与二次启动幂等性。

此外，可选扩展包各自维护独立的可替换性测试：`WorkflowReplaceabilityTests` 验证 `TenonAdmin.Workflow` 服务替换，`IntegrationReplaceabilityTests` 验证 `TenonAdmin.Integration` 服务替换。改动依赖注入注册或 `TenonAdminSetup` 后如果相关用例失败，通常意味着破坏了消费方的替换契约，请先排查原因，不要绕过或删除断言。完整设计说明见[可替换性设计原理](/zh/backend/replaceability)。

## CI 流水线覆盖范围

提交 PR 后，GitHub Actions 会根据改动路径自动触发对应检查（以 PR 页面实际显示的必过检查项为准）：

- **后端矩阵（`backend-ci.yml`）**：在 SQLite、MySQL、PostgreSQL、SQL Server 四种数据库上并行执行构建与测试（配置 `fail-fast: false`，一种数据库失败不会中断其余数据库检查）；同时附加 Redis 容器运行 `RedisCacheTests`，并通过 `template-smoke` 验证 `dotnet new tenon-app` 模板项目能正常还原和构建。提交后端改动前，建议本地至少跑通 SQLite 和 MySQL 两个数据库。
- **前端检查（`web-ci.yml`、`web-react-ci.yml`）**：分别在触达 `web/**` 和 `web-react/**` 时执行 `lint`、Vitest 单元测试、生产构建与开发服务器冒烟。
- **接口契约检查（`contract-drift.yml`）**：后端 OpenAPI 变化时自动校验两套前端生成的 `schema.d.ts` 是否同步更新。
- **端到端与容器冒烟（`frontend-e2e.yml`、`docker-smoke.yml`）**：覆盖 Vue 与 React 的浏览器端到端联调，以及单副本空库初始化与双副本跨实例会话失效、限流计数、节点 ID 分配等集成验证。

## 提交 PR 流程

1. 从 `dev` 分支切出工作分支，保持每次 PR 聚焦单一主题。
2. 遵循英文 Conventional Commits 格式编写提交信息（如 `fix(web): hide permission-gated buttons for users without access`），详见[Git 提交规范](/zh/standard/commit)。
3. 在本地跑通受影响模块的构建、静态检查与测试。
4. 向 `dev` 分支发起 PR，并在描述中说明改动背景、影响范围与本地验证方式。如果使用 AI 编程助手协作，可参考[AI 辅助开发（Agent Skills）](/zh/community/agent-skills)。

## 报告安全漏洞

**请勿通过公开 Issue 报告安全漏洞。** TenonAdmin 以 NuGet 包形式分发并内置认证、RBAC 与数据权限能力，公开披露未修复漏洞会直接影响所有下游用户。

请通过 [GitHub 私密漏洞报告](https://github.com/Tenon-Net/TenonAdmin/security/advisories/new) 提交详情。维护团队会在 7 天内响应并协调修复与披露节奏，完整政策见 [SECURITY.md](https://github.com/Tenon-Net/TenonAdmin/blob/main/SECURITY.md)。

## 开源许可证

TenonAdmin 基于 [Apache License 2.0](https://github.com/Tenon-Net/TenonAdmin/blob/main/LICENSE) 开源，提交的代码默认遵循同一许可证协议。
