# TenonAdmin 开箱即用能力扩展建议

> 更新日期：2026-12-08
> 定位：基于当前内核与卫星包底座（`v0.8.1` + `dev` 已落地的权限视图、对比矩阵、角色复制、临时角色有效期、敏感字段脱敏与按需审计揭敏、一人多部门/兼职归属、未挂载路由批量导入与菜单种子导出、`TenonAdmin.Storage.S3` 及 `ImageUpload` / `RichTextEditor` / `CopyText` / `SensitiveText` 业务组件），面向外部团队直接落地真实后台系统的功能盘点，保持既有分层与可替换性契约。

TenonAdmin 目前在内核与卫星包层面已具备完整的权限与基础设施底座（JWT / Cookie+CSRF 双会话、TOTP 二次认证、路由即权限码、多机构数据范围、多应用门户、分片上传、SignalR 实时推送、集群定时任务、**权限视图双向反查与角色对比矩阵**、**未挂载路由批量导入与 `ISeedData<SysMenu>` 种子代码导出**，以及 Redis、S3 对象存储、Excel、MailKit、OAuth、AI 原生工作流、第三方集成等卫星包）。

围绕「外部团队拿到即用、从第 10 分钟跑通到第 30 天稳定上生产」的视角，当前已落地项与后续最值得补充的能力如下。

---

## 一、权限与组织治理纵深（强化核心卖点）

### 已落地基础（`dev`）

- **「权限视图」与双向反查（`/system/permission-insight`）**（详见 [permission-insight-design.md](./permission-insight-design.md)）：
  - 支持「查用户 / 查角色 / 反查权限」三模式，右侧通过横向正交关系树、按模块分组的权限明细（标明来源角色）及机构数据范围着色树直观呈现多角色合并结果；统一用户与角色维度的启用有效权限计数口径，超过 200 人样本上限时显式提示；
  - 内置轻量「异常检查」抽屉（闲置角色、未授权菜单/按钮、未绑权限码按钮、多角色用户、无角色用户、高敏权限授权），并打通用户管理「查看权限」、菜单/按钮管理「反查授权」、全局搜索 `Ctrl+K` 输入 `?` 三处入口。
- **「角色权限对比矩阵」（`角色管理` 视图切换）**：
  - 支持可搜索多选对比角色（角色数超过 8 个时默认展示前 6 个启用角色并支持按挑选顺序并排比较）、「仅看差异行」过滤、完整换行权限码展示、取消末尾项自动裁剪空目录、未保存切回列表二次确认，以及单事务批量授权保存（`PUT /api/v1/sys/role/menus/batch`）。
- **「角色复制（克隆）」**：
  - 新增 `POST /api/v1/sys/role/{id}/copy`（种子按钮 `Id = 166`）与可覆写 `IRoleService.CopyAsync`，单事务克隆角色基本信息并可选复制菜单权限与机构数据范围；双前端角色管理页补齐复制弹窗并保持与机构复制一致的交互体验。
- **「临时角色授权（有效期）」**：
  - `SysUserRole` 增加可空演进列 `ExpiresAt`（`IsNullable = true`），支持为单个用户-角色分配独立设置到期时间与 `+7 天` / `+30 天` / 永久预设；鉴权缓存 TTL 自动按最近即将过期时间钳位、到期自动剔除有效权限，支持仅基于 `IsDelegatable` / 转授逻辑的既有扩展点兼容，并在权限视图实时标注剩余有效期与即将到期提示。
- **「敏感字段脱敏与按需审计揭敏」**：
  - `TenonAdmin.Core` 提供可前置替换的 `ISensitiveFieldMasker` 与无状态默认实现 `DefaultSensitiveFieldMasker`（支持 `Phone` / `Email` / `IdCard` / `BankCard` / `Name` / `Generic`，Unicode 码点安全切分）；
  - 用户分页（`GET /api/v1/sys/user/page`）默认一律脱敏返回手机号/邮箱，用户详情与导出按 `GET:/api/v1/sys/user/{id}/sensitive` 权限门控脱敏，无揭敏权限编辑保存回送脱敏串时服务端自动保留原明文不覆盖；独立揭敏端点 `GET /api/v1/sys/user/{id}/sensitive`（种子按钮 `Id = 167`）受机构数据范围与 `[OperationLog("查看用户敏感信息")]` 审计留痕约束，且双前端用户管理页与编辑表单均已完成闭环接入。
- **「一人多部门 / 兼职归属」**：
  - 保留 `SysUser.OrgId` 作为主属机构与 `CreateOrgId` 制单锚点，新增兼职机构关联表 `SysUserOrg`（`UserId` + `OrgId` 唯一，支持可选兼职岗位 `PositionId`）；用户列表按机构筛选兼职/主属同查且数据范围管理边界仍严格锚定主机构，机构与职位删除守卫拦住未删兼职占用、回收站彻底删除物理清理；
  - `DataScopeProvider` 与 `PermissionInsightService` 对 `Org` / `OrgAndChildren` 合并计算主属与兼职机构及子孙树；工作流 `PositionApproverProvider` 自动解析兼职岗位与兼部继承主岗，`OrgLeaderApproverProvider` 支持 `params.includeSecondaryOrgs: true` 合并兼职机构负责人；双前端用户表与表单已完成展示及维护接入。

### 待补齐能力

- 权限与组织治理纵深阶段核心能力均已补齐（其余长尾扩展视具体业务二次开发需求演进）。

---

## 二、「前 10 分钟」工程脚手架与二开提效

### 已落地基础（`dev`）

1. **未挂载后端路由一键批量导入按钮 + 导出 `ISeedData<SysMenu>` 代码**
   - 新增单事务批量建菜单端点 `POST /api/v1/sys/menu/batch-add`（`IMenuService.CreateBatchAsync` 虚方法保留 `EnsureParentValidAsync` 校验，配套种子按钮 `Id = 165`）；
   - 双前端菜单管理页内置「导入未挂载路由」弹窗（与 `ButtonManager` 同步接入单事务批建并兼容无批建权限时安全逐条回退）：自动对比 `GET:/api/v1/sys/menu/routes` 与现有菜单树、按前缀分组、智能推荐挂载页面与按钮标题、强制仅允许挂载到 `MenuType.Menu` 页面节点（对齐角色授权矩阵口径）并做整数排序归一化；
   - 双前端同步提供「导出 Seed 代码 / 导出子树 Seed」，支持 `preserve` / `renumber` 双策略与对齐后端 `SnowflakeIdGenerator.EPOCH` 的动态雪花地板越界阻断、子树未含非内置父节点自动晋升为根并继承 `ModuleId`、C# 保留关键字 `@` 转义及一键复制或下载 `.cs`。
2. **文档站 `site/` 中英文能力同步**
   - 已将权限视图与角色对比矩阵（`/guide/permission-insight`）、未挂载路由导入与 Seed 代码导出（`guide/business-module`）、`ImageUpload` / `RichTextEditor` 接入要点（`frontend/appearance`、`frontend-react/appearance`）与导航入口同步至双语文档站。
3. **`dotnet new tenon-app` 多卫星包开关与前端模板联动**
   - 模板包补充 `--workflow`、`--excel`、`--redis`、`--s3`、`--mailkit` 卫星包条件接线（精准版本钉住、遵循 `AddTenonAdmin` 之前注册及 `o.UseWorkflow()` / `o.UseIntegration()` 契约，且 `Redis`/`S3`/`MailKit` 保留开发期零配置回退）；
   - 新增 `--frontend vue|react` 生成独立前端初始化脚本 `init-frontend.mjs`（按包版本对齐上游标签，支持 GitHub `degit`、Gitee 镜像克隆与 `--from` 本地离线复制，并在 `.csproj` 通过 `DefaultItemExcludes` 排除 `./web/**`），同步更新 `templates/smoke-test.ps1` 覆盖全量卫星包组合构建、Workflow/Excel 实请求与 Vue/React 前端脚本探针。

### 待补齐能力

- 核心开箱脚手架能力已就绪；长尾定制仍按业务模块独立演进。

---

## 三、生产就绪卫星包（保持核心四包零新增依赖）

### 已落地基础（`dev`）

1. **`TenonAdmin.Storage.S3` 对象存储卫星包**
   - 纯 BCL `HttpClient` + AWS SigV4 实现（零第三方运行时依赖，保持核心四包纯净），提供 `IFileStorage`（`S3FileStorage`，自动切换单文件 `PUT` 与流式分片上传并在分片失败时 `Abort` 清理、下载保持流式读取、`KeyPrefix` 与路径穿越防护、Path-Style / Virtual-Hosted-Style 双寻址）与 `IS3FilePresigner`（支持 `PublicEndpoint` 的预签名 GET/PUT URL）；通过 `AddTenonAdminS3Storage(configuration)` 在 `TenonAdmin:Upload:Provider=S3` 时无缝接管本地磁盘实现，已配齐 AWS SigV4 官方向量、DI 可替换性与回环 `FakeS3Server`（含 `FileService` + `FileGcService`）集成测试。
2. **`TenonAdmin.Observability.OpenTelemetry` 可观测性卫星包**
   - `TenonAdmin.Core` 提供纯 BCL `TenonDiagnostics`（`ActivitySource` + `Meter`，零三方依赖），已在 SqlSugar 慢 SQL / SQL 错误、后台定时任务 `JobExecutor`、工作流 `WorkflowEngine` / `WfNodeExecutionDispatcher` 与集成出站 `OutboundHttpInvoker` 完成埋点（遵循 OTel 安全默认，仅采集低基数 Tag 与异常类型，不向 Span/指标导出原始 SQL 语句或参数值）；
   - 卫星包提供 `AddTenonAdminOpenTelemetry` 与 `TenonAdmin:Observability` 配置（默认 `Enabled=false` 保持零配置体验；支持 OTLP gRPC / HttpProtobuf 端点规整、采样率、健康端点 `ExcludePaths` 过滤、Console 排查导出、`AdditionalSources` / `AdditionalMeters` 与 `IOpenTelemetryResourceEnricher` 扩展点）。
3. **`TenonAdmin.Auth.Feishu` 飞书外部登录卫星包**
   - 纯 BCL `HttpClient` 实现 `IExternalAuthProvider`（`Code = "feishu"`），遵循飞书 OAuth2 授权码流程（`/open-apis/authen/v2/oauth/token` + `/open-apis/authen/v1/user_info`，优先 `union_id` 并回退 `open_id`，支持国际版 Lark `AuthorizeEndpoint` / `ApiBaseUrl` 覆盖及全异常映射至 `ErrorCode.OAuthExchangeFailed`）；
   - 配套 `ConfigSeed` 开关 `sys.externalauth.feishu.enabled`、`MinimalHost` 示例配置及双前端 `oauthBrand` / `BrandIcon` / `feishu.svg` 独立品牌图标与单测。
4. **`TenonAdmin.Alerting.Webhook` 群机器人告警卫星包**
   - `TenonAdmin.Core` 提供纯契约 `IAlertSink` / `AlertMessage` / `AlertSeverity`，已打通定时任务连续失败转 Panic（无邮件收件人时同样触发）与集成投递 `AlertSinkDeliveryBridge` 出口；
   - 卫星包纯 BCL 实现企业微信 / 钉钉（HMAC-SHA256 URL 加签） / 飞书（HMAC-SHA256 签名）自定义群机器人推送，支持按级别、分类通配、自定义关键词、@人、企业微信 UTF-8 2048 字节安全截断及通道级故障隔离。
5. **`TenonAdmin.Sms` 真实短信卫星包**
   - 纯 BCL HTTP + V3 签名实现 `ISmsSender`（阿里云 Dysmsapi `ACS3-HMAC-SHA256` 与腾讯云 SMS `TC3-HMAC-SHA256`，零云厂商 SDK 依赖），支持按用途映射模板编码与 `DefaultTemplate*` 兜底、腾讯云 E.164 区号补齐、防日志/防追踪泄露，并在 `AddTenonAdmin()` 前调用 `AddTenonAdminSms` 即无感接管内核日志通道。

### 待补齐能力

- 本路线图规划的生产就绪卫星包已全部补齐；后续新增厂商通道按 `ISmsSender` / `IAlertSink` / `IExternalAuthProvider` 同模式按需扩展。

---

## 四、双前端高频业务组件（对照 `web/COMPONENTS.md` 与 `web-react/COMPONENTS.md`）

目前系统管理类组件（`ProTable`/`DataTable`、`TreeTable`、`FormContainer`、`ImportWizard`、`CronEditor`、`MarkdownEditor` 等）已很完备，双前端通用业务组件近期落地与剩余缺口如下：

### 已落地基础（`dev`）

1. **所见即所得富文本编辑器（`RichTextEditor` / `RichTextView`）**
   - 双前端各自基于 TipTap 3 独立封装（纯离线、零 CDN 依赖），适用于商品详情、CMS 与合同说明；工具栏/粘贴/拖拽上传图片统一走 `fileApi.upload` 插入后端签名直链 `viewUrl`（禁用 inline base64 与 SVG），编辑器内通过 `SafeImage` 与粘贴 HTML 消毒及安全链接协议校验阻断 XSS，展示端统一经过真浏览器验证的 DOMPurify + 白名单 DOM 树 fail-closed 消毒，并完成无障碍焦点治理、单测及纳入 CI 的 Playwright 真浏览器 E2E 覆盖（通知公告沿用 `MarkdownEditor`）。
2. **图片卡片墙与裁剪组件（`ImageUpload` / `ImageCropModal`）**
   - 双前端基于零第三方依赖 HTML5 Canvas 独立实现单图/多图卡片墙上传（拒绝 SVG）、拖拽/键盘/滑块/滚轮缩放旋转裁剪（兼容窄屏响应式尺寸、视口缩放即时重钳制与 KeepAlive 切页清理）、灯箱前后翻页预览及按钮/拖拽排序，并已在个人资料与用户管理表单的圆形头像上传中落地，完成无障碍焦点治理、单测及纳入 CI 的 Playwright 真浏览器 E2E 覆盖。
3. **行内复制与敏感文本组件（`CopyText` / `SensitiveText`）**
   - 双前端各自独立实现 `utils/maskText`、`CopyText`（支持独立 `copyValue`、剪贴板降级兼容、阻塞冒泡与卸载定时器清理）及 `SensitiveText`（未揭敏态禁复制、支持权限门控的异步受审计揭敏与本地分类脱敏切换、自动隐藏与表格行复用在途失效守卫），均已补充单测并在双前端用户管理表与编辑表单落地。
4. **省市区行政区划级联（`RegionCascader`）**
   - 双前端各自独立基于 `@vant/area-data` 实现 `utils/region.ts` 与 `RegionCascader`，首次挂载时通过动态 `import()` 独立分包按需加载离线区划数据（兼顾首屏体积与气隙内网环境，支持失败重试与自定义 `options`），提供 1/2/3 级裁剪、汉字名称与 6 位区划编码模糊搜索及任意级选择（`changeOnSelect`），已补充工具单测、组件单测及双前端 `COMPONENTS.md` 索引。

> 截至目前，本节规划的 4 类通用业务前端组件已全部在双前端独立落地。

---

## 五、下一步落地优先级与边界克制

### 当前状态（路线图已全部落地）

- 本轮盘点的权限与组织纵深、工程脚手架、生产就绪卫星包（S3 / OpenTelemetry / 飞书登录 / 群机器人告警 / 阿里云与腾讯云短信）及双前端通用业务组件（富文本 / 图片裁剪 / CopyText & SensitiveText / 离线省市区级联）已全部落地 `dev`。后续以实际消费者接入反馈驱动迭代。

### 继续坚持不做的边界（避免复杂度回潮）

与 [refinement-ledger.md](./refinement-ledger.md) 的克制原则保持一致：
- 不做重型低代码表单/页面/大屏拖拽器；
- 不把第三方对象存储/短信/监控 SDK 引进核心四包；
- 不做纯前端安全表演性质的锁屏；
- 不做破坏单库简单性的全自动跨库多租户路由（继续保留「机构树根 = 租户」与 `AdditionalDatabases` 多库显式访问）。
