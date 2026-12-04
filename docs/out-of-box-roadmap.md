# TenonAdmin 开箱即用能力扩展建议

> 整理日期：2026-12-03  
> 定位：基于当前版本（`v0.8.1`）已有底座，面向外部团队直接落地真实后台系统的功能与组件盘点，不改变现有分层与可替换性契约。

TenonAdmin 目前在内核与卫星包层面已具备完整的权限与基础设施底座（JWT / Cookie+CSRF 双会话、TOTP 二次认证、路由即权限码、多机构数据范围、多应用门户、分片上传、SignalR 实时推送、集群定时任务，以及 Redis、Excel、MailKit、OAuth、AI 原生工作流、第三方集成等卫星包）。

围绕「外部团队拿到即用、从第 10 分钟跑通到第 30 天稳定上生产」的视角，最值得补充的能力集中在以下四个层面。

---

## 一、权限与组织治理纵深（强化核心卖点）

目前「角色 → 菜单路由 + 机构数据范围 + `SysRole.IsDelegatable` 分级授权」正向链路已经扎实，但在复杂组织运维与安全盘点场景下，以下能力能显著拉开专业度：

1. **用户「有效权限透视 / 诊断工作台」**（详细落地设计见 [permission-insight-design.md](./permission-insight-design.md)）
   - **痛点**：当用户拥有多个角色、叠加机构范围并集与委派限制时，管理员排查「为什么看得见页面却点不了按钮 / 为什么看不到某分部数据」只能翻多张表心算。
   - **方案**：在用户管理行操作增加只读「权限透视」抽屉，直接复用现有 `IPermissionProvider` 与 `IDataScopeProvider`，展示该用户的**合并菜单树、每条权限码的角色来源、最终生效机构集合**。
2. **权限反查与角色复制**
   - **痛点**：安全审计常需反向盘点「哪些角色/哪些人拥有某按钮权限（如用户导出）」；新建相似角色时也缺少克隆入口。
   - **方案**：在 `SysRoleController` 与角色/菜单页补齐「复制角色（含菜单与数据范围）」及「按菜单/权限码反查已授权角色与生效用户列表」。
3. **一人多部门 / 兼职归属**
   - **痛点**：当前 `SysUser` 为单 `OrgId` + 单 `PositionId`，中大型企业常见「总部主管兼管子机构」或跨部门项目组，仅靠角色数据范围无法同时服务工作流的部门/机构负责人解析。
   - **方案**：保留 `SysUser.OrgId` 作为主部门与 `CreateOrgId` 制单锚点，扩展可选的兼职部门关联，供数据范围与审批人 Provider 合并计算。
4. **临时授权（角色有效期）与敏感字段脱敏闭环**
   - **临时授权**：在用户-角色关联增加可空 `ExpiresAt`（演进列 `IsNullable = true`），支持驻场、代班、大促支援等「授权 N 天后自动失效」场景。
   - **字段脱敏**：手机号、身份证、客户联系方式默认掩码返回，拥有「查看明文」权限码才可单点查看明文并自动记入 `[OperationLog]`。

---

## 二、「前 10 分钟」工程脚手架与二开提效

1. **菜单与按钮权限「从后端路由自动扫描导入 + 导出为种子代码」**
   - **痛点**：`VERB:/api/...` 权限模型在代码中零魔法串非常干净，但消费方每写完一个 Controller，仍需到菜单管理 UI 手工逐条录入按钮路由（写错 `{id}` 即静默 403）；多环境交付时还需手写 `ISeedData<SysMenu>`。
   - **方案**：
     - 菜单管理页支持读取后端 `EndpointDataSource` 中尚未挂载的 `[RolePermission]` 路由，按 Controller 前缀一键批量生成标准 CRUD 按钮；
     - 菜单页增加**「导出为 `ISeedData<SysMenu>` C# 代码」**动作（自动使用 `>= 1000` 消费方号段），打通「界面配置 → 拷贝进 Git 随版本发布」的闭环。
2. **全栈脚手架选项补齐**
   - **痛点**：目前 `templates/content/tenon-app/.template.config/template.json` 仅生成后端且仅有 `--integration` 开关，前端模板仍需手工拉取与裁剪。
   - **方案**：为 `dotnet new tenon-app` 补齐 `--workflow`、`--excel`、`--redis`、`--s3` 等参数；配套轻量前端脚手架按所选模板（`web/` Vue 或 `web-react/` React）与卫星包生成开箱即跑的项目骨架。

---

## 三、生产就绪卫星包（保持核心四包零新增依赖）

1. **`TenonAdmin.Storage.S3` 对象存储卫星包（最紧迫的生产缺口）**
   - **痛点**：`IFileStorage` 早已预留 `TenonAdmin.Storage.*` 扩展位，但目前仅提供本地磁盘实现 `LocalFileStorage`；多副本容器化部署时本地文件无法跨实例共享。
   - **方案**：实现一套标准 **S3 兼容协议**卫星包，即可同时覆盖阿里云 OSS、腾讯云 COS、华为云 OBS、AWS S3、Cloudflare R2 与私有化 MinIO（支持分片上传与预签名访问 URL）。
2. **`TenonAdmin.Observability.OpenTelemetry` 可观测性卫星包**
   - **痛点**：内置监控页仅覆盖单机进程/磁盘瞬时指标，生产排查分布式链路与慢查询仍需接入外部观测栈。
   - **方案**：内核基于 .NET 原生 `ActivitySource` / `Meter` 埋入请求、SqlSugar 慢 SQL、定时任务执行、工作流节点与集成出站耗时，通过可选卫星包一键导出 OTLP 到 Prometheus / Grafana / Jaeger。
3. **飞书外部登录与群机器人告警 / 真实短信卫星包**
   - 外部登录在企微、钉钉、微信、GitHub 之外补齐 **`TenonAdmin.Auth.Feishu`**；
   - 提供轻量 Webhook 告警实现（企微/钉钉/飞书群机器人，接入定时任务 `Panic` 告警与集成 `IDeliveryAlertSink`），以及阿里云/腾讯云 `ISmsSender` 可选包。

---

## 四、双前端高频业务组件（对照 `web/COMPONENTS.md` 与 `web-react/COMPONENTS.md`）

目前系统管理类组件（`ProTable`/`DataTable`、`TreeTable`、`FormContainer`、`ImportWizard`、`CronEditor`、`MarkdownEditor` 等）已很完备，消费方开发实际业务页面时最常缺少以下 4 个通用组件：

1. **所见即所得富文本编辑器（`RichTextEditor`）**
   - 适用于商品详情、公告富文本、CMS 与合同说明；内置图片上传走 `fileApi.upload` 获取签名直链，配合前端 XSS 净化（Vue / React 可同选 TipTap 生态，保持各自独立封装）。
2. **图片卡片墙与裁剪组件（`ImageUpload` / `AvatarCropper`）**
   - 基于现有 `FileUpload` 封装单图/多图网格上传、比例裁剪（头像/封面图）、灯箱预览与排序。
3. **省市区行政区划级联（`RegionCascader`）**
   - 国内 B 端地址表单刚需，采用按需加载的离线 JSON 行政区划数据，兼顾气隙内网环境。
4. **单号复制与脱敏展示组件（`CopyText` / `SensitiveText`）**
   - 用于订单号、外部单号、应用密钥、手机号等高频表格列与详情页即插即用。

---

## 五、建议落地优先级与边界克制

### 推荐优先级（Top 5）

1. **`TenonAdmin.Storage.S3` 卫星包**：补齐多副本生产部署的最后一块基础设施短板。
2. **菜单路由自动扫描生成按钮 + 导出 `ISeedData` 代码**：大幅降低消费方配置权限的出错率与手工成本。
3. **用户「有效权限透视」+「权限反查 / 角色复制」**：把权限管理系统的专业度做出差异化。
4. **前端 `ImageUpload`（含裁剪）+ `RichTextEditor`**：覆盖 80% 业务表单高频缺口。
5. **`dotnet new tenon-app` 多卫星包开关 / 全栈脚手架**：压缩新用户的首次上手时间。

### 继续坚持不做的边界（避免复杂度回潮）

与 [refinement-ledger.md](./refinement-ledger.md) 的克制原则保持一致：
- 不做重型低代码表单/页面/大屏拖拽器；
- 不把第三方对象存储/短信/监控 SDK 引进核心四包；
- 不做纯前端安全表演性质的锁屏；
- 不做破坏单库简单性的全自动跨库多租户路由（继续保留「机构树根 = 租户」与 `AdditionalDatabases` 多库显式访问）。
