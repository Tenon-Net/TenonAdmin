# TenonAdmin 开箱即用能力扩展建议

> 更新日期：2026-12-07
> 定位：基于当前内核与卫星包底座（`v0.8.1` + `dev` 已落地的权限视图、对比矩阵、未挂载路由批量导入与菜单种子导出、`TenonAdmin.Storage.S3` 及 `ImageUpload` / `RichTextEditor` 业务组件），面向外部团队直接落地真实后台系统的功能盘点，保持既有分层与可替换性契约。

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

### 待补齐能力

1. **角色复制（克隆）**
   - **痛点**：系统在 `OrgController` 已支持机构复制（`POST /api/v1/sys/org/{id}/copy`），但新建相似角色时仍只能手工在抽屉或矩阵里重新配置菜单与数据范围。
   - **方案**：在 `SysRoleController` 与双前端角色管理页补齐「复制角色（含菜单权限与机构数据范围配置）」，与现有机构复制体验保持一致。
2. **一人多部门 / 兼职归属**
   - **痛点**：当前 `SysUser` 为单 `OrgId` + 单 `PositionId`，中大型企业常见「总部主管兼管子机构」或跨部门项目组，仅靠角色数据范围无法同时服务工作流的部门/机构负责人解析。
   - **方案**：保留 `SysUser.OrgId` 作为主部门与 `CreateOrgId` 制单锚点，扩展可选的兼职部门关联，供数据范围与审批人 Provider 合并计算。
3. **临时授权（角色有效期）与敏感字段脱敏闭环**
   - **临时授权**：在用户-角色关联增加可空 `ExpiresAt`（演进列 `IsNullable = true`），支持驻场、代班、大促支援等「授权 N 天后自动失效」场景（到期后由后台清理或缓存剔除，权限视图同步标识剩余有效期）。
   - **字段脱敏**：手机号、身份证、客户联系方式默认掩码返回，拥有「查看明文」权限码才可单点查看明文并自动记入 `[OperationLog]`。

---

## 二、「前 10 分钟」工程脚手架与二开提效

### 已落地基础（`dev`）

1. **未挂载后端路由一键批量导入按钮 + 导出 `ISeedData<SysMenu>` 代码**
   - 新增单事务批量建菜单端点 `POST /api/v1/sys/menu/batch-add`（`IMenuService.CreateBatchAsync` 虚方法保留 `EnsureParentValidAsync` 校验，配套种子按钮 `Id = 165`）；
   - 双前端菜单管理页内置「导入未挂载路由」弹窗（与 `ButtonManager` 同步接入单事务批建并兼容无批建权限时安全逐条回退）：自动对比 `GET:/api/v1/sys/menu/routes` 与现有菜单树、按前缀分组、智能推荐挂载页面与按钮标题、强制仅允许挂载到 `MenuType.Menu` 页面节点（对齐角色授权矩阵口径）并做整数排序归一化；
   - 双前端同步提供「导出 Seed 代码 / 导出子树 Seed」，支持 `preserve` / `renumber` 双策略与对齐后端 `SnowflakeIdGenerator.EPOCH` 的动态雪花地板越界阻断、子树未含非内置父节点自动晋升为根并继承 `ModuleId`、C# 保留关键字 `@` 转义及一键复制或下载 `.cs`。

### 待补齐能力

1. **全栈脚手架选项补齐**
   - **痛点**：目前 `templates/content/tenon-app/.template.config/template.json` 仅生成后端且仅有 `--integration` 开关，前端模板仍需手工拉取与裁剪。
   - **方案**：为 `dotnet new tenon-app` 补齐 `--workflow`、`--excel`、`--redis`、`--s3` 等参数；配套轻量前端脚手架按所选模板（`web/` Vue 或 `web-react/` React）与卫星包生成开箱即跑的项目骨架。
2. **`site/` 消费方文档站同步**
   - **痛点**：`TenonAdmin.Storage.S3` 已同步至 `site/`，但 `dev` 新增的权限视图与对比矩阵、`ImageUpload` / `RichTextEditor` 业务组件、未挂载路由批量导入与菜单 Seed 代码导出尚未补齐多语言文档页。
   - **方案**：参照中文母版先补齐指南页，再同步英文（及必要语种）文档，保持消费方入口与 `dev` 实际能力一致。

---

## 三、生产就绪卫星包（保持核心四包零新增依赖）

### 已落地基础（`dev`）

1. **`TenonAdmin.Storage.S3` 对象存储卫星包**
   - 纯 BCL `HttpClient` + AWS SigV4 实现（零第三方运行时依赖，保持核心四包纯净），提供 `IFileStorage`（`S3FileStorage`，自动切换单文件 `PUT` 与流式分片上传并在分片失败时 `Abort` 清理、下载保持流式读取、`KeyPrefix` 与路径穿越防护、Path-Style / Virtual-Hosted-Style 双寻址）与 `IS3FilePresigner`（支持 `PublicEndpoint` 的预签名 GET/PUT URL）；通过 `AddTenonAdminS3Storage(configuration)` 在 `TenonAdmin:Upload:Provider=S3` 时无缝接管本地磁盘实现，已配齐 AWS SigV4 官方向量、DI 可替换性与回环 `FakeS3Server`（含 `FileService` + `FileGcService`）集成测试。

### 待补齐能力

1. **`TenonAdmin.Observability.OpenTelemetry` 可观测性卫星包**
   - **痛点**：内置监控页仅覆盖单机进程/磁盘瞬时指标，生产排查分布式链路与慢查询仍需接入外部观测栈。
   - **方案**：内核基于 .NET 原生 `ActivitySource` / `Meter` 埋入请求、SqlSugar 慢 SQL、定时任务执行、工作流节点与集成出站耗时，通过可选卫星包一键导出 OTLP 到 Prometheus / Grafana / Jaeger。
2. **飞书外部登录与群机器人告警 / 真实短信卫星包**
   - 外部登录在企微、钉钉、微信、GitHub 之外补齐 **`TenonAdmin.Auth.Feishu`**；
   - 提供轻量 Webhook 告警实现（企微/钉钉/飞书群机器人，接入定时任务 `Panic` 告警与集成 `IDeliveryAlertSink`），以及阿里云/腾讯云 `ISmsSender` 可选包。

---

## 四、双前端高频业务组件（对照 `web/COMPONENTS.md` 与 `web-react/COMPONENTS.md`）

目前系统管理类组件（`ProTable`/`DataTable`、`TreeTable`、`FormContainer`、`ImportWizard`、`CronEditor`、`MarkdownEditor` 等）已很完备，双前端通用业务组件近期落地与剩余缺口如下：

### 已落地基础（`dev`）

1. **所见即所得富文本编辑器（`RichTextEditor` / `RichTextView`）**
   - 双前端各自基于 TipTap 3 独立封装（纯离线、零 CDN 依赖），适用于商品详情、CMS 与合同说明；工具栏/粘贴/拖拽上传图片统一走 `fileApi.upload` 插入后端签名直链 `viewUrl`（禁用 inline base64 与 SVG），编辑器内通过 `SafeImage` 与粘贴 HTML 消毒及安全链接协议校验阻断 XSS，展示端统一经过真浏览器验证的 DOMPurify + 白名单 DOM 树 fail-closed 消毒，并完成无障碍焦点治理、单测及纳入 CI 的 Playwright 真浏览器 E2E 覆盖（通知公告沿用 `MarkdownEditor`）。
2. **图片卡片墙与裁剪组件（`ImageUpload` / `ImageCropModal`）**
   - 双前端基于零第三方依赖 HTML5 Canvas 独立实现单图/多图卡片墙上传（拒绝 SVG）、拖拽/键盘/滑块/滚轮缩放旋转裁剪（兼容窄屏响应式尺寸、视口缩放即时重钳制与 KeepAlive 切页清理）、灯箱前后翻页预览及按钮/拖拽排序，并已在个人资料与用户管理表单的圆形头像上传中落地，完成无障碍焦点治理、单测及纳入 CI 的 Playwright 真浏览器 E2E 覆盖。

### 待补齐能力

1. **省市区行政区划级联（`RegionCascader`）**
   - 国内 B 端地址表单刚需，采用按需加载的离线 JSON 行政区划数据，兼顾气隙内网环境。
2. **单号复制与脱敏展示组件（`CopyText` / `SensitiveText`）**
   - 用于订单号、外部单号、应用密钥、手机号等高频表格列与详情页即插即用。

---

## 五、下一步落地优先级与边界克制

### 推荐优先级（Next Top 5）

1. **角色复制 + 临时授权（有效期）/ 敏感字段脱敏**：在已上线的「权限视图 + 对比矩阵」基础上补全权限全生命周期运维。
2. **前端 `RegionCascader` + `CopyText` / `SensitiveText`**：补齐剩余两个通用业务展示/地址输入组件。
3. **`dotnet new tenon-app` 多卫星包开关 / 全栈脚手架**：补齐 `--workflow` / `--excel` / `--redis` / `--s3` 与前端模板联动，压缩新用户的首次上手时间。
4. **`TenonAdmin.Observability.OpenTelemetry` 可观测性卫星包**：打通生产链路/慢 SQL 标准化导出。
5. **飞书外部登录（`TenonAdmin.Auth.Feishu`）与群机器人告警 / 短信卫星包**：补齐国内协同通知与外部身份生态。

### 继续坚持不做的边界（避免复杂度回潮）

与 [refinement-ledger.md](./refinement-ledger.md) 的克制原则保持一致：
- 不做重型低代码表单/页面/大屏拖拽器；
- 不把第三方对象存储/短信/监控 SDK 引进核心四包；
- 不做纯前端安全表演性质的锁屏；
- 不做破坏单库简单性的全自动跨库多租户路由（继续保留「机构树根 = 租户」与 `AdditionalDatabases` 多库显式访问）。
