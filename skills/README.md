# TenonAdmin Development Skills

本目录是 TenonAdmin 开发流程和示例的唯一维护位置。先核对当前源码与调用方，再选择任务需要的分支；示例不替代真实接口契约。

这不是代码生成器——每个 skill 是一份规则说明 + 参考模板，AI 助手读取后根据你的需求生成符合规范的代码。

## Skills 列表

| 文件 | 用途 | 适用场景 |
|---|---|---|
| [new-module.md](new-module.md) | **新增模块全流程编排** | 从零加一个完整模块时的入口,串起下面各专项 skill |
| [create-entity.md](create-entity.md) | 创建 SqlSugar 实体类 | 新建表、新建实体 |
| [create-crud-backend.md](create-crud-backend.md) | 创建后端 CRUD 全套 | Models + Interface + Service + ErrorCode + DI + Controller |
| [create-crud-frontend.md](create-crud-frontend.md) | 创建前端 CRUD 页面（Vue 版，`web/`） | Types + API + Vue 页面（ProTable + FormContainer） |
| [create-crud-frontend-react.md](create-crud-frontend-react.md) | 创建前端 CRUD 页面（React 版，`web-react/`） | Types + API + React 页面（DataTable + FormContainer + `<Can>`） |
| [replace-service.md](replace-service.md) | 替换/扩展内置服务 | 定制登录流程、换密码哈希、覆写服务步骤 |
| [wire-import-export.md](wire-import-export.md) | **给自己的实体接导入导出** | 装 `TenonAdmin.Excel`、`IImportProfile`/`IExportProfile`、六个端点、菜单取号、两坑 |
| [wire-integration.md](wire-integration.md) | **给业务接第三方系统** | 开放接口(应用凭据、授权、数据范围)、普通第三方调用、事务内可靠投递;装 `TenonAdmin.Integration` |
| [create-job.md](create-job.md) | **给自己的模块加定时任务** | 写 `IAdminJob`、注册一行、后台建任务或写种子;HTTP/SQL 任务与五个常见坑 |
| [create-page-variant.md](create-page-variant.md) | 非标准页面模板 | 树表、主从分栏、侧栏筛选 |
| [write-docs.md](write-docs.md) | **文档写作规范** | 写或改 `site/` 页面及根目录 README；语气、功能边界、README 呈现、多语言同步与验证 |
| [tenon-release.md](tenon-release.md) | **TenonAdmin 发版 / GitHub、Gitee 发行版同步**（`/tenon-release`） | 定版 → CHANGELOG → 双前端 + 文档站徽章 → 验绿 → 合 main → 打 tag → 盯 CI → 同步并核验两边发行版 |

## 使用方式

### Claude Code / Grok

项目已配置 `.claude/skills/` 包装（薄壳，单一真源仍是本目录的 md），直接输入：

```
/new-module
/create-entity
/create-crud-backend
/create-crud-frontend
/create-crud-frontend-react
/replace-service
/wire-import-export
/wire-integration
/create-job
/create-page-variant
/write-docs
/tenon-release
```

也支持自动触发——对 Claude 说"帮我加一个产品管理模块"即可匹配对应 skill。Grok 同样扫描 `.claude/skills/`。

### Codex

标准 Codex 从 `.agents/skills/` 发现项目级技能（12 个 TenonAdmin 开发流程 + 8 个 `vuejs-ai` Vue 技术规范），使用 `$new-module`、`$write-docs` 等调用，也可按描述自动选择。`.claude/skills/` 是 Claude/Grok 的兼容入口（薄壳与软链），均指向同一份规则真源，不重复维护。

| 路径 | 作用 |
|------|------|
| `.agents/skills/<name>/SKILL.md` | 标准 Codex / 通用 Agent 项目级发现入口 |
| `~/.agents/skills/<name>/SKILL.md` | 用户级技能入口 |
| `.codex/skills/<name>/SKILL.md` | 当前 OMX 安装提供的编排技能；是否加载取决于宿主配置 |

同一可见范围内每个名字只保留一个入口，避免选择器出现重复项。发现规则见 [OpenAI 官方 skills 文档](https://developers.openai.com/codex/skills.md)。

### 维护 AI 工作流

根 [AGENTS.md](../AGENTS.md) 统一管理产品契约、执行、分工和权限边界；[CLAUDE.md](../CLAUDE.md) 仅导入该文件。普通任务直接完成，按需读取技能；流程讨论不触发流程执行。OMX 运行时技能须检查实际宿主支持，配置和状态文件不是额外写入权限。

`omx setup` 可能刷新 `.codex/skills`、角色提示和根 managed block；更新后须比对差异，保留本仓定制，不要把 `--force` 重装当作无副作用验证。普通 `$code-review` 报告指定范围的问题；仅在 `$code-review --merge-ready` 或活动流程要求时才加载双代理合并门禁。

修改代理文档或技能后，运行 `node scripts/check-agent-guidance.mjs`（以及 `node --test scripts/check-agent-guidance.test.mjs`）校验入口元数据、正文相对链接与根标记；需要核对当前启用的外部技能目录时可重复传入 `--skill-root <目录>`（不要把已禁用插件或历史缓存目录一并传入）。

### 其他 AI 工具

在对话中引用对应文件：

> 参考 skills/create-entity.md，帮我创建一个 BizProduct 实体

### 全栈 CRUD 完整流程

新增一个完整模块，从 [new-module.md](new-module.md) 进入——它按顺序编排 实体 → 后端 → 测试 → `gen:api` → 前端 → i18n → 菜单/权限 → 验证，并列出步骤间最容易断的交接点（权限码四处一致、MsgKey 对 i18n 键、种子 Id 保留区间）。前端有两套官方模板（`web/` Vue 与 `web-react/` React，零共享、各自维护），前端那一步按消费者选的模板走对应 skill，不用两边都做。

建实体、建后端、建前端这三个 skill 连同 `new-module` 都会区分**系统模块**（内核维护者）和**业务模块**（消费者二开）两种模式；`replace-service` 只面向消费者，`create-page-variant` 只按页面形态分变体，都没有这条分叉。
