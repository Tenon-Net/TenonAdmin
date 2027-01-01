# Changelog

This project follows [Semantic Versioning](https://semver.org/).
Format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

Release cadence: **development happens on `dev`, releases happen on `main`** — merge `dev` into `main` first, then tag `v*` **on `main`**. Tags are branch-independent, so tagging elsewhere would trigger the release workflow just the same; there's a gate for that: if the tagged commit isn't on `main`, the release is rejected.

Once a tag triggers `backend-release`, it first runs build + tests + template smoke test (`dotnet new tenon-app` must restore and compile successfully), and only pushes to nuget.org if everything is green.

The step-by-step release runbook (version bump, verify, merge to `main`, tag) lives in [`docs/releasing.md`](https://github.com/Tenon-Net/TenonAdmin/blob/main/docs/releasing.md).

> When releasing, **both halves' version numbers must be updated together**: the backend version is injected from the tag via `-p:Version`, while `web/package.json`'s `version` is a build-time constant **shown in the login page footer**. Forget to update it, and the version the user sees in the UI won't match the package they installed.

> **This file is the source of truth for what shipped**, not the GitHub Release page: `backend-release` creates that page with `gh release create --generate-notes`, which drafts "What's Changed" from merged PRs only. Feature commits pushed straight to `dev` (common in this repo) never show up there, while unrelated PRs (docs, CI) do — so the release page can look complete while missing the actual content. The runbook's post-release step now replaces that draft with the matching section of this file.

<!-- #region releases -->
## Unreleased

## 0.9.2 - 2027-01-01

### Added

- **工作流手机免登审批**（#101）。办理人可在「待我审批」开启手机审批，通过分享链接和 4 位提取码查看单据摘要、预览允许查看的附件，并同意、拒绝或退回。Vue 和 React 均提供 `/m/approve` 页面，支持在实例详情补发链接、在流程监控中作废链接。
- **工作流分享配置与扩展**。手机审批默认关闭。启用 `TenonAdmin:Workflow:MobileApproval:Enabled` 时必须在同一配置节设置 `PublicBaseUrl`。分享链接通过 URL 片段传递凭证，前端读取后立即从地址栏移除。链接按任务和办理人签发，支持过期、输错锁定、独立限流与操作审计。宿主可替换投递、摘要、审批和自动分发服务。
- **自定义字号**。Vue 和 React 的外观设置及手机审批页支持以 1 px 为步长在 12–20 px 之间调整，也可选择小号、常规、大号或特大。字号默认 14 px，保存在本地，独立于界面密度。

### Changed

- **工作流实例详情**。双端隐藏内部引擎标识，仅向有流程监控权限的用户显示事件时间线。
- **本地开发登录**。`MinimalHost` 在 Development 环境首次创建管理员时使用固定的示例密码，显式配置优先，已有账号的密码保持不变。开发登录页预填并提示示例值，启动时仅在采用内置默认账号和密码时提示。请勿将开发示例暴露到公网。

### Fixed

- **Vue 工作流返回导航**。实例详情页支持返回有效的站内来源页，导航失败时保留当前详情标签。
- **React 测试清理**。修复测试中组件卸载后仍有 `useDelayState` 定时器运行的问题。

## 0.9.1 - 2026-12-24

### Added

- **工作流管理员强制退回干预**（`#94`、`#96`）：`TenonAdmin.Workflow` 新增 `AdminForceReturnCmd`、`AdminForceReturnOp`、`IWfAdminInterventionService.ForceReturnAsync`、`IWorkflowNotifier.InstanceReturnedAsync` 与端点 `POST /api/v1/workflow/instance/force-return`（含 `WorkflowMenuSeed` 权限项），支持管理员将运行中、阻断或并行实例退回至已走过的目标节点（默认 `start`）供发起人重提；同步更新 OpenAPI `schema.d.ts` 及 Vue（`web/`）与 React（`web-react/`）监控/详情页操作与空节点弹窗守卫。
- **工作流运行态停顿判定与批量读取器**（`#95`）：公开 `WfRuntimePause`（`Snapshot`、`Describe`、`IsReturnedAwaitingResubmit`、`CanWaitForResubmit`，保持 `MayBlockWithoutApprover` 为 `internal`）并使生命周期事件判定顺序无关；新增可替换服务 `IWfRuntimePauseReader` / `WfRuntimePauseReader`（`TryAddScoped` 注册，保留 `IOrgScoped` 数据范围过滤），用于批量对账实例停顿状态。
- **机构隔离安全的已发布流程定义只读解析器**（`#100`）：新增独立可替换接口 `IWfPublishedDefinitionReader`（保持 `IWfDefinitionService` 兼容）与 `WfPublishedDefinitionOutput`，提供 `GetPublishedAsync` / `GetPublishedByNameAsync`；在保留 `IOrgScoped` 与软删过滤的前提下额外放行全局共享（`CreateOrgId == null`）及调用方本机构已发布定义，多条同名无法唯一消歧时抛出新增错误码 `WorkflowErrorCode.DefinitionNameAmbiguous`（`48056`，已同步双端中英文文案）。
- **公开 `RolePermissionFallbackAttribute` 并支持动作级 `[ActiveSession]` 覆写**（`#98`）：将 `TenonAdmin.AspNetCore.RolePermissionFallbackAttribute` 调整为 `public sealed`，方便消费方在外部程序集编写自定义/复合权限码校验端点并保留 `MenuController.Routes` 可见性；控制器类级 `[RolePermission]` 在动作级单独标注 `[ActiveSession]`（且动作未显式再标 `[RolePermission]`）时跳过权限码校验，并与 `MenuController.Routes` 共用同一可授权路由判定。

### Changed

- **Vue 模板升级 `tenon-naive-pro-table` 至 `0.3.2`**（`#99`）：列显式设置 `align` 而未单独指定 `titleAlign` 时，表头优先跟随列级 `align` 而非回退至全局默认的 `center`。
- **代码结构与可维护性整理**：后端抽取共享 OpenAPI schema transformer、统一注入 `TimeProvider` 并补齐 XML 注释；`TenonAdmin.Workflow` 拆分大型 partial 类并抽取共享查询辅助；Vue（`web/`）与 React（`web-react/`）拆解权限洞察、用户管理、实例详情等大页面并去重剪贴板/模块工具。

### Fixed

- **工作流并行分支卡片显示内部 `armId` 与 meta 错位**（`#97`）：`WfParallelArmOutput` 新增 `ArmName` 并在回放投影时填入去空白后的 `WfParallelArmDefinition.Name`（空/空白返回 `null`），已同步重新生成双端 `schema.d.ts`（含 `PingController` 待同步 XML 注释）；Vue 与 React `WfParallelForksCard` 优先展示 `armName`（兼容 `detail.model` 与 `armId` 兜底），并移除 Vue `.wf-meta` 在水平 flex 行内的多余 `margin-top`。
- **SqlSugar 显式布尔比较**：将 `TenonAdmin.Mcp` 与 `TenonAdmin.Services` 等查询中的布尔谓词改为显式比较表达式，保障跨数据库方言兼容性。

## 0.9.0 - 2026-12-22

### Added

- **可选卫星包 `TenonAdmin.Mcp`**：提供按用户委托授权的 MCP 服务端（`AddTenonAdminMcp` 配合 `AddTenonAdmin` 回调中显式调用 `o.UseMcp()` 启用，`TenonAdmin` 元包不包含此包，安装并显式开启后才会建表 `mcp_grant`/`mcp_audit` 与挂载端点）。
  - 支持个人访问令牌（`TokenHours`/`BoundHours`）与外部 OAuth 受保护资源校验（RFC 9728 `/.well-known/oauth-protected-resource/mcp`），通过 `/mcp` 提供 Streamable HTTP、工具列表变更通知与逐调用审计（仅记录元数据，不落盘原始输入、输出或凭据）；默认不开启内置诊断，显式设置 `EnableDiagnostics` 后提供 6 个只读诊断工具（`get_current_user`、`inspect_user_permissions`、`inspect_role_permissions`、`trace_menu_permissions`、`query_exception_logs`、`query_operation_logs`），以及错误码 `McpErrors.InvalidArguments`（`51001`）。
  - 新增本人授权管理接口（`/api/v1/personal/mcp`）与受机构数据范围及再认证保护的管理员撤销接口（`/api/v1/sys/mcp/{userId}`）；`UserProfile` 新增默认省略的 `McpEnabled` 标记（仅在启用 MCP 的宿主中由 `McpProfileFilter` 置 `true`），同步在 Vue（`web/`）与 React（`web-react/`）个人中心接入 MCP 授权管理界面（含 Playwright E2E 与组件测试）。
  - 新增扩展接口 `IUserAccessRevocationHandler`（用户停用、删除或管理员重置密码时在同一事务内撤销扩展授权，`UserService` 保留原主构造函数兼容并新增注入处理器列表的重载）、`ISessionService.IsActiveWithoutTouchAsync`（只读校验会话归属与有效性且不刷新网页活动时间；自定义实现未覆写时默认拒绝依赖会话的授权），并将 `JavaScriptSafeInt64Converter` 公开为 `public`。
- **用户联系座机与备注字段**（`#92`）：`SysUser` 新增两项可空演进列 `Tel`（最长 32 字符，标记 `IsOnlyIgnoreUpdate = true` 避免常规资料更新误覆盖并发写入，并纳入 `SensitiveDataMasker` 脱敏及 `GET /api/v1/sys/user/{id}/sensitive` 按需揭敏）与 `Remark`（最长 256 字符，接入用户列表/详情与 `UserExportProfile` 默认未勾选导出列）。新增错误码 `ErrorCode.UserTelTooLong`（`42032`）与 `ErrorCode.UserRemarkTooLong`（`42033`）；`UpdateUserInput` 通过 `HasTel`/`HasRemark` 支持省略保留原值、显式 `null` 清空。同步更新 Vue / React 双端表单、类型、中英文文案与 OpenAPI `schema.d.ts`。
- **可配置的雪花 ID 纪元**（`#93`）：`AdminIdOptions` 新增可选 `DateTimeOffset? Epoch`（对应 `TenonAdmin:Id:Epoch`，默认 `null` 时保持 `2020-02-20T02:20:02Z` 不变）。`SnowflakeIdGenerator` 公开 `DefaultEpoch` 与 UTC 归一化的 `Epoch` 属性，保留原有构造器、`ForAssignment` 与 `CurrentFloor` 签名不变并新增带 `epoch` 重载；DI 装配（API 宿主与独立 Worker）保留 `WorkerIdAssignment`（`WorkerIdLeaseGuard` 与 `JobTime.ResolveWorkerId` 继续生效），显式配置无效纪元时在领槽/启租约前快速失败；`DatabaseInitializer` 启动期校验种子地板同步读取当前发号器/配置纪元，运行时 `NextId()` 拦截 `<= 0` 与超出 41 位毫秒容量上限（约 69.7 年）的时间戳。

### Fixed

- `TenonAdmin.Mcp`：开启 `RequireSession` 时启动期按审计批次永久撤销仍在有效期内的存量独立授权，并将「可撤回」与「当前可用」状态解耦，允许用户在个人中心撤回暂不可用的授权。
- `TenonAdmin.Mcp`：日志诊断工具改为在原始时间窗口内分页匹配路由模板后再应用条数上限，避免同前缀的无关路由挤占匹配结果。
- 双前端 MCP 概览页改为统一从生成契约读取 `oAuthEnabled`（兼容未装配 MCP 的宿主回退类型）。

### Docs

- 重写三语根 README（`README.zh-CN.md`、`README.md`、`README.ja.md`）：精炼主副标题与核心卖点标题，切换为动态 NuGet 版本徽章，并补齐兼职机构、TOTP / Cookie+CSRF、S3 扩展等现行能力说明。
- 新增 `docs/mcp-design.md` 与 `docs/adr/0009-mcp-user-delegation.md`，补充中英文文档站 `TenonAdmin:Id:Epoch` 说明及风险警示，并更新 `AGENTS.md` / `CONTEXT.md`。

## 0.8.9 - 2026-12-18

### Fixed

- 修复 `DictService.AddItemAsync` 与 `UpdateItemAsync` 校验 `(DictTypeCode, Value)` 唯一性时误清 `ISoftDelete` 过滤器导致自定义字典项软删后同编码永久死锁（持续抛出 `ErrorCode.DictItemValueExists`）的缺陷；改为仅针对未删除的活跃字典项判重，保留软删历史行的原始编码与值供审计，同时允许删除后以相同编码重新创建。
- 加固 `DictService` 事务一致性与查询确定性：`AddItemAsync`/`UpdateItemAsync` 写前校验目标未删除的 `SysDictType` 存在（缺失抛 `ErrorCode.DictTypeNotFound`）；`DeleteTypeAsync`/`DeleteTypesBatchAsync`/`DeleteItemsBatchAsync` 使用 `ExecuteInTransactionAsync` 包裹，删除非系统字典类型时对其下未删除子项改为软删除（置 `IsDelete = true` 并更新 `UpdateTime`/`UpdateUserId`），物理清理仍由 `RecycleBinService.PurgeDictTypeAsync` 执行并避免误删已重建同名类型的活跃子项；写操作统一在写前调用 `EnsureAfterCommitSupported()` 并通过 `RunAfterCommitAsync` 延后执行缓存失效与 `DictChangedEvent` 发布（活跃事务内 `GetItemsByTypeAsync` 绕过共享缓存防回滚污染）；`PageTypesAsync`、`GetItemsByTypeAsync` 与 `PageItemsAsync` 补充次级 `OrderBy(Id)` 保障同 `Sort` 值跨数据库排序稳定。

## 0.8.8 - 2026-12-18

### Added

- `TenonAdmin.Services` 新增可替换回收站领域服务 `IRecycleBinService` / `RecycleBinService`（`ServicesSetup` 中以 `TryAddScoped` 注册，公开与按实体子步骤方法均为 `virtual`）以及按实体泛型的生命周期策略接口 `IRecyclePolicy<TEntity>`（支持多重注册并在恢复/彻底删除同一数据库事务内依次触发 `BeforeRestoreAsync`、`AfterRestoreAsync` 与 `BeforePurgeAsync`）；原 `RecycleBinItem` 与 `RecycleBinPageInput` DTO 上移至 `TenonAdmin.Services` 命名空间，`RecycleBinController` 改为委托给 `IRecycleBinService` 的薄控制器并保留原 4 参构造函数兼容。
- `TenonAdmin.Workflow` 在 `WfModel` 与 `WfNodeProps` 新增可空属性 `DeduplicateAdjacentApprovers`（及 `EnterNodeOp.ShouldDeduplicateAdjacentApprovers` 虚方法），支持按审批节点或流程模型显式关闭「相邻审批节点同一审批人自动去重跳过」（`multiLeader` 继续豁免，其余默认仍为 `true` 且 `WfModelJson` 省略 `null` 值保持存量模型 100% 兼容）；同步更新 Vue（`web/`）与 React（`web-react/`）的 `src/workflow/schema.ts` 与 OpenAPI `src/api/schema.d.ts`。

### Fixed

- 修复 `RecycleBinController.Purge` 未对除字典类型外的实体校验 `IsDelete == true` 已软删态及内置保护（用户超管 `IsSuperAdmin` / `Id == 1`、内置模块 `Id == 1`、种子配置 `Id < 1000`、内置定时任务 `IsSystem`、含内置字典项的字典类型）导致在线记录或关联表被直接物理硬删的隐患，并将关联清理、`BeforePurgeAsync` 与 `HardDeleteAsync` 纳入 `ExecuteInTransactionAsync` 原子事务；`Restore` 补齐父机构、用户主属及 `SysUserOrg` 兼职机构/岗位、顶级目录 `ModuleId` 与父菜单引用一致性校验，并将权限/数据范围、`portal:gen`、配置/字典缓存与事件失效统一延后至 `RunAfterCommitAsync` 提交后触发。
- 修复 Vue 模板角色授权抽屉未刷新可用模块列表且未过滤停用模块、停用节点、空目录与停用模块下顶级节点的问题，并按 `Set` 去重顶级 `MenuType.Menu` 勾选 ID。

[公开接口清单与升级示例](https://github.com/Tenon-Net/TenonAdmin/blob/main/docs/upgrades/0.8.8.md)

## 0.8.7 - 2026-12-16

### Added

- `TenonAdmin.Services` 新增可替换票据服务 `IExternalAuthTicketService` / `ExternalAuthTicketService`（`TryAddScoped` 注册）与 `ExternalAuthTicket`；`IAuthService` 新增默认接口方法 `CompleteExternalTicketExchangeAsync`，`IConfigService` 新增默认接口方法 `GetFreshValueByKeyAsync`（内置实现直查数据库权威值，尊重子类覆写 `GetValueByKeyAsync`），`ISessionService` 新增默认接口方法 `ValidateRefreshTokenBindingAsync` / `ResolveOwnedSessionIdAsync`，`ITokenProvider` 新增默认接口方法 `ValidateAccessTokenAsync`（`JwtTokenProvider` 已实现）。
- `TenonAdmin.SqlSugar` 新增嵌套安全事务扩展 `SqlSugarTransactionExtensions`（`ExecuteInTransactionAsync`、`TryExecuteInTransactionAsync`、`RunAfterCommitAsync`、`RunWithBestEffortAfterCommitAsync`、`HasTrackedTransaction`、`EnsureAfterCommitSupported` 及嵌套失败 `RollbackOnly` 传染保护）。

### Fixed

- 修复 `ExternalAuthController.Exchange` 直接读缓存跳过 `IAuthService` 且未复核外部提供方启用状态、用户状态与会话/令牌绑定的安全缺口；票据升级为携带 `Provider`/`UserId`/`SessionId` 的包装载荷（兼容内存与 Redis 旧格式 `LoginOutput` 反序列化，默认 fail-closed 拒绝无 provider 旧票据，可通过子类覆写 `AllowLegacyTicketWithoutProvider` / `AllowOutputTokenReplacement` 调整策略），保留控制器 8 参构造函数兼容，兑换拒绝或签票取消时自动吊销未交付会话，并支持外部登录提供方开关与开户策略直查数据库避免并发慢读陈旧缓存旁路。
- 修复 `SqlSugarRepository.DeleteAsync`/`RestoreAsync`（含唯一字符串列 `_del_{id}` 释放）及系统、工作流、集成模块中内层 `UseTranAsync` 提前提交或回滚外层物理事务的原子性隐患；统一改为参与既有外层事务并延迟缓存失效/实时通知/告警等副作用至最外层提交后独立执行；修复 `DeliveryDispatcher` 并发派发缺失 `ExecutionContext.SuppressFlow()` 导致的 `SqlSugarScope` 事务上下文串扰、`SessionService.OpenAsync` 单端并发预热降级与吊销恢复，以及活跃事务内 `ConfigService`/`RbacPermissionProvider`/`DataScopeProvider`/`MenuService`/`OpenAppAuthorizationService`/`SessionService`/`SessionActivityTracker` 读写共享缓存导致的回滚污染。

[公开接口清单与升级示例](https://github.com/Tenon-Net/TenonAdmin/blob/main/docs/upgrades/0.8.7.md)

## 0.8.6 - 2026-12-16

### Added

- `SysFile`、`FileUploadInput`、`ChunkInitInput`、`ChunkCompleteInput` 与 `/api/v1/sys/file/upload` 新增可空 `CorrelationId`（长度上限 64）；`PersistAsync` 与秒传引用行创建时随 `sys_file` 插入同一语句原子落库，CodeFirst 经 `ISchemaInitializer` / `SysFileSchemaInitializer` 自动补充过滤唯一索引 `uk_sys_file_correlation_id`（`WHERE CorrelationId IS NOT NULL AND IsDelete = 0`，兼容 SQLite / SQL Server / PostgreSQL / MySQL 8.0.13+）。传入非空 `CorrelationId` 时始终新建独立引用行，不返回旧文件记录；`IFileAccessGuard` 可直接读取 `SysFile.CorrelationId`。
- 新增可选存储枚举扩展点 `IEnumerableFileStorage`（`LocalFileStorage` 默认实现）及 `AdminUploadOptions.EnableOrphanGc`（默认 `false` 显式开启）/`GcOrphanGraceHours`（默认 `24`）；开启后 `FileGcService` 仅清扫 `yyyyMMdd/` 上传分桶内超宽限期且无任何 `sys_file` 记录（含软删）的孤儿物理文件，并通过在途路径追踪保护“先过期、后落库”的慢上传不被误删。
- 新增错误码 `ErrorCode.FileCorrelationIdInvalid`（44008）与 `ErrorCode.FileCorrelationIdDuplicate`（44009），同步补齐 Vue / React 双前端中英文文案与 OpenAPI `schema.d.ts`。

### Fixed

- `FileService.UploadAsync` 落盘时计算小写十六进制 SHA-256 并写入 `SysFile.Hash`（与分片上传格式一致），不可回退流单遍流式计算，可回退流保留 `CanSeek` 以兼容 S3 等替换存储。
- `FileService.PersistAsync` 在 `IFileStorage.SaveAsync` 成功后若 `InsertAsync` 抛异常，尽力按存储返回的实际路径调用 `IFileStorage.DeleteAsync` 清理刚落盘的文件，再重抛原异常（确认属 `CorrelationId` 唯一冲突时转为 `FileCorrelationIdDuplicate`）。

[公开接口清单与升级示例](https://github.com/Tenon-Net/TenonAdmin/blob/main/docs/upgrades/0.8.6.md)

## 0.8.5 - 2026-12-14

### Added

- 工作流支持按业务上下文匹配多个表单挂载点，退回、重提、审批节点通过和终态回写均在命令事务中执行。审批人解析可读取实例、业务键、变量和节点。
- 流程模型可限制通用发起、转办、委托、退回、重提和撤销。Vue 与 React 详情页同步隐藏禁用动作。新增实例只读策略，可单独授权详情和历史。
- 文件守卫支持引用防删、物理回收保护和下载三态授权。显式拒绝优先，全部弃权时保留原有角色与上传者权限检查。签名预览也可禁止匿名访问。
- 字典类型与字典项新增可空的 `IsSystem` 列，旧行按普通记录处理。内置记录禁止删除、停用和修改标识，两套前端同步限制操作。

### Fixed

- 工作流引擎复用调用方已有的 SqlSugar 事务，避免提前提交和回滚后误发通知。外层事务的提交后通知由调用方负责。
- Vue 模板在宿主未启用 Integration、重新生成 OpenAPI 后仍可通过类型检查与构建。

[公开接口清单与升级示例](https://github.com/Tenon-Net/TenonAdmin/blob/main/docs/upgrades/0.8.5.md)

## 0.8.4 - 2026-12-14

### Changed

- 通知列表将可见性与未读条件交由数据库筛选，批量已读按游标分批写入，减少大批通知的查询与写入开销。
- 权限洞察改为在数据库中统计和分页，并仅查询当前页的角色关联，降低大用户量下的内存占用。

### Fixed

- 修复独立 Worker 在开发环境构建时的令牌签发器依赖验证失败，同时保留消费方预先注册的实现。
- 修复 Vue 与 React 任务日志详情在快速切换或关闭后被较早的请求结果覆盖的问题。
- 修正 Vue 机构与回收站接口的 `ApiId` 类型，保留超出 JavaScript 安全整数范围的标识符。

## 0.8.3 - 2026-12-10

修复临时角色有效期在多数据库方言下的亚秒精度漂移问题，并加固多库 CI 测试稳定性。

### Fixed

- 将临时角色授权到期时间（`SysUserRole.ExpiresAt`）经 `RoleExpiryHelper.NormalizeUtc` 统一向下取整到整秒 UTC（并规范 `InnerJoin<SysRole>` 布尔谓词为 `r.Enabled == true`），消除 MySQL `datetime(0)` 毫秒四舍五入进位、SQL Server `datetime` `1/300` 秒舍入与 PostgreSQL 微秒截断引起的读写偏差，防止非超管原样重提未改动期限的不可转授临时角色时误触 `41004 RoleNotDelegatable`。
- 修复 `TemporaryRoleGrantTests` 在慢库首次初始化时提前取墙钟基准导致的相对有效期竞态，补齐亚秒尾巴与原样重提回归用例，并将 `TemporaryRoleGrantTests` 纳入 `backend-ci` 的 SQL Server 推送/PR 验证子集。

## 0.8.2 - 2026-12-08

补齐对象存储、可观测性、飞书登录、群机器人告警与短信 5 个可选卫星包，增强 RBAC 权限视图与角色治理、敏感字段脱敏、多组织兼职、双端高频业务组件及 `tenon-app` 多卫星脚手架能力。

### Added

- **五个零内核第三方依赖的可选卫星包**（均在 `AddTenonAdmin()` 之前注册即生效，核心四包不引入额外运行时库）：
  - `TenonAdmin.Storage.S3`：纯 BCL `HttpClient` + AWS SigV4 实现 `IFileStorage` 与 `IS3FilePresigner`（分片上传、流式下载、预签名 URL），兼容 AWS S3、阿里云 OSS、腾讯云 COS、华为云 OBS、R2 与 MinIO。
  - `TenonAdmin.Observability.OpenTelemetry`：内核新增零依赖 `TenonDiagnostics`（采集 SqlSugar、定时任务、工作流与集成出站链路/指标，且不导出 SQL 原始文本），卫星包提供 `AddTenonAdminOpenTelemetry()` 一键接入 OTLP 与 ASP.NET Core / HttpClient / Runtime 观测。
  - `TenonAdmin.Auth.Feishu`：纯 BCL 飞书 OAuth2 授权码登录（`IExternalAuthProvider`），新增 `ConfigSeed`（`Id = 35`）与 Vue/React 双端飞书登录图标及品牌样式。
  - `TenonAdmin.Alerting.Webhook`：内核新增 `IAlertSink`（接管定时任务 `Panic` 告警，不依赖告警邮箱配置）与集成投递 `AlertSinkDeliveryBridge`；卫星包支持企业微信、钉钉（HMAC-SHA256 加签）与飞书（HMAC-SHA256 签名）群机器人 Webhook，并屏蔽敏感 URL 的 HTTP 日志与 OpenTelemetry 链路采集。
  - `TenonAdmin.Sms`：纯 BCL 实现 `ISmsSender`（阿里云 V3 `ACS3-HMAC-SHA256` 与腾讯云 V3 `TC3-HMAC-SHA256`），支持 `TryAdd` 替换并屏蔽凭据/手机号请求日志与链路采集。
- **权限治理与组织扩展**：
  - 新增权限视图查询服务、`PUT /api/v1/sys/role/menus/batch`（种子 `Id = 164`）与 Vue/React `/system/permission-insight` 页面，支持三模式反查、异常抽屉、快捷入口与角色权限对比矩阵。
  - 新增角色复制接口 `POST /api/v1/sys/role/{id}/copy`（种子 `Id = 166`）与临时角色有效期（`SysUserRole.ExpiresAt` 可空列，支持 TTL 截断与双端配置）。
  - 新增敏感字段脱敏契约 `ISensitiveFieldMasker` / `DefaultSensitiveFieldMasker`、审计明文查看接口 `GET /api/v1/sys/user/{id}/sensitive`（种子 `Id = 167`）与编辑防脱敏值覆盖保护，并配套双端 `CopyText` / `SensitiveText` 组件。
  - 新增用户多组织兼职关系表 `SysUserOrg`，同步并入 `DataScopeProvider` 数据范围、权限视图与工作流审批人解析。
- **菜单工具与双端业务组件**：
  - 新增事务型批量添加菜单接口 `POST /api/v1/sys/menu/batch-add`（种子 `Id = 165`），Vue/React 菜单管理支持未挂载前端路由批量导入与 `ISeedData<SysMenu>` 种子代码导出。
  - 双端新增 `ImageUpload`（零依赖 Canvas 裁剪、灯箱预览与拖拽排序）、`RichTextEditor` / `RichTextView`（离线 TipTap 3、签名上传与 DOMPurify 白名单清洗，纳入 CI Playwright E2E）以及离线懒加载省市区三级联动 `RegionCascader`（`@vant/area-data`）。
- **`dotnet new tenon-app` 模板增强**：新增 `--workflow`、`--excel`、`--redis`、`--s3`、`--mailkit`、`--otel`、`--alerting`、`--sms` 卫星包开关与 `--frontend vue|react`（`init-frontend.mjs`）引导脚本。

### Changed

- 权限视图反查改用轻量投影并收窄菜单关联查询，降低权限分析开销。
- Excel 导入提交强制 `[RequireReauth]` 二次认证，覆盖更新时保留未导入字段，消除 N+1 查询，并统一双端导入向导分页、加载锁与 `CellError` `msgKey` 本地化消费。
- 精简 `AGENTS.md`、项目技能与架构参考文档，同步更新双语文档站（`site/`）的卫星包、RBAC 治理、敏感脱敏、业务组件、菜单工具与中文更新日志引用。

### Fixed

- 加固 `TenonAdmin.Excel` 编解码器、模板结构校验与跨平台测试，并修正文档站导入导出示例的编译错误。
- 优化 Vue 与 React 权限视图及角色对比矩阵的交互细节并补齐 RBAC Playwright E2E 用例。

## 0.8.1 - 2026-12-03

完善定时任务日志保留策略、运行时安全校验、索引性能与监控交互，并补全双端多语言缺失键与一致性校验。

### Added

- 定时任务新增 `JobLogMode` 日志模式（`Always` / `SkipWhenIdle` / `FailureOnly`）与 `JobExecutionContext.MarkIdle()`：集成投递、工作流节点执行及 Outbox 等高频轮询任务默认启用 `SkipWhenIdle`，空轮询或仅失败记录模式在完成后自动清理临时运行记录，同时保留执行中 `SerialSkip` 与 `KillRequested` 语义；手动触发时仍保留日志。
- `sys_job_log` 新增 `(StartTime, RunStatus)`、`FireInstanceId` 与 `CreateTime` 索引，并提供 MySQL 在线 DDL 脚本 `scripts/sql/mysql/job-log-indexes.sql` 及升级文档 `docs/upgrades/job-log-indexes.md`。
- 定时任务节点模型新增 `IsOnline` 状态；Vue 与 React 两套前端的任务表单支持 `logMode` 选择并锁定内置任务负载字段，运行日志清理默认 30 天且支持按当前任务筛选，执行详情支持点击切换重试尝试记录，任务监控展示节点在线/离线状态。

### Changed

- 定时任务 14 天趋势统计改用单条 SQL `SUM(CASE WHEN ...)` 聚合查询，不再全量加载日志到内存；任务启停用改用按列更新，避免覆盖运行计数与配置。
- 定时任务多实例节点标识改由已分配的 Snowflake `WorkerId` 解析，避免同机多进程自动认领时节点名冲突；`ListHandlers()` 排除内置 `HttpAdminJob` 与 `SqlAdminJob`（同时保留编译型处理器校验）。

### Fixed

- 定时任务新增 `KillPollSeconds <= 0` 配置校验与 `BlockedCidrs` 空值保护，超时取消令牌接入 `TimeProvider` 并在重试等待前检查节点下线状态，回收站恢复任务纳入数据库事务。
- 修复 React 端 `Panic` 状态任务开关恢复、立即执行刷新与表单状态同步问题，允许配置页保留天数/超时等参数输入 `0`；补全 Vue 与 React 前端缺失的多语言键，同步 `<html lang>`，加固 `withExt` 与错误码/多语言一致性校验。

## 0.8.0 - 2026-12-02

补齐邮件发送能力（多收件人、附件、内网匿名中继与可选 MailKit 隐式 TLS），加固开放接口与投递调度，并完善两套前端的工作流和集成管理体验。

### Added

- 新增可选包 `TenonAdmin.Email.MailKit`：在 `AddTenonAdmin()` 之前调用 `AddTenonAdminMailKit()` 即可换用基于 MailKit 的发信器，配置沿用 `TenonAdmin:Email`，并支持 `SecurityMode=SslOnConnect`（465 端口隐式 TLS）。默认内置发信器保持不变，遇到 `SslOnConnect` 会抛出带安装指引的 `NotSupportedException`。
- 扩展邮件消息模型与发信接口：新增 `EmailMessage`、`EmailAttachment` 及 `IEmailSender.SendAsync(EmailMessage, CancellationToken)`，支持多收件人、抄送、密送、回复地址、附件以及 HTML 与纯文本双视图。发送前自动清理空白并跨列表忽略大小写去重，无有效主送人时抛 `ArgumentException`。原有单收件人 `SendAsync(to, subject, htmlBody)` 签名保持不变，已有自定义发信器无需修改。
- `TenonAdmin:Email` 新增 `FromName`（发件人显示名）、`TimeoutMs`（默认 15000ms，超时抛 `TimeoutException`）和 `SecurityMode`（`Auto` / `None` / `StartTls`，默认 `Auto` 沿用原 `EnableSsl` 语义）；`User` 为空时跳过 SMTP 认证，可直接对接内网匿名中继。`LoggingEmailSender` 同步输出完整收件人列表与附件明细，方便在无 SMTP 环境下核对发信内容。
- 开放接口目录新增 `GET /api/v1/integration/catalog/meta`；投递管理支持按 `KeyId`、结果码、记录 ID 和多个状态筛选，并返回撤销人与处理人姓名。
- Vue、React 两套前端的集成管理页补齐多项交互：一次性密钥弹窗在未复制前防误关，非 HTTPS 环境下提供剪贴板回退；支持动态 OpenAPI 文档版本、默认限流提示、仅清理过期授权、从关联页跳转投递记录、按多个异常状态筛选投递以及查看 JSON 报文预览。
- 两套前端的工作流设计器支持字段与选项补全、图标选择、版本历史、删除确认和未保存离开提醒；发起页增加分组快捷入口，待办支持筛选与标为已读；监控干预携带幂等请求号，并支持重放出站死信。

### Changed

- 开放接口 `/api/open` 认证生效时不再叠加内核全局 IP 限流；不存在的 `KeyId` 按来源 IP 限流防探测；授权校验提前到演示模式之前，被拦截的请求同样写入 `X-Trace-Id` 和入站日志，401 响应记录应用编码。
- 禁止在 `api/open/` 下注册 Minimal API；超出应用绑定组织范围的写入返回 `49004`（HTTP 403）。
- 出站地址防护新增拦截 NAT64、6to4、Teredo、SIIT 及保留网段；投递调度改按适配器轮询取批，并通过 `Delivery.MaxConcurrency` 限制同批并发，发送耗时超过租约安全窗口时按「结果未知」处理。
- 工作流任务、抄送和监控查询改用 SQL `JOIN` 与 `EXISTS`，不再在内存中拼接大批 ID 的 `IN` 列表；任务列表返回当前节点摘要，抄送已读改按本地时间批量更新。
- 文档站改版中英文首页与导航结构，并同步更新集成、部署与安全配置说明。

### Fixed

- `TenonAdmin.SqlSugar` 直接引用 `MySqlConnector 2.6.2`，覆盖 `SqlSugarCore` 传递带入的 `2.2.5`，消除下游构建时的 NU1902 警告（GHSA-473q-m89c-ghf8，2.6.1 起修补）。
- 修复工作流「退回待重提」状态被误判为「无审批人阻塞」的问题，该状态下禁止跳过或强制转办；停在空闲态的 Webhook 与 AI 决策节点现支持管理员干预恢复。
- 修复出站建连前超时与认证超时被记为「结果未知」的问题，现归类为「未发出」。
- 修复到期时刻相同的投递在 SQL Server 下排序不稳定、导致公平调度可能漏掉最早记录的问题，现按 ID 先入先出；已失败的投递不再允许被回调改回成功。

## 0.7.3 - 2026-10-23

### Added

- 两套前端新增简约品牌登录页和概览登录页，保留原有认证流程，并支持主题、语言及窄屏布局。

### Changed

- 拆分 Vue、React 工作流配置与任务操作组件，集中处理流程状态展示，便于扩展和维护。
- 优化两套前端的图标加载，首屏直接使用常用离线图标，完整图标集按需加载。

### Fixed

- 用户详情、更新、删除、重置密码和启停用等按 ID 操作均校验用户当前机构的数据范围；批量删除先完成范围校验再执行。
- 数据库就绪日志不再输出连接字符串，避免敏感配置进入日志。
- Vue 请求遇到格式错误的 CSRF Cookie 时仍能完成请求处理。
- 修复工作流表单提示标题不受支持，以及登录预览残留和无效占位路由问题。

## 0.7.2 - 2026-10-22

### Added

- 工作流实例详情展示实际参与人、当前与历史审批轮次、会签进度，以及转办、委托、加减签和自动处理记录；Vue、React 两套模板同步接入。
- 新增工作流参与人查询和管理员干预接口，支持强制转办、终止实例与跳过节点，保留权限校验和操作日志。

### Changed

- MVC API 与 SignalR 对 JavaScript 安全整数范围内的 `long` 保持数字输出，超出范围使用十进制字符串；OpenAPI 和 Vue、React 的 ID 类型同步支持 `number | string`。
- 两套前端统一页面、面板、标签页与登录页动效，提供标准、轻量和关闭三档设置，并尊重系统减少动态效果的偏好。
- Vue 模板采用 `vuejs-ai/skills` 开发规范，拆分登录能力、导入预览与工作流任务操作职责，统一适用的响应式、模板引用和双向绑定写法。

### Fixed

- 将 Oracle 驱动已有的 `System.Security.Cryptography.Pkcs` 传递依赖最低版本提升到 `8.0.2`，修复两项拒绝服务漏洞；安全版本约束随 `TenonAdmin.SqlSugar` NuGet 包传递给消费方。
- 修复 WorkerId 仅在宿主后台服务运行时才受租约保护的问题。默认发号器与分配结果共同持有数据库租约生命周期，未确认、丢失、过期或已释放的租约会阻止继续发号；完善 SQLite 建表锁冲突、MySQL 死锁、重复键分类、取消和接管处理。
- 为 `sys_job_log` 补充 `(JobId, EndTime)` 与 `(EndTime, StartTime)` 复合索引，减少串行任务检查和失联执行回收对历史日志的扫描；保留原有日志查询索引和调度语义。
- 加强工作流定义发布、发起、审批写入、办理人、必填意见、表单权限和历史快照校验，拒绝空条件组及无效办理人配置；修复 SQL Server 中文参与人排除条件。
- 修复工作流大整数 ID 在表单、路由、监控和 outbox 重放中的精度丢失，完善阻断、部分阻断和退回发起人状态展示，两套模板的待办列表随工作流实时通知刷新。
- 修复 Vue 角色授权、设计器加载及保存发布、远程选择器的请求竞态；初始化服务暂时失败时保留有效会话，支持重试恢复原深链。
- 修复 Vue 导入重新校验覆盖正在编辑的内容、监控轮询重叠、验证码与短信倒计时清理、缓存页弹窗生命周期，以及关闭最后一个深链标签页后的导航问题。

### Upgrade notes

- 自有客户端必须同时接受数字和十进制字符串形式的 ID，避免对字符串 ID 使用 `Number()`、`parseInt()` 等可能丢失精度的转换；升级后端时同步更新所用前端模板。默认雪花号仍在 JavaScript 安全整数范围内，历史导入或自定义发号器生成的大整数也按新契约处理。
- 使用 CodeFirst 的环境会补齐任务日志索引；生产环境需同时允许 CodeFirst 和生产结构同步。由 DBA 管理的 MySQL 数据库可执行 [定向升级脚本](https://github.com/Tenon-Net/TenonAdmin/blob/main/scripts/sql/mysql/job-log-indexes.sql)，步骤和已有索引处理见 [索引升级说明](https://github.com/Tenon-Net/TenonAdmin/blob/main/docs/upgrades/job-log-indexes.md)。
- 使用默认发号器的部署需保证 WorkerId 数据库租约能够持续续租；升级前检查数据库访问和 `sys_worker_lease` 权限。旧版已发布工作流快照也会在发起时按当前规则校验，应先修正无效办理人等配置并重新发布。

## 0.7.1 - 2026-09-30

### Fixed

- 修复普通管理员已获工作流菜单授权后，定义详情、版本历史、删除及 outbox 重放仍因路由约束权限码漂移而返回 403 的问题；同步 Vue/React 按钮权限，升级结构种子并隔离旧权限缓存，保留已有角色授权。升级步骤与验证记录见 [修复记录](https://github.com/Tenon-Net/TenonAdmin/blob/v0.7.1/docs/workflow-permission-fix-0.7.0.md)。
- 修复多副本 Docker smoke 加载 Compose 文件的方式。

升级到 0.7.1 前须先停止所有旧版副本，避免旧版将结构种子回刷；启用种子时自动更新已有菜单并保留角色授权。关闭种子的部署须按修复记录更新四条菜单权限码，并同步所用前端模板。

### Changed

- README 使用当前品牌标识。

## 0.7.0 - 2026-09-30

### Added

- Added the optional `TenonAdmin.Integration` package for third-party integration: integration apps with API keys that can be issued, rotated with an overlap window, expired and revoked; default-deny open API endpoints with declared data scopes, per-app rate limits, a separate OpenAPI document and inbound call records; outbound calls to configured targets with address checks, per-call credentials and no automatic retries; and reliable delivery enqueued in the business transaction, dispatched under leases, recovered according to the partner's deduplication and query capabilities, with reconciliation, alerts and audited manual actions. The Vue and React templates both include the management pages.
- Added `dotnet new tenon-app --integration`, the `IntegrationSample` consumer sample with the `IntegrationMockPartner` local third party, the `wire-integration` skill, and the third-party integration guide.
- Added `ISkipOperationLogMetadata` so endpoints can opt out of user operation logs; open API endpoints use it to record inbound calls instead.
- Added a workflow engine and Vue/React interfaces for design, organization-leader and branched approvals, delegation, timeouts, CC, monitoring, and history.
- Added idempotent workflow commands and replay, operation receipts, extensible node handlers, leased execution and retry history, an outbox, and Webhook nodes.
- Added shadow-only AI decision nodes and an OpenAI-compatible provider; decisions are evaluated and audited but never approve automatically. Added expense-decision evaluation and sample-collection tools.

### Changed

- Rebuilt the bilingual documentation around practical learning paths, with separate Vue and React first-page tutorials, system integration guidance, and real application screenshots.
- Adopted the Tenon-Brand blue artwork across both frontends, the documentation site, and NuGet package icons.
- Upgraded both frontend templates to Vite 8 and refreshed their dependencies. Use Node.js 22.12 or later for development and builds.

### Fixed

- Hardened workflow approval concurrency, participant isolation, stale Webhook results, and MySQL outbox replay; an unset outbox transport now fails explicitly.
- Fixed job-capacity reservation, unique WorkerId allocation and dead-process lease recovery, session revocation and cache atomicity, Markdown rendering, and asynchronous frontend interactions.
- Fixed the Vue workflow monitor build error caused by an unused table reference, stabilized job cancellation and slow SQL logging tests, and allowed Playwright workers to borrow their run port leases.

## 0.7.0-preview.1 - 2026-09-27

### Added

- Added a workflow engine and Vue/React interfaces for design, organization-leader and branched approvals, delegation, timeouts, CC, monitoring, and history.
- Added idempotent workflow commands and replay, operation receipts, extensible node handlers, leased execution and retry history, an outbox, and Webhook nodes.
- Added shadow-only AI decision nodes and an OpenAI-compatible provider; decisions are evaluated and audited but never approve automatically. Added expense-decision evaluation and sample-collection tools.

### Fixed

- Hardened workflow approval concurrency, participant isolation, stale Webhook results, and MySQL outbox replay; an unset outbox transport now fails explicitly.
- Fixed job-capacity reservation, unique WorkerId allocation and dead-process lease recovery, session revocation and cache atomicity, Markdown rendering, and asynchronous frontend interactions.

## 0.6.0 - 2026-08-12

A 36-finding QA sweep of the kernel, closed in five batches. Most of it is authorization boundaries: the data-scope guarantee that only ever covered business `DataEntity` tables now also covers user, org and file management, and the role system grew an explicit delegation boundary so a non-superadmin holding the role menu can no longer mint themselves a privileged role.

**Four changes alter behaviour that existing installs depend on.** Read *Changed* before upgrading — one of them stops the app from starting.

### Changed

- **`AdditionalDatabases[].DbType` is now required.** It used to default to `"Sqlite"`, so copying a MySQL connection string into a secondary connection and forgetting the type produced a dialect mismatch that only surfaced on the first query. Startup validation now rejects an empty value. **An install that omits `DbType` will fail to start until the type is filled in** (QA29).
- **The user import template addresses references by code, not display name.** `OrgCode` / `PositionCode` / `RoleCodes` / `DirectorAccount` replace the old name columns; an unresolvable value is now a cell error (`ImportCellRefNotFound`) instead of silently binding to whichever duplicate name sorted first. Overwrite also checks that the *target user's current org* is inside the caller's scope, and role grants run through the same delegation policy as the UI. **Templates downloaded from an older version no longer parse** — re-download from the template endpoint (QA19).
- **Assigning a role now requires that role to be marked delegatable.** `SysRole.IsDelegatable` plus `IRoleGrantPolicy` split the role *definition* surface from the role *granting* surface: defining, renaming, deleting a role and configuring its menus or data scope are superadmin-only, and a non-superadmin may only grant roles explicitly marked delegatable, and only to users inside their own data scope. The column is nullable and `NULL` counts as *not* delegatable, so **every role that exists today becomes non-delegatable on upgrade** — a superadmin has to tick the box for any role that non-superadmin administrators are expected to hand out (QA09, QA36).
- **User and org management honour the caller's data scope.** The user list and add/update paths filter by `OrgId ∈ scope`, and the org tree returns in-scope orgs plus their ancestors so the tree still has a root to render from. Positions stay global, being a company-level vocabulary rather than an org asset. **A non-superadmin who could previously see every account now sees only their own scope** (QA08).

### Removed

- The anonymous `POST /api/v1/auth/mfa/challenge/verify` endpoint. Neither template ever called it; TOTP login goes through `POST /api/v1/auth/login/totp`. It could burn an in-flight MFA challenge and disclosed a `userId` on an unauthenticated surface, so it is gone rather than fixed (QA03).

### Fixed

Authorization and disclosure:

- File management is owner-only for non-superadmin: the list filters by uploader, download and delete validate ownership, batch delete checks every target before touching anything, and a cross-owner reference answers `FileNotFound` so the endpoint doesn't confirm whether the file exists. The check applies to *authenticated* callers only — anonymous signed `/view` links are a capability URL guarded by their signature, and have nothing to filter by (QA15).
- `[ActiveSession]` endpoints now resolve and write the data scope, the same way `[RolePermission]` does. Previously the scope context was simply unset on those routes, and an unset context reads as *unrestricted* — so a consumer querying a `DataEntity` from a login-only endpoint saw every org (QA07).
- Self-service password change revokes the account's other sessions, keeping the current one (QA04).
- Marking a notice read checks that the notice is visible to the caller, instead of accepting any id (QA24).
- The SignalR hub validates the session id at connection time and aborts without joining any group, so a force-logged-out client with an unexpired JWT stops receiving pushes rather than staying connected until the token expires (QA25).
- Avatar URLs are validated as local signed file links through the new `IAvatarUrlValidator`; the field previously accepted any string and rendered it into an `img src` (QA25).
- Passwordless SMS login returns one error code whether the phone belongs to an enabled account or not. The wrong-code and expired-code paths were distinguishable, which turned the login step into a phone-number oracle even though code *sending* was already enumeration-safe. Password login's SMS challenge keeps its remaining-attempts feedback, the caller's identity being established there already (QA06).
- MFA bind and recovery reuse the cached dummy hash for unknown accounts, matching the login path, so response time no longer separates "no such account" from "wrong secret" (QA05).
- A disabled role no longer contributes to the portal's module and menu tree. Permission codes already excluded it, so the sidebar offered entries whose endpoints answered 403 (QA11).
- Import row limits apply to the JSON `validate` and `commit` entry points and to the error-report endpoint, not just to the streaming preview that well-behaved clients happen to go through first (QA17).
- Overwrite import with a blank role column keeps the target's existing roles instead of clearing them; an optional column means "don't change", not "set to empty" (QA18).
- Export cells starting with `=`, `+`, `-` or `@` are escaped in the writer, covering every export path at once (QA19).

Data integrity and operations:

- Seed dictionaries, dictionary items and config keys are protected from deletion (`Id < 1000` marks kernel seed data). Deleting the gender dictionary used to be one click, and it silently emptied user-form dropdowns; deleting a `sys.security.*` key silently fell back to `Options` defaults while the config centre still looked authoritative. **Consumer seeds must therefore use `Id >= 1000`** — now written down in `skills/create-entity.md` (QA13).
- Dictionary item values are unique per type (QA13).
- The dictionary lookup used by every form dropdown is `[ActiveSession]` rather than a permission-coded route. It is a cross-module hot path, and granting it per-menu meant every new module that used a dictionary had to remember to re-grant it. Write operations stay permission-coded (QA12).
- A disabled dictionary type returns no items, instead of continuing to serve its enabled entries (QA14).
- Deleting an org or position is refused while active users reference it, and users can no longer delete or disable themselves. A batch containing a superadmin reports `SuperAdminProtected` ahead of the self-deletion guard, the more specific answer of the two (QA10).
- A job's panic alert sends its in-app notice and its e-mail independently. They shared one `try`, so once QA25 started validating notice recipients, a rejected notice target also swallowed the e-mail — the channel most likely to actually reach someone at 3am.
- Soft-deleting a user or role preserves its associations, so restoring from the recycle bin restores the permissions too; the associations are cleaned on permanent deletion instead (QA23).
- With the SQL job gate closed, existing SQL jobs can still have their schedule and name edited — only payload changes are refused. System jobs now lock `HandlerKind`, `HandlerName`, `Props` and `Name` while leaving trigger and run configuration editable (QA20, QA21).
- Snowflake `WorkerId` collisions fail fast. A new `SysWorkerLease` table backs `WorkerIdLeaseGuard`, which claims the id at startup, renews it, and releases it on shutdown; a second instance configured with the same id refuses to start with a readable error instead of silently minting colliding ids (QA27).
- `AddTenonAdminWorker` scans the Services assembly for entities, matching the HTTP composition root. A Worker deployment with CodeFirst enabled used to create only the SqlSugar-layer table and then fail on every query against a missing kernel table (QA28).
- `WorkerIdLeaseGuard.StopAsync` no longer lets a logging failure escape. Lease release is best-effort, but the warning it logged on failure could itself throw during shutdown once the logging providers were disposed, and `Host.StopAsync` then aggregated it into whichever test was disposing its host.

Frontend, both templates:

- The recycle bin has a `job` tab; the backend supported restoring soft-deleted jobs but the UI listed no way to reach them (QA22).
- `LoginOutput` carries `isSuperAdmin`, and the stores fall back to it when the profile request fails. A superadmin usually holds no explicit permission codes, so a failed profile call used to hide every write button until a refresh (QA31).
- The `v-auth` directive is reactive. It removed the element once on mount, so a permission refresh could neither restore a hidden button nor hide a newly-revoked one until the route remounted — the React `<Can>` component already re-rendered (QA32, QA35).
- Login skin names come from i18n keys rather than hardcoded Chinese (QA32, QA34).
- `vite preview` pins its port in both templates, matching the dev server. Without `strictPort` it silently moves to the next free port, and the docs and scripts that name a fixed port then open a different application (QA30, QA33).

### Added

- `job` gets its own structured tab in the config centre of both templates, instead of appearing among free-form "other" keys where its retention setting could be deleted like a custom row (QA13).
- `ReplaceabilityTests` covers a core service registered *before* `AddTenonAdmin()`. The suite mostly used post-registration `Replace`, which stays green even if a `TryAdd` regresses to a plain `Add` — the guarantee the suite exists to protect (QA29).
- `FileOwnerTests` runs. All four tests covering the QA15 owner isolation fix shipped as `[Fact(Skip = ...)]`, leaving a P1 control with no executing coverage; the fixtures were rebuilt and the suite now runs 694 tests with nothing skipped.

## 0.5.4 - 2026-08-06

### Fixed

- **CodeFirst column upgrades on tables that already have data** (#31). `SysUser.ForceTotp`/`TotpEnabled` and `SysSession.AbsoluteExpiresAt` are now nullable database columns — SQL Server rejects `ADD`ing a `NOT NULL` column without a `DEFAULT` to a non-empty table, so upgrading a live kernel install used to fail on this dialect. Existing rows read back as `NULL`; the read path treats that as the pre-upgrade default (MFA flags `false`, absolute expiry falling back to `ExpiresAt`) without changing the CLR type of the already-published public properties. Covered by a new regression test, `CodeFirstNullableUpgradeTests` (drops the columns from a seeded table, then asserts CodeFirst re-adds them and old rows still read correctly), now also run in the SqlServer dialect-sensitive CI subset.
- Documented the underlying rule for anyone adding columns to an already-shipped entity: `docs/coding-standards.md` §1.3, a new "已有表加列" section in `skills/create-entity.md`, and a tip box in the [deployment guide](https://tenon.52moyu.net/guide/deployment/) explaining why evolved columns must be nullable.

## 0.5.3 - 2026-08-03

Two consumer-facing surfaces land on the same patch: **same-process secondary databases** (SqlSugar multi-ConfigId) and **branded external login** (GitHub / personal WeChat packages + dual-template UI, with pending-link hardening).

### Added

- **Same-process additional databases (multi-ConfigId)** (#28). Configure `TenonAdmin:AdditionalDatabases` with a unique `ConfigId` (reserved name `TenonAdmin` is the main DB). Access secondaries with `db.AsTenant().GetConnection(configId)`; `IRepository<T>` and CodeFirst/seed still hit main only. Soft-delete, data-scope, and audit AOP are **off by default** on secondaries and opt-in per connection (`ApplySoftDeleteFilter` / `ApplyDataScopeFilter` / `ApplyAuditAop`). Site guide: [Configure Multiple Databases](https://tenon.52moyu.net/zh/guide/multi-database).
- **Optional satellite packages `TenonAdmin.Auth.GitHub` and `TenonAdmin.Auth.WeChat`.** Same shape as WeCom/DingTalk: install the package, call `AddTenonAdminGitHubAuth` / `AddTenonAdminWeChatAuth` before `AddTenonAdmin()`. GitHub uses OAuth App with fixed code `github` and scope `read:user`; personal WeChat uses website-app `qrconnect` with code `wechat` and Subject = `unionid` only (no openid fallback — empty unionid fails the exchange).
- **Branded external-login UI on both templates** (login strip + personal bindings, zero-shared). Known provider codes map to local SVG brand icons; system config gains a third-party login tab driven by `GET /api/v1/auth/external/providers/all` for enable/display toggles. Frontend brand map also reserves icons for codes without a kernel package yet (e.g. gitee/qq placeholders).
- **Pending-link claim for unbound SSO.** When an external identity is resolved but not bound, the callback issues a short-lived pending-link plus a browser-only binder cookie (`tn_oauth_pending`); after password/SMS login the client calls `POST /api/v1/auth/external/pending-link/claim`. Claim requires the same browser (binder match); wrong binder does not burn the ticket. Covered by integration tests and ADR 0007 / `docs/external-login-brand/`.

### Fixed

- **WeCom / DingTalk providers** use `IHttpClientFactory` and clearer exchange error mapping (aligned with the new GitHub/WeChat packages).
- **MultiConfigIdTests on non-SQLite CI legs**: dual-connection fixtures now force the active `TestDb` dialect onto secondary `AdminDatabaseConnectionOptions` (default `DbType` is Sqlite and was pairing with MySQL/Postgres connection strings).

### Changed

- OpenAPI schemas on `web/` and `web-react/` regenerated for external-auth providers/all and pending-link/claim; temporary path casts in the API clients dropped.
- Construction-only external-login review artifacts removed; keep decisions, ledger, and QA checklist under `docs/external-login-brand/`.

## 0.5.2 - 2026-07-31

Optional application security lands as **independent, off-by-default switches** — not a full MLPS Level-3 profile. Also fixes SQL Server long-text mapping that broke Chinese error text in the job scheduler suite.

### Added

- **Optional TOTP (authenticator) second factor**, off by default. Runtime master switch `sys.security.totp.enabled` (config center, same style as captcha) plus deploy floor `Security:Totp:*`. Self-service bind (`POST /api/v1/auth/mfa/bind/start|complete`) with one-time recovery codes; admin force-TOTP and clear MFA; login signals `40018` / `40020` and recovery path. Both Vue and React templates: Account Security page, bind UI with QR, login Modal for forced unbound users (no permanent login-page bind link), re-auth modal for sensitive writes.
- **Optional Cookie + CSRF session mode** (`Security:Session:CookieMode`, default false). HttpOnly refresh cookie, double-submit CSRF (`tenon_csrf` / `X-Tenon-CSRF`), dual-template silent refresh. Configurable idle / absolute session caps when you want them.
- **Narrow secret protection** for TOTP seeds (`IDataProtectionKeyProvider` / `ISecretProtector`) and diagnostic security baseline precheck API (not a certification report).
- Product direction documented as **general admin kernel + optional security** (ADR 0006); full Level3 multi-phase roadmap retired. Site page [Auth & Security](https://tenon.52moyu.net/zh/backend/auth-security) covers TOTP and CookieMode.

### Fixed

- **SQL Server long-text columns map to Unicode `nvarchar(max)`** via SqlSugar `CodeFirst_BigString` (#26). Bare `text` was non-Unicode and corrupted Chinese `ErrorText` from job orphan reaping on the full SqlServer suite (#25). Affects job / op-log / notice / exception-log large string columns.
- **React offline menu icons** load after the lazy icon pack finishes (`AppIcon` re-render + test mock hoist), so sidebar icons no longer stay blank until a folder is expanded.
- **User-admin UX polish**: wider edit form, operations column order (edit / delete / more), force-TOTP and clear-MFA copy; personal-security admin hints gated by permission.

### Changed

- Removed product paths for MFA bind invites, InitGrant, emergency reset, and idle-account auto-disable heavy plays. Historical `Profile=Level3` is transition-only; new deploys should use the independent keys above.
- README / `CONTEXT.md` terminology updated for optional security; agent config notes under `docs/agents/security-optional-config.md`.

### Removed

- Construction-only agent docs for the retired Level3 phase-1 program (review/closeout prompts). Keep ADR 0006 and the optional-security config / UI checklist for maintainers.

## 0.5.1 - 2026-07-28

A patch for the scheduled-jobs surface that shipped in 0.5.0: an unset snowflake `WorkerId` no longer crashes every scheduler tick, and job PUT on PostgreSQL no longer returns a broken body.

### Fixed

- **Scheduler node heartbeat no longer throws when `TenonAdmin:Id:WorkerId` is unset** (#24). SqlSugar evaluates expression-tree members when building `SetColumns`; the previous `idOptions.WorkerId ?? 0` ran against a null options object and flooded the tick loop with exceptions. Locals (`workerId`, `pid`, `hostName`, `startTime`) are hoisted before the expression so the tree only sees constants and locals.
- **Job update (PUT) on PostgreSQL no longer returns a non-JSON body.** `JobService.UpdateAsync` switched to the same `Updateable(entity).IgnoreColumns(...)` pattern used elsewhere (Dict/User), and the nullable `NextRunTime` CAS is split into two branches so a ternary does not land in the expression tree.
- **Multi-replica smoke is less flaky after failover.** Caddy upstreams gain health checks and `lb_try_duration`; the multi-smoke script polls until the 5s job has three runs instead of a fixed 25s wait. Both frontend OpenAPI clients pick up the missing `nodeInstanceId` field that had drifted from the contract.

### Changed

- Runtime architecture diagrams and README previews refreshed for in-kernel jobs, optional WorkerHost, and the SignalR hub path.
- Documented the MLPS assessment boundary (ADR-0005) and matching domain terms in `CONTEXT.md`.

## 0.5.0 - 2026-07-29

A feature release: **scheduled jobs land in the kernel**, with no new dependency and no extra process by default. Both frontend templates ship the management UI; an optional Worker host keeps jobs running when the API is down.

### Added

- **Scheduled jobs, in the kernel, with no new dependency.** Write an `IAdminJob`, register it with one `TryAddEnumerable` line, and the admin UI can drive it on a cron — no package to install, nothing to configure, no extra process. Also ships two payload kinds that need no code at all: HTTP (behind an SSRF fence) and SQL (off by default; enabling it admits that job-edit rights are DBA rights). The cron engine is self-written, six fields with seconds first and the full `* , - / ? L W #` syntax; behaviour was checked against Furion's TimeCrontab with live probes on both sides, and the deliberate divergences are recorded in `docs/scheduling-ledger.md` §4.1.
  - "Jobs must not stop when the backend stops" resolves into three shapes, none of which need a code change: the schedule survives a restart (misfire policy decides whether a missed occurrence is caught up), two API replicas elect a leader through a database lease so one dying doesn't stop the schedule, and an optional `samples/WorkerHost` (three-line `Program.cs`, `AddTenonAdminWorker`) keeps jobs running with the API down.
  - **Double firing is prevented by a claim, not by the lease.** Every fire compare-and-sets the row's `NextRunTime`; an old leader waking from a GC pause finds the slot already advanced and gets nothing. The lease only decides who scans, which is also why the dual-replica smoke test can't prove the claim — with one scanner there's nothing to race. That test kills the leader to prove takeover; the claim itself is covered by `JobClaimTests`.
  - Built-in log-cleanup dogfood job, 13 HTTP endpoints under `/api/v1/sys/job`, ErrorCode `47xxx`, and a top-level **任务调度** menu with jobs / run log / monitor pages on both templates (plus a CronEditor with live preview). `GET /handlers` returns `{ handlers, sqlEnabled }` so the form can disable SQL when the gate is off; run-log paging accepts `FireInstanceId` so the retry drawer does not silently miss siblings.
  - Consumer guide: [Scheduled Jobs](https://tenon.52moyu.net/zh/guide/scheduled-jobs) and `skills/create-job.md`. Execution ledger: `docs/scheduling-ledger.md`; design decision: `docs/adr/0004-scheduling-in-kernel-self-built.md`.

### Fixed

- **Operation-log masking now covers header-shaped fields.** Masking matches on field names (`password`, `token`, …), and a scheduled HTTP job carries its whole header set in one `headers` value — a bearer token therefore landed in `sys_op_log.ParamJson` in plain text. `header`, `authorization`, `apikey` and `cookie` joined the keyword list.
- **Same-name node restarts no longer leave SerialSkip jobs stuck forever.** Orphan running rows were reaped only when the node name's heartbeat went stale; a restart that reuses the same `NodeName` refreshes the heartbeat and leaves the previous process's open run looking alive, so every later tick is skipped. Nodes and run logs now carry a process `InstanceId`; reaping keys on name + instance. Concurrent capacity / local serial checks also enter the fire path under one gate (`TryFireAndTrack`) instead of check-then-act outside it; the local busy slot is released in the fire task's `finally` so an `await FireAndTrack` that finishes cannot still look busy to the next call. API and Worker hosts share the same `AdminJobsOptions` validation so a Worker cannot start with a silently broken SSRF CIDR list.
- **Vue job UI walkthrough fixes:** the monitor trend legend no longer covers the x-axis dates, and the create form defaults cron to `0 0 0 * * ?` so the editor no longer looks filled while the model is empty.
- **React table toolbars put primary actions on the left**, matching the Vue template (`headerTitle` for add / batch-delete; pro settings stay on the right).

### Changed

- **Job create/edit forms are denser on both templates:** collapsible basic / trigger / handler / advanced sections, two-column advanced rows, and React CronEditor preview styling aligned with Vue.

## 0.4.0 - 2026-07-26

A feature release: xlsx import/export lands as an optional package, and both frontend templates ship the wizard that drives it. Nothing in the core four packages changed shape — install nothing and the kernel behaves exactly as it did in 0.3.3.

### Added

- **`TenonAdmin.Excel` optional satellite package** for xlsx import/export: MiniExcel (read/write) + DocumentFormat.OpenXml (template dropdowns only). Core defines the contracts (`IImportProfile` / `IExportProfile` / `IImportRunner` / codec trio); the satellite supplies codecs. Install the package and call `AddTenonAdminExcel()` **before** `AddTenonAdmin()` — without it every codec call fails loud with `46001`. Kernel demos: user import (dict + name-based FK + org scope) and user / op-log export; both frontend templates ship an import wizard + export column picker (zero-shared). Consumer guide: `skills/wire-import-export.md` and site page [Wire Import/Export](https://tenon.52moyu.net/zh/guide/import-export). Execution ledger: `docs/excel-ledger.md`.

### Fixed

- **The duplicate-key lookup is batched under the database parameter limit.** A profile resolves existing rows with `keys.Contains(...)`, which compiles to one SQL parameter per business key — SQL Server caps a statement at 2100 parameters and older SQLite at 999, while `MaxImportRows` defaults to 5000. The default configuration therefore invited an import that threw somewhere past two thousand rows. `IImportRunner` now chunks the lookup at 500 keys and merges the results, so a profile copied from the consumer guide inherits the fix instead of the bug. No test caught this: the row-limit test lowers the cap to 2 and sends 3 rows, and no test ever sent thousands.
- **The import preview no longer presents "already exists" as an error.** Re-running the wizard against a database that already held the batch reported every row as broken and painted the business-key cells red — under the Overwrite strategy, a screen of red hid the fact that every row was about to update normally. `ImportRunner.CommitAsync` already draws this line (`46010` is excluded from the hard errors and routed by `DuplicateStrategy`); only the preview failed to mirror it. Each template gained its own `utils/importDup.ts` (duplicated on purpose — the two templates are zero-shared).
- **The user import's enabled-status column now offers a dropdown** instead of a free-text box. The kernel already seeded a reusable two-state `common_status` dict that nothing consumed, while the import column carried no `DictTypeCode`. Attaching the existing dict delivers the template dropdown, the wizard's `DictSelect`, and label→value translation at once — no contract, codec, or frontend change.
- **The wizard's dict dropdown no longer clips its options.** The preview grid's columns are narrow, so a popup sized to its trigger rendered the options as truncated stubs (measured: a 66px trigger in the Vue template). Both templates decouple popup width from trigger width in the wizard only.

### Changed

- **Each frontend template now has one tested blob-download helper** (`utils/download.ts`) instead of the same nine lines inlined in the wizard, the user page, and the op-log page. Both ways of getting them wrong are silent under typecheck, lint, and build: skip `revokeObjectURL` and the object URL leaks; skip the download name and the file lands as a uuid.
- **The Vue template derives its primary-color ramp in one place** (`theme/mix.ts`). The Naive theme overrides and the CSS-variable writer each hand-rolled the same mixing numbers, so changing one and forgetting the other desynchronized raw CSS from Naive components with nothing failing anywhere. The React template keeps its own copy, as the self-contained templates require.
- **The template smoke test scaffolds with a hyphenated project name** and statically asserts the generated `Dockerfile` names no sanitized-name literal. The 0.3.3 bug shipped past this job precisely because it scaffolded as `Probe`, a name with nothing for `dotnet new` to sanitize.
- Documentation: a site page and consumer skill for wiring import/export onto your own entity, runtime i18n architecture diagrams in the READMEs, and `TenonAdmin.Excel` added to the package overview (the architecture and structure pages still counted eight packages and omitted it).

## 0.3.3 - 2026-07-25

A patch release for the consumer's very first `docker build`: a project generated with a hyphenated name now actually builds. Found by the `tenon-example` reference application while deploying it to production.

### Fixed

- **A generated `tenon-app`'s `Dockerfile` now builds regardless of the project name.** `dotnet new tenon-app --output <hyphenated-name>` (e.g. `tenon-example`) sanitizes hyphens to underscores when substituting the project name into file *content*, but uses the literal name when renaming files — so the generated `Dockerfile` referenced a `.csproj`/`.dll` (`tenon_example`) that never existed, and `docker build` failed with "file not found" for any consumer who picked a hyphenated project name, a common convention. The `Dockerfile` no longer contains the project name literal at all: it publishes via a `*.csproj` glob and resolves the entry assembly at container start from its `.deps.json` sibling (the one file dependency DLLs never carry), so it works for any project name without per-consumer edits.

## 0.3.2 - 2026-07-24

A patch release for the consumer's very first command: a project generated by `dotnet new tenon-app` now actually starts under `dotnet run`. Found by the `tenon-example` reference application while consuming the published `0.3.1` packages.

### Fixed

- **A generated `tenon-app` now starts under a plain `dotnet run`**: the template shipped no `Properties/launchSettings.json`, so `dotnet run` resolved to `Production`, where automatic CodeFirst schema creation is off by design (§12). First startup threw `InvalidOperationException` on the twelve missing seed tables and left an empty `admin.db` behind — directly contradicting the template README's zero-configuration promise of automatic tables and seeds. The template now ships a launch profile pinning `ASPNETCORE_ENVIRONMENT=Development` and the `http://localhost:5100` address the Vue dev proxy already targets, and its README warns against deleting the file and points production schema creation at `EnableCodeFirstInProduction` or a DBA-provisioned schema.

### Changed

- **The template smoke test was upgraded from "it compiles" to "it runs"**: `templates/smoke-test.ps1` now executes `dotnet run` verbatim after the build — injecting no environment variables — and requires HTTP 200 from `/health`. The bug above shipped past seven green CI checks precisely because `template-smoke` only built the generated project and never started it.

## 0.3.1 - 2026-07-24

A consumer-bootstrap patch release: the project template now restores cleanly on creation, and the Vue template ships with an audited dependency tree and an explicit install-script policy.

### Added

- Added a GitHub issue form for publishing and tracking user-facing project announcements such as releases, maintenance, deprecations, and security notices.

### Fixed

- **`dotnet new tenon-app` now restores the generated project without a template-engine warning** (#22): the template declares `TenonApp.csproj` as its primary output, so the existing restore post-action can locate and restore the generated project. The template smoke test now exercises the consumer command without `--skipRestore`, asserts the restore asset exists, and builds with `--no-restore` to prove the post-action did the work.
- **The Vue template's reported npm advisories are resolved** (#22): ECharts and vue-echarts are upgraded together, vulnerable `brace-expansion` and `js-yaml` resolutions are replaced, and the dependency tree now audits with zero known vulnerabilities.
- **Release-exact Vue source passes `git diff --check` when imported unchanged** (#22): trailing whitespace and end-of-file formatting defects in the published source and design handoff files were removed.

### Changed

- **The Vue template now records an explicit npm install-script policy** (#22): only the pinned `esbuild@0.25.12` install script is allowed; the previous `vue-demi` script is gone with the vue-echarts upgrade.
- Maintained guidance now uses the .NET 10 exact-version template syntax, `TenonAdmin.Templates@<version>`, instead of the deprecated `Package::version` form.
- Refreshed the project README copy across Chinese, English, and Japanese, added the `tenon-example` CRM reference-app execution ledger, and expanded the release runbook's version-badge checks.

## 0.3.0 - 2026-07-23

A second official frontend template — a full React 19 + Ant Design port of `web/`, self-contained and zero-shared by design — plus a batch of parity fixes discovered while building it, and a SqlServer/PostgreSQL startup performance fix.

### Added

- **`web-react/`: a new React 19 + Ant Design (antd 6) admin console template**, feature-for-feature parity with `web/` (Vue 3 + Naive UI) against the same backend contract, but deliberately **self-contained and zero-shared** — no code is factored out between the two templates (rationale in `docs/react-template-ledger.md`). Covers the three login skins, dynamic routing driven by the backend menu tree, a six-mode layout shell with settings drawer, tabs + keep-alive page caching, shared components (dict trio, form container, selectors, upload, Markdown editor, charts, icon picker), every business page (org/menu tree-tables with button management, role authorization, dict master-detail, the three audit-log pages, five personal-center pages, dashboards, and more), SMS login, SignalR realtime push (force-logout, notice badges), a command palette (Ctrl/Cmd+K), and Docker/Caddy/nginx deployment configs. `npm run dev` runs on port 5174.
- **Dynamic-route diagnostics page** (both templates): when a menu entry's route matches but its view component can't be resolved, the app now shows a diagnostic page instead of a silent 404 or a stale view — helps distinguish a typo'd component path from a glob that didn't match (`web/src/views/error/MissingRoute.vue`, `web-react/src/router/detailRoutes.tsx`).

### Fixed

- **SqlServer/PostgreSQL CodeFirst startup could take 10+ minutes on table-heavy schemas** (#16): each `CREATE TABLE`/`CREATE INDEX` auto-committed independently, so every statement paid its own transaction-log flush (measured 152 tables at 10+ minutes). `DatabaseInitializer` now wraps the whole `CodeFirst.InitTables` call in one transaction, collapsing that to a single flush at commit. MySQL's DDL already auto-commits regardless, so the wrapper is a no-op there.
- **`web/` production reverse-proxy configs were missing `/hub`**: `Caddyfile`/`nginx.conf` only proxied `/api` and `/health`, so the SignalR realtime channel (force-logout, unread-count refresh) failed its WebSocket handshake behind Docker/Caddy or nginx and silently degraded to 30-second polling. Fixed to match `web-react/`'s already-correct config.
- **`web/`'s Markdown editor had a stored-XSS gap and phoned home** (the same defect class found and fixed on `web-react/` during its build): `md-editor-v3` renders raw inline HTML with no sanitizer (a malicious notice author could steal a viewer's JWT) and lazy-loads highlight/katex/mermaid/prettier/echarts from unpkg on mount, breaking air-gapped self-containment. Fixed symmetrically: a bundled `XSSPlugin` sanitizes rendered Markdown and echarts gets a no-op instance; the other four extensions are disabled.
- **`web/src/api/schema.d.ts` was missing the site-info `Logo` field**: the backend DTO gained the field earlier but `gen:api` was never re-run afterward, and the hand-written `unwrap<T>` type assertion masked the drift from typecheck. Regenerated to match the backend contract.

### Changed

- **Notice bell redesigned as a single list** (both templates, symmetric): dropped the "all/unread" tabs — unread is a filter, not a category, so presenting it as a sibling of "all" was misplaced navigation. Unread rows now get a dot, bold text, and a tinted background; read rows dim. Filtering by read state moved to the personal notice page.

## 0.2.2 - 2026-07-22

A small fix-and-polish release: consumer seed Ids are no longer capped at a tiny fixed range, and the web UI gets a new enterprise color palette with a supporting texture pass.

### Fixed

- **Consumer seed Id ceiling is now dynamic, not a hardcoded 4095** (#21): the fixed range consumer seeds could use for their own menus/dictionaries was `[1000, 4095]` — only ~3096 slots, too tight for systems with many menus that want semantically meaningful numbering. `DatabaseInitializer` now computes the ceiling at startup (`SnowflakeIdGenerator.CurrentFloor()`, the smallest snowflake Id the instance could produce *right now*) instead of a static constant — any fixed seed Id below that value can never collide with an Id this instance generates from now on, since the clock only moves forward. This gives consumers effectively unlimited room for semantic Id schemes while keeping the startup check that rejects genuinely dangerous (future-colliding) values.

### Changed

- **New default color palette** (light: daisyUI *corporate*, dark: *business*): replaces the previous gray/indigo palette, converted from daisyUI's OKLCH values to sRGB hex with the same interpolation used elsewhere in the token pipeline. Radius/typography/shadows keep the existing rounder in-house scale. Warning and tertiary-text colors were deepened beyond daisyUI's raw values (2.5:1 / 2.9:1) to clear the documented AA-large contrast floor (3.5:1 / 3.6:1). A previously persisted custom accent that's no longer in the palette is migrated automatically on first load. Brand identity (logo, indigo `#646CFF`) is unchanged — brand color and UI accent are deliberately independent.
- **Texture pass**: cards now have a 1px border (reads clearly in dark mode, where shadows don't), table headers use a heavier secondary-color weight, and scrollbars are slimmer with translucent thumbs.
- `vite preview` now proxies `/api`, `/openapi`, and `/hub` the same way the dev server does, so a built-and-previewed frontend can talk to a local backend on memory-constrained machines.

## 0.2.1 - 2026-07-19

A small polish + quality release: the login page's brand logo is now operator-configurable, and the three quality-audit judgment items left after 0.2.0 are closed.

### Added

- **Backend-configurable login logo**: a new `sys.site.logo` config key (GroupCode `sys`, seeded empty) is exposed through the anonymous site-info whitelist, so a consumer can point the login page at their own brand logo without editing code. The login page renders an `<img>` when a URL is set and falls back to the built-in vector logo when empty — across all three skins. Edited in the existing "系统基础配置" structured form (plain URL field); saving takes effect immediately. The login skin stays a deploy-time frontend constant (`DEFAULT_SKIN`), per the "deploy-time-fixed → constant, not backend config" convention; the skin switcher moved from bottom-center to the top-right, beside the theme/language pills (still per-browser remembered). (#11)

### Fixed

- **Snowflake ID epoch alignment** (#13): the built-in snowflake generator's epoch moved from 2026-01-01 UTC to 2020-02-20 02:20:02 UTC, `Yitter.IdGenerator`'s default. Projects migrating legacy Yitter data used to get new IDs an order of magnitude smaller than the old ones, so sorting a mixed table by `Id` no longer matched insertion order; same epoch keeps both generators in lockstep. Moving the epoch earlier is safe in both directions that matter — every new ID stays strictly larger than any already-issued one, no collision or reordering.
- **Menu button-permission UI gate**: the "配置权限" entry and the add/edit/delete/batch actions inside the button manager now honor the same client-side `hasPerm` gates as the main menu table, so a read-only user no longer sees write affordances they can't use. Server-side `[RolePermission]` was (and remains) the actual enforcement — this only aligns the UI.
- **`/module` route title i18n**: the app-picker route title now uses the existing `module.choose` i18n key instead of a hardcoded Chinese string, so it renders correctly under English.

### Changed

- **Internal**: password-expiry and schema-version audit timestamps now read the injected `TimeProvider` (`GetLocalNow()`) instead of `DateTime.Now` directly, aligning with the audit-field time convention and making the expiry decision unit-testable with a fake clock. Runtime behavior is unchanged. The new `TimeProvider` parameters are trailing and optional, so consumers subclassing `AuthService`/`UserService`/`PersonalService` are unaffected.

## 0.2.0 - 2026-07-18

OAuth/SSO federation, real-time push notifications, and a batch of backend "quick win" modules (exception log, email channel, password history, server monitor, cache invalidation) — plus a capability-based entity-base split that finally makes org-scoped + audited + hard-delete expressible together.

### Added

- **SMS login hardening** (referencing XiHan.BasicApp's second-factor design): two independently-toggleable features, both **off by default** and runtime-configurable from the config center's security tab —
  - **SMS second factor** (`sys.security.mfa.enabled`): after the password (and captcha/lockout) checks pass, users with a bound phone must confirm an SMS code. The login endpoint signals this with new error code `SmsCodeRequired` (40009) carrying a challenge id; `POST /api/v1/auth/login/sms` (+ `/resend`) completes the login. Users without a phone log in as before, so flipping the switch can never lock anyone out (the seeded super admin has no phone).
  - **Passwordless SMS sign-in** (`sys.security.smsLogin.enabled`): `POST /api/v1/auth/sms/send` + `POST /api/v1/auth/sms/login`; the login page shows an SMS tab when enabled (surfaced via the anonymous site-info endpoint).
  - Server-side abuse controls throughout (XiHan's visible gap): per-phone resend cooldown (60s) and daily cap (10) enforced in the backend, codes are single-use with 5 attempts / 5-minute TTL, the send endpoint honors the image-captcha toggle, and unknown/duplicate/disabled phones get an indistinguishable success-shaped response (anti-enumeration). Codes live only in cache — **no schema change**.
  - **`ISmsSender` abstraction** with a dev-friendly `LoggingSmsSender` default (codes go to the backend log; no vendor SDK enters the kernel). Consumers register a real provider before `AddTenonAdmin()`: `services.AddSingleton<ISmsSender, AliyunSmsSender>();` — locked by a new `ReplaceabilityTests` case.
- **External login (OAuth/SSO)**: a full `IExternalAuthProvider` framework (Core) with a built-in, zero-new-package `OidcExternalAuthProvider` (discovery document + JWKS + signed `id_token`, PKCE S256 — works with Keycloak/Entra/Authing) plus two independent satellite packages, `TenonAdmin.Auth.WeCom` and `TenonAdmin.Auth.DingTalk` (bare `HttpClient`, no vendor SDK). `GET /api/v1/auth/external/providers` lights up login-page buttons; `authorize`/`callback` hand back a one-time exchange ticket so tokens never ride the redirect URL; the personal center gets bind/unbind/list. `AuthService.LoginByExternalAsync` is a new template method (resolve identity → find binding → unbound-identity policy is reject-by-default or auto-provision → reuse the existing token-issuing tail). New `sys_user_external` table, unique on `(Provider, Subject)`. New error codes 40013–40017. Design tradeoffs recorded in `docs/adr/0002`.
- **Real-time push (SignalR)**: two previously polling/lazy signals are now instant — notice publish pushes `notice-changed` (the bell badge updates immediately instead of on a 30s poll) and session revocation pushes `force-logout` (a kicked user is logged out immediately instead of on their next 401). Zero new backend package (SignalR ships in the shared framework). `IRealtimePublisher` (Core) defaults to a no-op implementation, off by default via `AdminRealtimeOptions.Enabled`, so the feature is fully opt-in and replaceable; the frontend's `useRealtime` composable falls back silently to polling if the connection fails. Recorded in `docs/adr/0003`.
- **Capability-based entity bases** (#10): `BaseEntity` split so audit fields no longer imply soft-delete — new `AuditEntity` (Id + audit columns, no delete flag) and `OrgAuditEntity` (`AuditEntity` + org-scoped, still no soft-delete), enabling the previously-inexpressible "org-scoped + audited + hard-delete" combination. `IRepository<T>.DeleteAsync` is now capability-aware (soft for `ISoftDelete` entities, physical otherwise); `RestoreAsync` throws for non-soft entities. Every built-in `Sys*` entity stays on `BaseEntity`/`DataEntity`, so existing soft-delete behavior is byte-for-byte unchanged.
- **`PrimaryId` entity base** (#8/#9): detail/child tables (e.g. a master-detail sub-table) can now carry just a snowflake `Id` without the audit quartet or soft-delete flag — `BaseEntity` now inherits from it.
- **Exception log**: unhandled (non-`AdminException`) exceptions are now recorded to `sys_exception_log` (path/method/trace id/type/message/stack trace, best-effort) without suppressing the 500 response; new tab on the log page.
- **`IEmailSender` channel**: mirrors `ISmsSender` — a dev-friendly `LoggingEmailSender` default and a built-in `SmtpEmailSender` (BCL `SmtpClient`, used automatically once `TenonAdmin:Email:Host` is configured). No schema change, no page.
- **Password history reuse prevention**: new `sys_password_history` table + `IPasswordHistoryService`, gated by `sys.security.password.historyCount` (default `0` = off). Applies to self-service and admin-initiated password changes; account creation only records, never checks. New error code 42025.
- **Server monitor page**: `IMonitorService` reports process/host metrics (environment, process, GC, thread pool, disks) from pure BCL APIs — new page with manual refresh.
- **Cache invalidation admin page**: since the default in-memory cache provider can't enumerate keys (and keys/values can carry PII/OTPs), this ships four targeted, DB-id-driven invalidation actions instead of a key browser — flush auth permissions, flush dict cache, flush config cache, and bump the portal generation. Tradeoffs recorded in `docs/adr/0001` (an entity-diff-log feature was evaluated and dropped as redundant with the existing operation log).
- **Reusable detail-page pattern**: a convention (`views/**/detail.vue` → routed tab, or an in-place swap within the list tab) plus a shared `DetailPage` shell, so consumers can build per-record detail views without modals/drawers. Foundation only — no product page wired to it yet.
- Frontend polish: a route-navigation loading bar; tab middle-click-to-close and pin-to-keep-open; a dev-only "copy config" button in the settings drawer that copies the current theme defaults as JSON; external-link and iframe menu node types (no backend change — a menu's `path`/`component` combination decides the behavior).

### Changed

- **Breaking (source)**: `IAuthService` now has five new members beyond 0.1.2's baseline — SMS (`LoginBySmsChallengeAsync` / `ResendSmsChallengeAsync` / `SendSmsLoginCodeAsync` / `LoginByPhoneAsync`) and external login (`LoginByExternalAsync`). Consumers **subclassing `AuthService`** (the documented path) are unaffected — every new constructor and template-method parameter is optional. Consumers implementing `IAuthService` from scratch must add all five methods. New auth error codes 40009–40017; SMS send throttling reuses `TooManyRequests` (40008).

### Fixed

- **Instant-upload file dedup**: a hash-match probe now inserts one row per referencing user/record instead of reusing an existing row, so deleting one reference can no longer orphan another reference's file or its physical blob (`FileGcService` now checks for surviving same-path rows before deleting from storage); a related idempotency gap, where a repeated probe from the same user leaked an extra row, is also closed.
- **External login (post-implementation review)**: deleting a user now unbinds their external identities in the same transaction (previously left a dangling `sys_user_external` row that permanently locked that external identity out of both login and re-binding); login-mode `state` is now bound to the initiating browser via an `HttpOnly`/`SameSite=Lax` cookie to close a login-CSRF gap; the built-in OIDC provider now refuses HTTP discovery metadata outside `Development`.
- The iframe menu's `src` is now captured once instead of recomputed on every route change (previously could reload or leak state across tabs); the server monitor page filters out zero-capacity disks.

---

## 0.1.2 - 2026-07-16

Consumer-seam release: a business module now lives entirely in new files — zero edits to the upstream-churning shared files, so `git merge upstream` stays conflict-free — plus a password-expiry policy, a fuller personal center, a real-data workbench, and a bilingual documentation site.

### Added

- **Consumers can now add a whole business module without editing any shared frontend file** — the mechanism that keeps `git merge upstream` conflict-free. i18n text goes in a new `locales/ext/<locale>/<module>.ts` (globbed in and **deep-merged**, so adding a key can't clobber a sibling in the same namespace); API modules go in a new `api/<domain>.ts` importing the now-exported `unwrap` / `pageParams` / `toPage`; types and pages get their own files too. The frontend guide, the module skills, and the fork-sync doc were rewritten to teach this new-file placement — they previously told consumers to append to `api/index.ts`, `types/api.ts`, and `locales/zh-CN.ts`, the four highest-churn files, which guaranteed a conflict on every upstream merge. An `npx degit Tenon-Net/TenonAdmin/web` snapshot on-ramp is also documented as a third consumption model, for consumers who don't want to track upstream at all.
- **Password expiry policy** with a runtime-configurable max age (`sys.security.password.expireDays`, seeded, default `0` = never expires). Login is never blocked: an expired password sets the existing `MustChangePassword` flag, and legacy users with no change-time anchor get it backfilled on first login, so enabling the policy never flags the whole user base at once. Create / reset / self-change all stamp the anchor, and self-change resets the window. `ISecurityPolicyProvider` gained a default interface method so existing custom implementations keep compiling, and the config UI exposes the field under the security tab.
- **Personal center fleshed out**: the profile page now surfaces all of avatar / nickname / gender / phone / email (previously only name + password), and users can list and revoke their **own** online sessions (`GET` / `DELETE /api/v1/personal/sessions`) — revoking a session that isn't yours returns `SessionNotFound` (42024) rather than leaking its existence.
- **Business workbench now runs on real data**: it replaced its hardcoded placeholder stats with the signed-in user, the current app's menu leaves as a quick-access grid, and that user's notices — all from APIs that already exist, so no backend change.
- **CodeBlock JSON viewer component**, used to render operation-log request params (previously a raw `<pre>`). Built on Naive's `NCode` + highlight.js with only `json` registered — highlight.js is already a Naive dependency, so it adds no new download — and themed from the Naive palette. Documented in `web/COMPONENTS.md`.
- **Duplicate fixed seed ids are now rejected at startup and in CI.** A colliding id used to fail silently — the second row skipped by the idempotent existence check, or overwritten on upgrade by a `SyncOnUpgrade` seed. `DatabaseInitializer` now tracks claimed ids per entity across all seeds (consumer seeds included) and fails loudly on a collision, and a `SeedIdRangeTests` uniqueness contract turns CI red before any host boots.
- **A bilingual (English / 简体中文) VitePress documentation site**, covering the getting-started journey, core concepts, frontend/backend standards, and component references.
- **A frontend unit-test suite (Vitest)** now runs in `web/` (`npm test`), starting with the i18n merge seam and the Pinia stores.

### Fixed

- **The built-in system module can no longer be disabled, and a module with menus attached can no longer be deleted.** Disabling the system module through the API directly used to leave the portal unreachable with no UI recovery path — the frontend disabled-row guard was never a server-side defense. Both are now enforced server-side (`ModuleProtected` 42013 / new `ModuleHasMenus` 42023).
- **A user with no assigned modules can now log out** from the empty module-picker screen, instead of being stranded at `/module` with no way out.

### Removed

- **Removed unused template components** — `RoleSelect`, `DictRadio`, `DictCheckbox`, `JsonEditor`, and the `BarChart` chart preset — plus a dead theme self-check. Every removal was reference-checked across `web/src`, and `COMPONENTS.md` and the sibling READMEs were updated so no dead links remain. (`LineChart` / `PieChart` stay — the workbench uses them.)

---

## 0.1.1 - 2026-07-16

Patch release: front-end button-level permission enforcement and a small role permission gap.

### Fixed

- **Action buttons are now hidden when the user's role lacks the permission** (create / edit / delete / copy / reset-password / force-logout / restore, plus status toggles). Previously many were shown regardless — notably **every row-action button** (built inside table `render()` functions, which the `v-auth` directive cannot reach) and **all buttons on the organization page** (which had no gating at all); clicking one then failed on the server with a 403. Gating is now centralized in a single `hasPerm(code)` check shared by the `v-auth` directive and render-function buttons, so the UI only offers what the role can actually do.
- **Role "grant users" permission is now assignable.** `PUT /api/v1/sys/role/users` and `GET /api/v1/sys/role/{id}/users` were permission-gated but had no menu node, so the permission could never be granted to anyone but the super admin. The two menu nodes are now seeded (fresh databases pick them up automatically; existing databases need the two rows added manually, or a reseed).
- **User management page now adapts to screen width** — it previously overflowed horizontally on narrow monitors and left a large blank area on wide ones, because the table's flex sizing never reached ProTable's root element.

---

## 0.1.0 - 2026-07-15

**First version published to nuget.org** (the earlier `0.0.1-preview` only ever existed in the repo and was never pushed as a package).

The kernel capability baseline is listed below under `0.0.1-preview`; this section records what was added after preview, and the changes that made it **publishable and upgradable**.

> Version `0.x`: **the API may still change before 1.0**. Breaking changes will be called out explicitly here.

### Added

- **Targeted notification delivery**: notifications can now be sent to everyone / specific roles / specific users (previously broadcast-only). The top-bar bell dropdown was upgraded from plain text to a rich panel (All / Unread tabs, type tags, body preview, timestamps); the publish dialog was widened and gained a recipient picker; added an "in-app message" type.
- **Menu "permission code" route picker now filters by owning app**, plus several interaction improvements in menu management.
- Interaction improvements in role management and dictionary pages.
- Release gate: `backend-release` runs build, tests, and a template smoke test before pushing the package. Publishing is irreversible (nuget.org can only unlist), so nothing red gets published.
- Smoke test for `dotnet new tenon-app` added to CI (the `template-smoke` leg of `backend-ci`), covering a consumer's very first command.
- NuGet packages now ship with SourceLink, a symbol package (snupkg), and a package icon — consumers can step directly into kernel source, which is the prerequisite for the "inherit and override a single step" selling point.
- **SQL diagnostic logging**: failed SQL statements are logged at `Error` with the statement and parameters; statements taking ≥ `Database:SlowSqlMillis` (default 1000ms, disabled when ≤0) are logged at `Warning`. Previously SqlSugar had no logging hooks wired up at all, so a failed query in production surfaced only a driver-level exception — no SQL, no parameters, no timing. Logging goes through `ILogger` only and does not write to `sys_op_log` (that INSERT would self-trigger, causing direct recursion).

### Fixed

- The template no longer references a package version that was never published: `-p:Version` is now stamped into the `dotnet new` template's default value at pack time. Previously the template hardcoded `0.0.1-preview`, which tags never rewrote, so generated projects referenced a nonexistent version from day one (restore barely survived on NuGet's floating-version resolution, with a NU1603 warning; consumers with `TreatWarningsAsErrors`, lock files, or exact-version policies failed outright).
- **Schema drift on upgrade no longer fails silently mid-query**: the table-creation gate is off in production, so nothing backfills missing columns for existing databases. Previously the startup guard only checked whether a table existed, so: kernel adds a column → old database starts up fine → the first query against that table blows up on the driver's "column does not exist" error. Startup now fails immediately and names the exact table and column (`sys_user(Avatar)`), giving two ways to add the missing column. Only missing columns are checked — type/length changes are not.
- Fixed the package author organization name to `Tenon-Net` (the template package previously had `DotNet-MoYu`).

### Removed

- **Breaking**: removed `TenonAdminOptions.ScanApplicationAssemblies`. It was never implemented and never read anywhere in the code, so setting it had no effect. Business assemblies have always only worked via `ApplicationAssemblies.Add()`. Removed before the first package release; removing it after publishing would have been a breaking change.

---

## 0.0.1-preview

Preview release, never pushed to nuget.org. Kernel capabilities (all covered by CI):

- **Auth**: username/password + captcha, JWT + refresh token rotation, login lockout, online sessions with forced logout, mandatory password change on first login
- **RBAC**: roles, three-level menus (directory/page/button), button-level permissions, role-menu authorization. Permission codes are routes — no permission strings in the codebase
- **Multi-org data permissions**: five data scopes, automatically enforced at the query layer via ORM global filters
- **Multi-app portal**: module management, independent menu trees, app switching, user default app
- **Dictionaries and config**: dictionary types/items, key-value config (with caching and event-driven invalidation), config center ("change config without changing code": basic/security/upload/rate-limiting)
- **Logging**: operation logs (auto-recorded with parameter masking), login logs
- **Files**: local upload/download, chunked resumable upload with instant-transfer dedup, signed direct links, disk garbage collection (`FileGcService`)
- **Replaceability**: interfaces + `virtual` + `TryAdd`, four layers of override (config → swap service → inherit and override → override endpoint), locked in by the "six-piece set" tests
- **Zero-config startup**: SQLite by default, CodeFirst table creation, idempotent seeding, random super-admin password printed on first startup
- **Delivery**: containerized (Caddy + compose); multi-replica correctness (Redis-backed cache, rate-limit counters shared across replicas, per-replica snowflake worker IDs, real client IP behind a reverse proxy)
<!-- #endregion releases -->
