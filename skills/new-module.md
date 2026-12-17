# 新增 TenonAdmin 模块

从需求和现有实现确定模块归属、目标模板和验收范围。复用已有实体、接口和测试。仅在缺失信息会改变交付内容时询问，并继续不依赖答案的工作。

消费者按所选的 Vue 或 React 模板实现，两个模板独立维护、零共享。仅交付后端时省略页面开发。内核接口变更仍须检查双端契约。

## 模块归属

| | 系统模块(内核维护者) | 业务模块(消费者二开) |
|---|---|---|
| 代码位置 | `backend/src/TenonAdmin.*` 分层 | 你自己的 Assembly(`dotnet new tenon-app` 的 `Modules/`) |
| 表名 / 路由 | `sys_*` / `api/v1/sys/*` | `biz_*` / `api/v1/biz/*`(或自定前缀) |
| DI 注册 | `ServicesSetup.cs` 里 `TryAddScoped`(可替换性契约) | 自己 `Program.cs` 里普通 `AddScoped` |
| ErrorCode | `ErrorCode.cs` 42xxx 段追加(看枚举头部分段表取下一个号) | 自选数字从 60000 起步，集中成常量类；抛错时转成内核 `ErrorCode` |
| 菜单/权限 | `DefaultMenuSeed.cs` 追加种子,Id 按登记取号(勿回填空洞) | 后台「菜单管理」UI 添加;要预置则自注册 `ISeedData<T>`,Id ≥ `TenonSeedIds.ConsumerMin`(1000) |
| 程序集挂载 | 内置 | `options.ApplicationAssemblies.Add(typeof(Program).Assembly)`(缺这行:表不建、Controller 404) |
| 前端类型 / API | 追加进 `web/src/types/api.ts` / `api/index.ts` | **新建** `types/<模块>.ts` / `api/<域>.ts`(从 `api/index.ts` 导入 `unwrap`/`pageParams`/`toPage`) |
| 前端 i18n | 追加进 `locales/zh-CN.ts` + `en-US.ts` | **新建** `locales/ext/zh-CN/<模块>.ts` + `ext/en-US/<模块>.ts`(glob 自动并入,无需注册) |

> 消费者功能放在自己的文件中，减少跟随上游升级时的文本冲突；仍需检查 API 和组件契约变化。

## 按改动查阅

| 变更 | 交付要求 |
|---|---|
| [实体](create-entity.md) | 依据持久化方式选择 `BaseEntity` 或 `DataEntity`。需要机构数据隔离时选 `DataEntity`。 |
| [后端 CRUD](create-crud-backend.md) | 补齐模型、接口、服务、错误码、DI 和控制器。消费者检查程序集挂载及路由。 |
| Vue 页面 | [平铺 CRUD](create-crud-frontend.md) 或 [树表、分栏、侧栏筛选等变体](create-page-variant.md)，沿用 [组件契约](../web/COMPONENTS.md) 和 [设计规范](../web/DESIGN.md)。 |
| React 页面 | [React CRUD](create-crud-frontend-react.md) 和 [组件契约](../web-react/COMPONENTS.md)。 |
| 按需扩展 | [定时任务](create-job.md)、[Excel 导入导出](wire-import-export.md)、[第三方集成](wire-integration.md)。 |

## 接口契约

`schema.d.ts` 由工具生成，不手改。类型缺失或契约变化时保护工作区已有改动，根据接口来源选择验证方式。

- 内核 OpenAPI 变化时运行 `node scripts/check-contract-drift.mjs`。脚本会启动宿主、重新生成双端类型并与 `HEAD` 比较。出现差异时核对生成内容并报告结果。
- 消费者接口变化或需要补齐单端类型时，在目标模板目录（`web/` 或 `web-react/`）执行 `npm run gen:api`。该命令依赖运行中宿主的 `/openapi/v1.json`。端点缺失时检查控制器注册和程序集挂载。

## 跨层契约

- 权限码采用 `METHOD:/api/v1/...`，路径参数保留 `{id}`。控制器路由、菜单按钮的 `Permission`、前端权限指令（Vue 的 `v-auth` 或 React 的 `<Can code>`）和权限判断函数使用同一权限码。
- 系统模块在 `DefaultMenuSeed` 增加页面和权限按钮。消费者在菜单管理界面配置节点，`component` 填写 `views/` 相对路径（如 `biz/product/index`），使用动态路由，无需另写路由代码。
- 种子 Id 保留区间为内核 `[1, 999]`，消费者从 `TenonSeedIds.ConsumerMin`（1000）起且小于启动时的 `SnowflakeIdGenerator.CurrentFloor()`。`ConsumerMax` 仅为历史常量，越界和冲突由 `DatabaseInitializer` 拒绝。
- 中英文语言包都要有模块和错误键。系统错误对应后端 `[MsgKey]`，消费者自选码对应服务端生成的 `error.code.<数字>`，例如 `error: { code: { '60001': '产品不存在' } }`。`translateError` 优先使用服务端 `msgKey`，本地已知数字码映射只作兜底，不写顶层 `{ 60001: '...' }`。
- 命名、注释、事务和缓存失效见[编码规范](../docs/coding-standards.md)。

## 验收

- 内核后端运行 `dotnet build backend/TenonAdmin.slnx -c Release` 和相关测试（xUnit、`AdminAppFactory`，见 `backend/tests/TenonAdmin.Tests/`）。需要示例宿主时可用 `dotnet run --project backend/samples/MinimalHost`。消费者使用自己的宿主和测试项目。
- 页面改动在所选模板运行 `npm run typecheck`、`npm run lint`。浏览器验证列表、搜索、新增、编辑、删除、状态切换不回弹、无权限按钮隐藏或禁用、错误提示本地化。仅对获授权的测试数据执行写入和删除。
- 复用同一改动已通过的验证。跨模块影响或 CI 要求时扩大范围。缺少浏览器等条件时说明未验证项。
