# CONTEXT.md — 领域术语表

> 本文件只回答「这个词在本仓精确指什么」，不展开实现细节（实现见对应设计文档、ADR 与模块台账）。约定见 [docs/agents/domain.md](docs/agents/domain.md)。

## 通用（内核与前端边界）

| 术语 | 定义 |
|---|---|
| 内核 | `backend/src/TenonAdmin.{Core,SqlSugar,Services,AspNetCore}` 四包 + 元包 `TenonAdmin`。核心四包运行时仅依赖 `SqlSugarCore` 与 `Microsoft.*`。 |
| 卫星包 | 按需安装的可选独立 NuGet 包：`TenonAdmin.Caching.Redis`、`TenonAdmin.Excel`、`TenonAdmin.Email.MailKit`、`TenonAdmin.Auth.{WeCom,DingTalk,GitHub,WeChat}`、`TenonAdmin.Workflow`、`TenonAdmin.Integration`。 |
| 消费者 | 安装这些包构建自有后台的开发者；其业务程序集经 `options.ApplicationAssemblies` 挂入。 |
| 可替换性契约 | `ReplaceabilityTests`（及工作流 `WorkflowReplaceabilityTests`）锁死的产品契约：内置服务 `TryAdd*` 注册、消费方前置注册即胜出、方法标 `virtual` 支持子类覆写单步、模块可禁用并接管路由、`ApplicationAssemblies` 自动建表与挂控制器。历史台账常简称「六件套」。 |
| `ApiId` | 后端 `long` 标识的跨端类型契约：JS 安全整数范围内序列化为 JSON number，超出范围序列化为十进制 string；双前端统一声明为 `number | string`，严禁 `Number()` / `parseInt()` 强转。 |

## 定时任务（Scheduling）

| 术语 | 定义 |
|---|---|
| 任务（Job） | `sys_job` 一行：触发配置 + 载荷 + 失败策略 + 日志模式 + 运行状态的完整声明。一个任务恰有一份触发配置。 |
| 触发配置（Trigger） | 任务行上的调度规则（Cron / 固定间隔 / 一次性 + 生效窗口）。合并进任务行，不是独立实体——本仓不说「触发器」。 |
| 载荷 / 处理器（Handler） | 任务被触发时执行的目标：编译类（`IAdminJob` 实现）、HTTP 请求、SQL 语句三类。处理器下拉列表只返回业务编译类，排除内置 `HttpAdminJob` / `SqlAdminJob`。 |
| 属性包（PropsJson） | 任务行上的字符串字典 JSON，处理器参数的唯一入口（HTTP 的 url/headers、SQL 的语句、编译类的自定义参数）。 |
| 执行记录（JobLog） | `sys_job_log` 一行 = 一次执行尝试；`EndTime` 为空即「运行中」。 |
| 日志模式（JobLogMode） | `Always`（默认全记）/ `SkipWhenIdle`（处理器调用 `MarkIdle()` 的空轮询结束后自动清理临时行，高频轮询任务默认）/ `FailureOnly`（仅保留失败记录）。执行中仍写临时行以维持 `SerialSkip` 与终止信号语义；手动触发始终保留日志。 |
| 一次触发（FireInstance） | 一个到期时刻被领取后的完整执行过程（含全部重试），同一 `FireInstanceId` 聚合多行执行记录。 |
| 领取（Claim） | 触发前对任务行 `NextRunTime` 的原子 CAS 更新；防双发的**唯一**正确性来源（租约只管效率）。 |
| 主节点（Leader） | 持有 `sys_job_lock` 租约的节点，唯一扫表发起调度者；其余节点为备（standby）。节点名由已认领的雪花 `WorkerId` 派生。 |
| 心跳（Heartbeat） | 每节点每 10s 一次：upsert 自己的 `sys_job_node` 行（前端据此计算 `IsOnline`）；主节点续租，备节点尝试夺租。 |
| 租约（Lease） | `sys_job_lock` 行上的 `LeaseUntil`；过期未续即可被备节点夺取（默认 30s）。 |
| 错过 / 补偿（Misfire） | 到期时刻迟到超过阈值（默认 60s，重启/切主/卡顿所致）。`Skip` = 不补跑只推进（默认）；`FireOnceNow` = 立即补跑一次，错过再多也只补一次。 |
| 崩溃（Panic） | 任务连续失败达阈值后的停摆态：不再调度、已发过告警，等人工恢复。 |
| 串行跳过（SerialSkip） | 默认并发模式：上次触发未结束则本次跳过并记 Skipped 记录；另一模式为并行（`Parallel`），无排队。 |
| 执行一次（Run-now） | 手动触发：在收到请求的副本本机执行，不经选主、不做领取、不动 `NextRunTime`。 |

## 工作流（Workflow）

| 术语 | 定义 |
|---|---|
| 工作流 | 本仓语境 = **AI 原生审批**，不是通用自动化编排平台。卫星包 `TenonAdmin.Workflow`，不进内核。完整文档入口：[docs/workflow/README.md](docs/workflow/README.md)。 |
| 审批中心 | 员工日常审批菜单目录（`WorkflowMenuSeed` 根 Id=`48050`），**挂示例「业务中心」模块（`ModuleId=2`）**：发起流程 / 待我审批 / 抄送我的 / 我发起的 / 我已办的。普通员工只授权本目录即可进业务中心，不必获得「系统」应用。 |
| 流程管理 | 流程治理菜单目录（`WorkflowMenuSeed` 根 Id=`48000`），**挂内置「系统」模块（`ModuleId=1`）**：流程定义 / 设计器（隐藏路由）/ 流程监控 / 长期委托。`SyncOnUpgrade` 会按种子刷回归属。 |
| Webhook 节点 | 可靠机器节点 Adapter：流转到达后由执行引擎在事务外调用配置的 HTTP 地址，结果写回流程变量；与 AI Decision 共用 execution/attempt/deadline/fence/outbox 基础设施。 |
| AI Decision 节点 | 模型只生成结构化 proposal，经服务端 schema/policy 评估与追加式审计落库。**当前版本全程 shadow-only**：永不自动批准、拒绝、完成任务或推进令牌，模型不得直接调用审批命令。 |
| 节点类型 SPI | 内置节点之外，消费者可经同一节点处理器接口注册自定义节点类型而不改内核；完整 BPMN 通用编排（消息/信号/边界事件）明确不做。 |
| 简易动态表单与挂载点 | 包内提供 ~10 种控件的单列 JSON schema 动态表单，配合审批节点上的**字段权限（`formPerms`）**控制可见/可编辑；复杂布局、公式、联动、子表不做，改走 `IWorkflowFormBinder` **表单挂载点**接入自有组件。 |
| 审批人 Provider | `IApproverProvider` SPI：节点存 provider 键 + 参数，运行时解析成具体人。内置 8 种：指定成员 / 直属主管(N 级) / 连续多级主管（沿 `SysUser.DirectorId` 运行时展开动态串行任务）/ 角色 / 职位(可限机构) / 发起人自选 / 发起人本人 / 机构负责人（`SysOrg.LeaderUserId`）。 |
| 行为语义默认值 | 拒绝→默认终止（节点可配退回）；退回重提→默认从头重走；撤销→仅限无人已审；抄送≠待办（独立列表+已读）；同一人相邻节点→默认自动通过一次，**任何向后跳转（拒绝路由/退回/重提）都重置去重基线**；委托→仅当前 Pending 办理人可委托；会签→一票否决；或签→先表态即定局；超时自动动作以当前办理人身份记原生动词并附同事务 `TimeoutFired` 事件。 |
| 空审批人策略 | 审批人解析为空时的三级可配策略（节点 > 流程默认 > 全局配置 `TenonAdmin:Workflow`）：自动通过（出厂默认）/ 转指定人 / 卡住通知管理员。 |
| 管理员干预 | 流程监控页受审计的运维恢复操作：强制转办、终止实例、跳过无审批人/空闲阻塞节点、重放出站死信（携带幂等请求号）。注意「退回待重提」属于等待发起人操作，不是无审批人阻塞，禁止跳过或强制转办。 |
| 移动端免登分享审批 | 默认关闭的一单一链 + 4 位随机数字提取码能力（`wf_mobile_share_link` / `wf_mobile_user_pref`）。未解锁仅返脱敏信封，受节点开关与个人开关双层门控，库内仅存哈希，写操作以无 `sid` 办理人主体记 `MobileShareDecision` 审计。 |
| 双模板对等策略 | `web/`（Vue）与 `web-react/`（React）的树状递归设计器及九个工作流页面均已落地并对等维护；零共享包，纯逻辑各自按契约对齐。 |

## 第三方系统接入（Integration）

> 边界决策见 [ADR 0008](docs/adr/0008-system-integration-boundary.md)，接入流程见 [skills/wire-integration.md](skills/wire-integration.md)。

| 术语 | 定义 |
|---|---|
| 接入应用 | 以自身凭据（可轮换/过期/吊销的 API Key）访问本系统开放接口的外部系统，是独立授权、限流与绑定数据范围的主体。_避免_：管理员账号、消费者（本仓消费者指使用框架的开发者）。 |
| 系统身份 | 接入应用代表自身进行自动对接时的身份，不代表某个登录用户，不写用户操作日志而记入站调用记录。_避免_：共享用户、机器人管理员。 |
| 开放业务接口 | 挂 `[OpenApi]` 与 `[OpenApiDataScope(...)]`、路由以 `api/open/v{n}/` 开头、只返回专用 DTO 的受控接口（禁止 Minimal API 或直接暴露实体），默认拒绝，须由超管逐端点授权。_避免_：后台页面接口。 |
| 普通调用 vs 可靠投递 | `OutboundAdapterBase` 用于事务外同步调第三方，不自动重试；`DeliveryAdapterBase` + `IDeliveryOutbox.EnqueueAsync` 在业务同一事务内入队，租约领取后异步投递并按对方幂等/查询能力恢复。 |
| 结果未知（Unknown / 待核对） | 请求已发出但超时、断连或耗时越过租约安全窗口，无法断定对方是否已执行（建连前/认证前超时归为「未发出」而非结果未知）。严禁盲目当失败重发，须按去重/查询能力对账或交人工核对。 |

## MCP 用户委托

> 边界决策见 [ADR 0009](docs/adr/0009-mcp-user-delegation.md)，接入、工具与会话规则见 [MCP 卫星包](docs/mcp-design.md)。

| 术语 | 定义 |
|---|---|
| MCP 客户端授权 | 用户允许某个 AI 客户端在约定期限和工具范围内代表本人操作的记录。每份授权可单独撤销，调用主体始终是该用户。 |
| 独立授权 | 生命周期独立于网页会话的 MCP 客户端授权，仍受账号状态、当前权限、数据范围和授权期限约束。 |
| 会话绑定授权 | 关联批准时那一次后台登录会话的 MCP 客户端授权。该会话失效时授权随之失效，重新登录不会恢复旧授权。 |

## 可选应用安全

> 产品定位见 [ADR 0006](docs/adr/0006-general-admin-optional-security.md)：通用后台内核 + **可选**安全能力；**不是**等保合规产品。历史评估边界见 [ADR 0005](docs/adr/0005-mlps-kernel-assessment-boundary.md)。定稿键名见 [security-optional-config.md](docs/agents/security-optional-config.md)。

| 术语 | 定义 |
|---|---|
| 定级对象 | 实际承载业务、数据和用户的已部署信息系统。**TenonAdmin 内核本身不是定级对象**，不得宣称内核「已通过等保」。 |
| 可选应用安全 | 身份鉴别加强、会话模式、密码/锁定策略等应用层控制。默认宽松、零配置可跑；消费者**显式打开**独立开关后启用，不设「一键完整合规档」。 |
| TOTP 与恢复码 | 基于时间的一次性动态口令（运行时总闸 `sys.security.totp.enabled` / 部署地板 `Security:Totp:Enabled`，默认关闭）。用户自助绑定后一次性展示恢复码（服务端仅存哈希，使用后清除 MFA 并吊销会话）；管理员可按用户置 `ForceTotp` 或清除 MFA。 |
| Cookie 会话与双提交 CSRF | `Security:Session:CookieMode=true` 时，refresh 仅存 `HttpOnly` Cookie（`tenon_rt`）、access 仅驻内存，写请求须带 `X-Tenon-CSRF` 头与可读 `tenon_csrf` Cookie 常量时间比对；默认 `false` 保持 body/localStorage 兼容。 |
| 高危操作再次确认 | 对改密、清 MFA、高敏权限等操作，在可配置时间窗（`ReauthWindowMinutes`）内再次校验密码或 TOTP。 |
| 窄域秘密保护 | `IDataProtectionKeyProvider` + `ISecretProtector`：仅为 TOTP 种子等内核秘密提供信封加密保护，**不是**全库字段加密产品。 |

### 已废止历史术语（仅防旧文档串味）

| 术语 | 状态 |
|---|---|
| `Profile=Level3` / Level3 三期交付 / 测评证明 / InitGrant 邀请绑定 | **已废止为产品目标**（ADR 0006）。代码中仅保留过渡期配置兼容读取，不再 fail-closed 阻断启动，不得在新代码或文档中恢复该产品承诺。 |
