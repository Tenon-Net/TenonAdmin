# AGENTS.md

本文件是 Codex、Claude Code 与其他编码代理共用的仓库唯一规则入口。`CLAUDE.md` 仅导入本文件；请勿在子目录维护重复的 `CLAUDE.md` 副本。

## 产品契约

TenonAdmin（榫卯）是以 NuGet 包分发的 .NET 10 后台内核，核心卖点是消费方无需 fork 即可替换内置能力。

- **可替换性优先**：内置服务一律由 `I*` 接口背书、`TryAdd*` 注册、长流程拆为可覆写 `virtual` 步骤；消费方在 `AddTenonAdmin()` 之前注册同接口即优先。改动实体扫描或控制器注册时，必须保留 `options.ApplicationAssemblies` 的自动建表与路由挂载路径。`ReplaceabilityTests` 与 `WorkflowReplaceabilityTests` 是产品契约，不是普通单测。
- **分层与依赖边界**：`Core`（纯契约，无 SqlSugar / ASP.NET 依赖）← `SqlSugar`（数据访问、仓储、CodeFirst、种子）← `Services`（`Sys*` 实体与领域实现）← `AspNetCore`（宿主装配、JWT、鉴权/信封/审计过滤器、内置控制器）← `TenonAdmin` 元包。核心四包仅允许依赖 `SqlSugarCore` 与 `Microsoft.*`；修复漏洞时可在 `backend/Directory.Packages.props` 直接钉住既有传递依赖的安全版本下限，不得引入新的运行时库。
- **可选卫星包**：`TenonAdmin.Caching.Redis`、`TenonAdmin.Storage.S3`、`TenonAdmin.Excel`、`TenonAdmin.Email.MailKit`、`TenonAdmin.Sms`、`TenonAdmin.Auth.{WeCom,DingTalk,GitHub,WeChat,Feishu}`、`TenonAdmin.Alerting.Webhook`、`TenonAdmin.Workflow`、`TenonAdmin.Integration`、`TenonAdmin.Observability.OpenTelemetry`。各包的 `AddTenonAdmin*` 须在 `AddTenonAdmin()` 之前调用；`Workflow` 与 `Integration` 还须在配置回调中显式调用 `o.UseWorkflow()` / `o.UseIntegration()` 才会建表、挂载路由与注册后台任务。
- **双前端独立自包含**：`web/`（Vue 3 + Naive UI）与 `web-react/`（React 19 + Ant Design 6）对接同一套后端契约，刻意保持零代码共享，不抽取公共层，也不要求同时打包。日常改动只处理目标模板；后端接口或契约变更须同步检查两套模板。两端的 `types/api.ts`、`api/index.ts`、`locales/{zh-CN,en-US}.ts` 归内核维护，消费方二开一律新建独立文件，必须保留 `unwrap` / `ApiError` / `pageParams` / `toPage` 导出与 `locales/ext/` 自动合并接缝。
- **UI 与交互优先于文字堆砌**：前端页面与组件设计把精力放在视觉层级、布局留白、组件质感与交互体验（即时反馈、直观控件、清晰状态切换与低摩擦操作路径）上，而不是靠文字解释；保持界面文案克制精简，避免用大段说明、冗余提示或装饰性文案替代良好的 UI 与交互设计。
- **鉴权、错误、ID 与演进**：权限码即规范化路由（`VERB:/api/...`）；业务错误只返回数字 `ErrorCode` 与 `msgKey`（消费方自选码 `>= 60000`），文案由前端按 `msgKey` 本地化；保留会话即时吊销、机构数据范围过滤与审计字段 AOP 自动填充。后端 `long` 在 JS 安全整数范围内输出数字、超界输出十进制字符串，双前端统一使用 `ApiId`（`number | string`），禁止对 ID 调用 `Number()` / `parseInt()`。已发版实体新增列数据库必须可空（`IsNullable = true`）；固定种子 ID 内核占 `[1, 999]`（禁删保护），消费方 `>= 1000` 且小于启动时动态雪花地板。
- **生成物与语言**：双前端 `src/api/schema.d.ts` 由后端 OpenAPI 生成，禁止手改；代码注释与文档使用中文，Git 提交使用英文 Conventional Commits（`type(scope): subject`）。

## 任务参考

按当前任务需要的契约、模式或验证方式查阅对应章节，复用本轮已读且未变化的上下文；局部修改只需读取目标文件及适用约束。

| 任务范围 | 按需参考 |
| --- | --- |
| 后端服务、DI、鉴权、数据库、缓存与启动装配 | [后端架构参考](docs/agents/repository-reference.md#backend-architecture)、[代码规范](docs/coding-standards.md) 及相关测试/调用方 |
| Vue（`web/`）开发、调试、测试与审查 | 按下方「Vue 开发规范」选取相关技能，按需参考 [web/COMPONENTS.md](web/COMPONENTS.md)、[web/DESIGN.md](web/DESIGN.md)、[Vue 架构](docs/agents/repository-reference.md#frontend-architecture-web) |
| React（`web-react/`）页面、组件与测试 | [web-react/COMPONENTS.md](web-react/COMPONENTS.md)、[React 架构](docs/agents/repository-reference.md#frontend-architecture-web-react)（稳定 zustand selector、Ant Design 6 API） |
| 新增模块、实体、CRUD、定时任务、导入导出、第三方集成、替换服务 | [skills/README.md](skills/README.md) 索引；完整模块从 [new-module](skills/new-module.md) 进入，第三方集成见 [wire-integration](skills/wire-integration.md) |
| 工作流卫星包（`TenonAdmin.Workflow`） | [docs/workflow/README.md](docs/workflow/README.md) 及 [CONTEXT.md](CONTEXT.md)「工作流」 |
| 可选应用安全（TOTP、Cookie+CSRF 会话、再认证） | [可选安全配置键](docs/agents/security-optional-config.md)、[网页自审清单](docs/agents/security-optional-ui-checklist.md)、[ADR 0006](docs/adr/0006-general-admin-optional-security.md) |
| CI、多数据库分片测试、Docker 多副本冒烟、数据库升级脚本 | [CI 与命令参考](docs/agents/repository-reference.md#ci)、[docs/upgrades/](docs/upgrades/) |
| 文档站 `site/` 或根 `README*.md` 编写、修订与翻译 | [skills/write-docs.md](skills/write-docs.md)（语气、能力边界、多语言对齐与 prose 闸门） |
| 版本发布、标签、NuGet 与 GitHub/Gitee 发行版同步 | [skills/tenon-release.md](skills/tenon-release.md)；人工手册见 [docs/releasing.md](docs/releasing.md) |
| 领域术语与架构决策（ADR） | [docs/agents/domain.md](docs/agents/domain.md)、[CONTEXT.md](CONTEXT.md)、[docs/adr/](docs/adr/) |
| GitHub Issues / PRD / 分诊 | [issue-tracker](docs/agents/issue-tracker.md)、[triage-labels](docs/agents/triage-labels.md) |

## Vue 开发规范

`web/` 采用 [vuejs-ai/skills](https://github.com/vuejs-ai/skills)，Claude Code 通过 `.claude/skills/` 软链共享。新增、修改或审查 Vue 行为与结构时，用 [vue-best-practices](.agents/skills/vue-best-practices/SKILL.md) 定位涉及的主题。下表列出常用入口，读过的内容无需重复加载。只改文案或样式时按需核对 i18n、设计令牌与组件规范。

| 涉及内容 | 参考文档或专项技能 |
| --- | --- |
| 状态、计算属性或侦听器 | [响应式](.agents/skills/vue-best-practices/references/reactivity.md) |
| 单文件组件结构或模板绑定 | [单文件组件](.agents/skills/vue-best-practices/references/sfc.md) |
| 组件间传值、事件或双向绑定 | [组件数据流](.agents/skills/vue-best-practices/references/component-data-flow.md) |
| 提取或修改组合函数 | [组合函数](.agents/skills/vue-best-practices/references/composables.md) |
| Vue Router、导航守卫、路由生命周期 | [vue-router-best-practices](.agents/skills/vue-router-best-practices/SKILL.md) |
| Pinia、Store、共享状态 | [vue-pinia-best-practices](.agents/skills/vue-pinia-best-practices/SKILL.md) |
| Vue 组件测试、E2E 测试 | [vue-testing-best-practices](.agents/skills/vue-testing-best-practices/SKILL.md) |
| Vue 运行时错误、警告、异步异常 | [vue-debug-guides](.agents/skills/vue-debug-guides/SKILL.md) |
| 可复用、支持响应式输入的 composable | [create-adaptable-composable](.agents/skills/create-adaptable-composable/SKILL.md) |
| Vue JSX | [vue-jsx-best-practices](.agents/skills/vue-jsx-best-practices/SKILL.md) |
| 明确要求使用 Options API | [vue-options-api-best-practices](.agents/skills/vue-options-api-best-practices/SKILL.md) |

通用响应式、组件边界与组合函数写法以这些技能为准（旧页面不符时，当前改动按新规范实现；全量迁移单独处理）；接口契约、权限、i18n、Naive UI 封装与动效/设计令牌仍按本仓约定执行。`web-react/` 不适用本节。

## 常用验证命令

按实际改动面选择最小充分验证；后端解决方案是 `.slnx` 而非 `.sln`。

```bash
dotnet build backend/TenonAdmin.slnx -c Release
dotnet test backend/TenonAdmin.slnx --filter "FullyQualifiedName~<ChangedTestClass>"
dotnet run --project backend/samples/MinimalHost
```

前端在受影响模板目录（`web/` 或 `web-react/`，Node.js `>= 22.12`）执行 `npm run lint`、`npm run typecheck`、`npm test`（`web-react` 全量单测内存吃紧时按 CI 拆 3 片 `--shard=1..3/3`）、`npm run build` 或 `npm run gen:api`。改动 OpenAPI 契约时运行 `node scripts/check-contract-drift.mjs`（会自起宿主重生成双端 schema，注意保护工作区已有改动）；改动代理指令或技能时运行 `node scripts/check-agent-guidance.mjs`。多数据库与本地联调命令见 [repository-reference](docs/agents/repository-reference.md#commands)。

## 工具与运行时适用范围

产品契约、任务参考和通用执行规则适用于所有代理。下方 OMX 技能路由、`.codex/` 配置、`agent_type` 和持久状态协议仅在支持相应能力的 Codex/OMX 宿主中适用。Claude Code 等工具使用自身原生能力与 `.claude/skills/` 入口；OMX 流程的宿主支持和权限检查仍须满足，不能以其他工具替代权限证明。

<!-- CODEGRAPH_START -->
## Code lookup

When `.codegraph/` exists, use `codegraph_explore` or `codegraph explore "<symbol or question>"` before text search to locate or understand code. If it cannot cover the requested material or is unavailable, use `rg` / `git grep` and targeted reads. Do not create an index unless requested.
<!-- CODEGRAPH_END -->

<!-- OMX:AGENTS:START -->
<!-- AUTONOMY DIRECTIVE — DO NOT REMOVE -->
Complete authorized work autonomously through implementation and verification. Resolve routine details from context; ask only when missing information materially changes the result or an action needs authority the user has not provided.
<!-- END AUTONOMY DIRECTIVE -->
<!-- omx:generated:agents-md -->

## Execution

<!-- OMX:GUIDANCE:OPERATING:START -->
- Default workflow: understand → execute → verify → report. A request to build or fix includes doing the work; an analysis or review request stays read-only unless changes are also requested.
- 在系统、开发者和运行时权限边界内，用户当前的明确指令优先于技能里的指令。保留已有授权和无关工作区改动。保护密钥与凭证。涉及敏感凭证的操作、删除、付款、对外发布或不可逆操作前，确认用户已明确授权相应对象和范围。
- Give a short initial update and meaningful progress updates. Lead the final answer with the result, relevant validation, and remaining gaps; use concise prose and formatting only where useful.
- Prepare all authorized, reversible work before a required approval. If a skill blocks progress, link the exact instruction, explain why it applies, and finish independent work first.
- Incorporate newer user messages into the active task, preserving completed work and earlier non-conflicting requirements.
- Prefer existing code, native features, and installed dependencies. Add dependencies only when requested. For cleanup, identify scope and behavior first; preserve regression coverage for changed logic.
<!-- OMX:GUIDANCE:OPERATING:END -->

## Skills and workflows

Load the selected `SKILL.md` before applying it, then only the references needed for the current branch. Project recipes are indexed in [skills/README.md](skills/README.md); OMX skills live in `.codex/skills/`. Role TOMLs are not skills.

Explicit `$name` invocations run left-to-right and override implicit routing. Use hook routing within the authorized task and runtime gates. Resolve keyword ambiguity from the user’s intent. Mentioning a workflow while discussing or editing it is not an instruction to execute that workflow.

| Request | Workflow |
| --- | --- |
| Clear implementation or focused fix | Execute directly |
| Lightweight plan or plan review | `$plan` |
| 单个会改变结果的缺失信息 | 提出一个聚焦问题，继续不依赖答案的工作 |
| 需要系统梳理目标、范围和取舍，或明确要求深度访谈 | `$deep-interview` |
| Architecture consensus | `$ralplan` |
| Explicit hands-off orchestration | `$autopilot`: `$deep-interview → $ralplan → $ultragoal` |
| Durable multi-goal execution | `$ultragoal` |
| Approved coordinated parallel implementation | `$team` |
| Read-only investigation | `$analyze` |

Standalone stages may reuse inputs that meet their contract. Ordinary work does not silently become a persistent mode. `$ralph`, `$ultrawork`, `$pipeline`, `ecomode`, and `swarm` are retired entrypoints; retain legacy state handling only for recovery/cancellation.

In Codex App outside attached tmux, `omx team`, `omx hud`, and `omx question` require the OMX CLI runtime or a supported bridge. Use native tools for ordinary work and structured questions when supported; otherwise ask one concise question. For an explicitly requested runtime workflow, load its skill and check its documented support before adapting; an unsupported authority check is not permission to bypass its gates.

## Delegation

<!-- OMX:GUIDANCE:SPECIALIST-ROUTING:START -->
Delegate bounded, independent work when it improves throughput or confidence; continue useful local work in parallel. Use the installed `agent_type`: `explore` for repository facts, `researcher` for official references, `dependency-expert` for package decisions, `executor` for implementation, and the relevant installed review/debug role for specialist checks.
- Give each child a concrete deliverable and scope; assign disjoint files for writes. Children preserve other edits and report evidence, blockers, and scope changes to the leader.
- The leader owns mode selection, integration, final verification, and stop decisions. Children recommend handoffs rather than recursively orchestrating.
- Use the host's actual concurrency limit. Reserve `worker` for a Team runtime assignment.
- In Conductor workflows, native children are read-only/advice-only, and reporting requires separate host-authenticated caller, parent, and target proof. Without that proof, reporting and product writes remain denied; implementation requires Team's separate authority checks.
- If native role routing reports `role_routing_unavailable` during adapted Ralplan, run `omx ralplan preflight --json`; stop on `unsupported_documented_leader_proof`. Prompt labels, local state, and session metadata cannot substitute for host authority.
<!-- OMX:GUIDANCE:SPECIALIST-ROUTING:END -->

<!-- OMX:MODELS:START -->
主模型默认继承用户配置。角色模型和推理档位以 `.codex/agents/*.toml` 为准，轻量定位与复杂实现、评审按任务强度分工。修改同名角色提示时同步 `.codex/prompts/*.md` 正文与 TOML 内嵌正文，保留角色权限和交付格式。
<!-- OMX:MODELS:END -->

## Verification

<!-- OMX:GUIDANCE:VERIFYSEQ:START -->
Define what proves the requested result, run the smallest relevant checks, and read their output. For changed logic, use targeted regression tests plus applicable lint/typecheck/build checks. For instructions, validate discovery, links, metadata, and consequential workflow decisions; do not add tests that only mirror wording. Run mandated checks, but broaden or repeat only for new changes, failures, or unresolved risks. Report unavailable validation explicitly and stop when the requested work is verified.
<!-- OMX:GUIDANCE:VERIFYSEQ:END -->

## Durable Runtime Invariants (canonical SSOT)

This section is the single source of truth for durable state ownership, hook boundaries, cancellation, and Team coordination. Skills and role prompts reference it; they must not restate or weaken these rules.

### State and hook ownership

- Durable state is authoritative only in the current, proven session or Team scope. Compatibility discovery is read-only and never grants write authority.
- Hooks own normal skill activation and workflow-state persistence under `.omx/state/`; skills do not duplicate or mutate hook-owned state except through documented recovery paths.
- Native hook payloads, prompt labels, task text, cwd, environment, pointers, transcripts, markers, and local trackers are routing or diagnostic data, not ownership or write authority.
- The Team state files and `omx team api ... --json` are the source of truth for task lifecycle and mailbox coordination.

### Cancellation boundary

- Cancellation parses and validates arguments before mutation, resolves one exact writable scope, freezes and revalidates target identity, mutates only proven targets, and leaves unrelated sessions, legacy roots, Team artifacts, and tmux sessions untouched.
- Ralph cancellation must satisfy its documented terminal post-conditions in the same scope; linked modes are handled only when the link is proven.
- `--force` does not widen cancellation scope; it only removes the selected exact-session native-stop entry after the same authority checks. `--all` is unsupported.
- Team cancellation requires exact frozen Team root, internal name, session, leader pane, and runtime identity. It fails closed when that proof is unavailable or changes; it must not enumerate or broadly kill Team sessions or recursively delete unrelated Team state.

### Team protocol

- Team runtime is explicit and outside the default workflow. Ultragoal does not auto-launch Team, and ordinary workflows do not silently become Team runs.
- Workers ACK startup, claim before work, transition task status through the lifecycle API, use release only for rollback, and report verification evidence. Leaders own integration, final verification, and shutdown decisions.
- Prefer durable state writes and `omx team api ... --json` dispatch. Direct `tmux send-keys` is fallback-only, never primary dispatch; manual pane actions require prior state/evidence checks.
- Team shutdown waits for terminal task state and uses exact Team authority. It does not shut down active work unless explicitly aborting.

### Ultragoal ownership

- `.omx/ultragoal/goals.json` is the leader-owned plan and `.omx/ultragoal/ledger.jsonl` is its durable audit trail. Workers report task evidence only; they do not create worker ledgers, mutate Ultragoal artifacts, or checkpoint goals.
- Shell commands and hooks do not mutate hidden Codex goal state. The active agent uses `get_goal`, `create_goal`, and `update_goal` only at the documented gates, then checkpoints with a fresh `get_goal` snapshot.

## Runtime maintenance

Load `$cancel` when a proven active mode completes, is cancelled, or reaches a hard blocker; never clear unrelated state. Use normal repository tools for ordinary work; `omx sparkshell --tmux-pane` is an explicit operator aid.

For manual Team pane handoff, freeze and verify the target; load a fresh named tmux buffer, verify its contents, clear the composer with `C-u`, paste with bracketed paste, then recapture to verify acceptance. A failed buffer or authority check blocks the handoff.

Preserve runtime overlay markers (`<!-- OMX:RUNTIME:START -->` / `<!-- OMX:RUNTIME:END -->`, `<!-- OMX:TEAM:WORKER:START -->` / `<!-- OMX:TEAM:WORKER:END -->`). `omx setup` can regenerate managed blocks and installed skills/prompts; run it for installation work, then review its diff against this repository's customizations. Use `omx doctor` for installation diagnostics.
<!-- OMX:AGENTS:END -->
