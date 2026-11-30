# AI 辅助开发（Agent Skills）

TenonAdmin 在仓库内自带一套面向 AI 编程助手的技能说明（Agent Skills），把建实体、写后端 CRUD、建 Vue 或 React 页面、接导入导出和替换服务等高频流程整理成标准指南。无论你使用 Codex、Claude Code 还是其他 AI 工具，都可以让助手直接读取这些技能，生成符合项目约定的代码，减少返工。

## 内置业务开发 Skills

业务开发流程统一维护在仓库的 `skills/` 目录（完整索引见 [`skills/README.md`](https://github.com/Tenon-Net/TenonAdmin/blob/main/skills/README.md)），常用技能如下：

| Skill 名称 | 用途 | 典型场景 |
| --- | --- | --- |
| `new-module` | 新增完整模块全流程编排 | 从零开发一个业务模块（实体 → 后端 → OpenAPI 同步 → 前端 → 菜单与权限） |
| `create-entity` | 创建 SqlSugar 实体类 | 新建业务表、选择 `BaseEntity` / `DataEntity`、补索引与注释 |
| `create-crud-backend` | 创建后端 CRUD 全套 | 生成模型、服务接口与实现、错误码、依赖注入注册、控制器与菜单种子 |
| `create-crud-frontend` | 创建 Vue CRUD 页面（`web/`） | 生成类型、API 封装、国际化与 `ProTable` + `FormContainer` 页面 |
| `create-crud-frontend-react` | 创建 React CRUD 页面（`web-react/`） | 生成类型、API 封装、国际化与 `DataTable` + `FormContainer` + `<Can>` 页面 |
| `create-page-variant` | 创建非平铺页面变体 | 树表、主从分栏、侧栏筛选与约定式详情页 |
| `wire-import-export` | 接入 Excel 导入导出 | 安装 `TenonAdmin.Excel`、编写导入导出 Profile、挂载接口与权限 |
| `wire-integration` | 接入第三方系统集成 | 开放接口（应用凭据与数据范围）、出站调用、事务内可靠投递 |
| `create-job` | 添加定时任务 | 实现 `IAdminJob`、注册处理器、配置 HTTP/SQL 任务与定时规则 |
| `replace-service` | 替换或扩展内置服务 | 定制登录步骤、替换密码哈希、接管内置路由 |

如果要从零开发一个完整模块，直接调用 `new-module`，它会按顺序把建实体、建后端、生成接口类型和建前端串联起来；如果只想做其中一步，单独调用对应的专项技能即可。

::: tip 区分「业务模块」与「系统模块」
`new-module`、`create-entity`、`create-crud-backend` 以及两个前端 CRUD 技能都区分两种场景：**业务模块**（消费方在自己项目中二次开发，代码放业务程序集与 `ext/` 扩展目录）和**系统模块**（维护 TenonAdmin 内核本体）。调用前说明你处于哪种场景，生成的代码目录和命名才会完全对得上。
:::

## Vue 专项规范 Skills

Vue 模板（`web/`）在 `.agents/skills/` 中引入了 [vuejs-ai/skills](https://github.com/vuejs-ai/skills) 作为通用技术规范，包含 `vue-best-practices` 以及 Vue Router、Pinia、组件测试、运行时调试、响应式 composable 等专项技能。

两套规范分工明确：Vue 专项技能约束 Composition API、响应式与组件边界等通用写法；TenonAdmin 自身的接口契约、按钮权限、多语言、Naive UI 封装与设计系统仍以仓库规范为准。`web-react/` 是独立模板，不适用这组 Vue 技能。

## 在不同 AI 工具中使用

仓库根目录的 [`AGENTS.md`](https://github.com/Tenon-Net/TenonAdmin/blob/main/AGENTS.md) 是所有 AI 工具共享的规则入口（`CLAUDE.md` 直接导入该文件）。不同工具的触发方式如下：

- **Codex**：自动扫描 `.agents/skills/` 中的技能。你可以在对话中显式输入 `$new-module`、`$create-entity`、`$create-crud-backend` 等命令调用，也可以直接用自然语言描述需求（如「帮我新建一个商品管理模块」），由 Codex 按描述自动匹配。
- **Claude Code**：自动扫描 `.claude/skills/` 中的技能包装。输入 `/new-module`、`/create-entity`、`/replace-service` 等斜杠命令即可触发，同样支持通过自然语言自动匹配。
- **其他 AI 工具（如 Cursor、Windsurf、GitHub Copilot）**：如果工具没有自动技能发现机制，直接在提示词里指明对应的技能文件路径即可，例如：

```text
请参考 skills/create-entity.md 和 skills/create-crud-backend.md，
按业务模块模式帮我创建一个 BizProduct 实体及对应的后端 CRUD。
```

如果你正在参与 TenonAdmin 内核本体开发，可以让助手先阅读根目录的 `CONTEXT.md` 以及 `docs/adr/` 下与当前改动直接相关的架构决策记录，确保术语和设计与既有实现保持一致。

## AI 生成代码后的必做验证

Skill 能大幅减少样板工作量，但生成代码后仍须通过自动化检查与关键交接点核对，再提交代码：

1. **后端构建与测试**：在仓库根目录运行 `dotnet build backend/TenonAdmin.slnx -c Release` 和对应测试类 `dotnet test backend/TenonAdmin.slnx --filter "FullyQualifiedName~<测试类名>"`。涉及依赖注入注册、程序集扫描或控制器挂载时，务必补跑 `ReplaceabilityTests`。
2. **同步 OpenAPI 类型**：后端接口或 DTO 有改动时，启动后端后在受影响的前端目录运行 `npm run gen:api`，或从仓库根目录运行 `node scripts/check-contract-drift.mjs` 一次性核对两套前端的 `schema.d.ts`。
3. **前端代码检查与构建**：在修改过的模板目录（`web/` 或 `web-react/`）运行：

```bash
npm run lint
npm run typecheck
npm test
npm run build
```

4. **人工核对四处容易断开的交接点**：
   - 权限码在前后端路由、按钮指令（`v-auth` / `<Can>`）与菜单种子中是否完全一致。
   - 新增 `ErrorCode` 的 `[MsgKey]` 是否与中英文语言包键名逐字对应。
   - 业务种子数据的固定 ID 是否落在 `1000` 及以上的业务保留区间，且未与其他种子重复。
   - 前端新增的业务 API、类型与国际化文件是否独立建在扩展位置，没有直接改动内置文件。

如果想手动了解开发全过程，可以结合阅读[开发后端模块](/zh/guide/business-module)、[替换内置服务](/zh/guide/replace-service)以及[参与贡献与测试说明](/zh/community/contributing)。
