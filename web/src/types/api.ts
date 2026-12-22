// 接口出参领域类型(与后端 DTO 对齐)。API 层用它标注 unwrap<T> 的返回,视图直接消费。
import type { components } from '@/api/schema'
import type { AppModule } from './menu'

/** 后端 long 标识：安全范围内为 JSON number，超出时为十进制 string。 */
export type ApiId = number | string

/** 登录/刷新出参(后端 LoginOutput)。 */
export interface LoginOutput {
  accessToken: string
  expiresAt: string
  refreshToken: string
  refreshExpiresAt: string
  userId: ApiId
  account: string
  name: string
  /** 是否需强制改密(管理员建号/重置后首登为 true)。 */
  mustChangePassword: boolean
  /**
   * 会话交付模式(Level3 扩展,可选)。
   * - `body`:刷新令牌在 JSON 体(非 Level3 默认,前端 localStorage 持久化)
   * - `cookie`:刷新令牌在 HttpOnly Cookie,access 仅内存
   * 旧后端/未 regen 的 schema 可能缺此字段,前端用 refreshToken 空串 + csrfRequired 兜底判定。
   */
  sessionMode?: 'body' | 'cookie' | string | null
  /**
   * 是否要求双提交 CSRF(`X-Tenon-CSRF` + `tenon_csrf` Cookie)。
   * Level3 cookie 会话为 true;非 Level3 为 false/缺省。
   */
  csrfRequired?: boolean | null
  /** 是否超管;前端据此在 profile 接口故障时仍能正确 fail-open v-auth。 */
  isSuperAdmin?: boolean
}

/** 我的应用列表(后端 MyModulesOutput)。 */
export interface MyModulesOutput {
  modules: AppModule[]
  defaultModuleId?: ApiId | null
}

/** 个人资料(后端 UserProfile)。 */
export interface UserProfile {
  id: ApiId
  account: string
  name: string
  orgId?: ApiId | null
  positionId?: ApiId | null
  /** 机构名称(未分配/已删则 null) */
  orgName?: string | null
  /** 职位名称(未分配/已删则 null) */
  positionName?: string | null
  nickname?: string | null
  phone?: string | null
  email?: string | null
  /** 性别:字典 gender 的项 Value("1"男/"2"女/"0"未知) */
  gender?: string | null
  /** 头像(文件签名直链 ViewUrl,直接进 img) */
  avatar?: string | null
  isSuperAdmin: boolean
  /** 宿主启用 MCP 时才显示授权管理入口。 */
  mcpEnabled?: boolean
}

/** 我的会话项(后端 MySessionItem;个人视角,isCurrent 标记本次请求所用会话)。 */
export interface MySessionItem {
  sessionId: string
  ip?: string | null
  userAgent?: string | null
  loginTime: string
  expiresAt: string
  isCurrent: boolean
}

/** 后端统一分页结果 PagedList<T>。 */
export interface PagedList<T> {
  current: number
  size: number
  total: number
  pages: number
  items: T[]
}

/** 用户兼职机构展示项(主属机构仍存于 orgId)。 */
export interface UserSecondaryOrg {
  orgId: ApiId
  orgName?: string | null
  positionId?: ApiId | null
  positionName?: string | null
}

/** 用户兼职机构写入项。 */
export interface UserSecondaryOrgInput {
  orgId: ApiId
  positionId?: ApiId | null
}

/** 用户列表项(后端 UserItem;刻意不含密码)。 */
export interface UserItem {
  id: ApiId
  account: string
  name: string
  nickname?: string | null
  phone?: string | null
  email?: string | null
  gender?: string | null
  avatar?: string | null
  orgId?: ApiId | null
  positionId?: ApiId | null
  directorId?: ApiId | null
  orgName?: string | null
  positionName?: string | null
  directorName?: string | null
  enabled: boolean
  remark?: string | null
  isSuperAdmin: boolean
  /** 管理员显式强制 TOTP(只能加严)。 */
  forceTotp?: boolean
  /** 是否已绑定 TOTP(只读)。 */
  totpEnabled?: boolean
  /** 兼职归属机构列表。 */
  secondaryOrgs?: UserSecondaryOrg[]
  createTime: string
}

/** 模块/应用管理行(后端 SysModule;列表全字段)。 */
export interface ModuleRow {
  id: ApiId
  code: string
  title: string
  icon?: string | null
  defaultRoute?: string | null
  /** 后端路由匹配前缀(如 sys/biz):菜单配按钮时权限路由下拉据此按应用软过滤;留空=不过滤。 */
  apiPrefix?: string | null
  sort: number
  enabled: boolean
  remark?: string | null
  createTime?: string
}

/** 工作台首页统计(后端 DashboardSummaryOutput)。趋势三条数组等长(近 7 日,含今天,无登录的日子为 0)。 */
export interface DashboardSummary {
  roles: number
  users: number
  perms: number
  onlineSessions: number
  trendDays: string[]
  trendLogins: number[]
  trendActiveUsers: number[]
}

/** 字典项消费投影(后端 SysDictItem;sort 归一为 number,甩掉 int64 序列化的 number|string 噪音)。 */
export interface DictItem {
  label: string
  value: string
  sort: number
  enabled: boolean
}

/** 模块新增/编辑入参(后端 ModuleInput)。 */
export interface ModuleInput {
  code: string
  title: string
  icon?: string | null
  defaultRoute?: string | null
  apiPrefix?: string | null
  sort: number
  enabled: boolean
  remark?: string | null
}

/** 系统配置行(后端 SysConfig;列表返回全字段,int64 收敛为 number)。 */
export interface SysConfig {
  id: ApiId
  configKey: string
  configValue?: string | null
  name: string
  groupCode?: string | null
  sort: number
  remark?: string | null
  createTime?: string
}

/** 配置新增/编辑入参(后端 ConfigInput;configKey 创建后不可改)。 */
export interface ConfigInput {
  configKey: string
  configValue?: string | null
  name: string
  groupCode?: string | null
  sort: number
  remark?: string | null
}

/** 字典类型行(后端 SysDictType;Code 创建后不可改)。int64 收敛为 number。 */
export interface SysDictType {
  id: ApiId
  code: string
  name: string
  sort: number
  enabled: boolean
  isSystem?: boolean
  remark?: string | null
  createTime?: string
}

/** 字典项行(后端 SysDictItem;管理端分页含停用项,带 id——区别于下拉投影 DictItem)。int64 收敛为 number。 */
export interface SysDictItem {
  id: ApiId
  dictTypeCode: string
  label: string
  value: string
  sort: number
  enabled: boolean
  isSystem?: boolean
  createTime?: string
}

/** 字典类型新增/编辑入参。编码创建后不可改，更新内置类型时须传现有编码。 */
export interface DictTypeInput {
  code: string
  name: string
  sort: number
  enabled: boolean
  remark?: string | null
}

/** 字典项新增/编辑入参(后端 DictItemInput;dictTypeCode = 当前类型,表单隐藏)。 */
export interface DictItemInput {
  dictTypeCode: string
  label: string
  value: string
  sort: number
  enabled: boolean
}

/** 文件记录行(后端 SysFile;列表返回,int64 收敛为 number)。 */
export interface SysFile {
  id: ApiId
  originalName: string
  storagePath: string
  extension: string
  contentType?: string | null
  sizeBytes: number
  createTime?: string
}

/** 上传出参(后端 FileUploadOutput)。 */
export interface FileUploadOutput {
  id: ApiId
  originalName: string
  /** 存储层相对路径。**别当 URL 用**:后端默认不静态托管上传目录,当 src 必然坏链。要展示图片用 viewUrl。 */
  storagePath: string
  sizeBytes: number
  /** 签名直链(匿名可取、不可伪造),可直接塞进 `<img src>`;后端签发,前端不自己拼。 */
  viewUrl?: string | null
}

/** 分片上传初始化出参(后端 ChunkInitOutput)。 */
export interface ChunkInitOutput {
  /** 秒传命中(同内容哈希已存在,无需再传)。 */
  uploaded: boolean
  /** 秒传命中时的既有文件。 */
  file?: FileUploadOutput | null
  /** 上传会话 Id(= 文件哈希);非秒传时返回。 */
  uploadId?: string | null
  /** 服务端已收到的分片下标(断点续传:跳过已传)。 */
  receivedIndexes: number[]
}

/** 在线会话行(后端 OnlineSessionItem;只读 + 强退按 sessionId)。int64 收敛为 number。 */
export interface OnlineSessionItem {
  sessionId: string
  userId: ApiId
  account: string
  ip?: string | null
  userAgent?: string | null
  loginTime?: string
  expiresAt?: string
}

/** 登录日志行(后端 SysLoginLog;只读,int64 收敛为 number)。 */
export interface SysLoginLog {
  id: ApiId
  account: string
  success: boolean
  resultCode: number
  userId?: ApiId | null
  name?: string | null
  ip?: string | null
  userAgent?: string | null
  createTime: string
}

/** 操作日志行(后端 SysOpLog;只读,分页项已含全字段,详情抽屉直接用行数据)。 */
export interface SysOpLog {
  id: ApiId
  title: string
  httpMethod: string
  path: string
  paramJson?: string | null
  resultCode: number
  success: boolean
  exceptionMessage?: string | null
  elapsedMs: number
  operatorId?: ApiId | null
  operatorName?: string | null
  ip?: string | null
  userAgent?: string | null
  createTime: string
}

/** 磁盘分区容量(后端 DiskInfo)。 */
export interface DiskInfo {
  name: string
  totalBytes: number
  freeBytes: number
}

/** 服务器运行快照(后端 ServerInfoOutput;进程/主机基础指标)。 */
export interface ServerInfoOutput {
  machineName: string
  osDescription: string
  frameworkDescription: string
  processArchitecture: string
  processorCount: number
  processUptimeSeconds: number
  processCpuPercent: number
  processWorkingSetBytes: number
  gcHeapBytes: number
  totalAvailableMemoryBytes: number
  threadCount: number
  disks: DiskInfo[]
}

/** 异常日志行(后端 SysExceptionLog;未捕获异常留痕,只读,分页项已含全字段)。 */
export interface SysExceptionLog {
  id: ApiId
  httpMethod: string
  path: string
  traceId?: string | null
  exceptionType: string
  message?: string | null
  stackTrace?: string | null
  operatorId?: ApiId | null
  operatorName?: string | null
  ip?: string | null
  userAgent?: string | null
  createTime: string
}

/** 机构行(后端 SysOrg;平铺,前端 buildTree)。int64 收敛为 number。 */
export interface SysOrg {
  id: ApiId
  parentId: ApiId
  name: string
  code: string
  category?: string | null
  sort: number
  enabled: boolean
  leaderUserId?: ApiId | null
  createTime?: string
}

/** 机构新增/编辑入参(后端 OrgInput;parentId 0=根,code 编辑禁用)。 */
export interface OrgInput {
  parentId: ApiId
  name: string
  code: string
  category?: string | null
  sort: number
  enabled: boolean
  leaderUserId?: ApiId | null
}

/** 职位行(后端 SysPosition)。int64 收敛为 number。 */
export interface SysPosition {
  id: ApiId
  name: string
  code: string
  sort: number
  enabled: boolean
  createTime?: string
}

/** 职位新增/编辑入参(后端 PositionInput;增改同一份字段,code 编辑禁用)。 */
export interface PositionInput {
  name: string
  code: string
  sort: number
  enabled: boolean
}

/** 角色行(后端 SysRole)。int64 收敛为 number。 */
export interface SysRole {
  id: ApiId
  name: string
  code: string
  sort: number
  enabled: boolean
  remark?: string | null
  isDelegatable?: boolean | null
  createTime?: string
}

/** 角色新增/编辑入参(后端 RoleInput;增改同一份字段,code 编辑禁用)。 */
export interface RoleInput {
  name: string
  code: string
  sort: number
  enabled: boolean
  remark?: string | null
  isDelegatable?: boolean | null
}

/** 复制角色入参（后端 RoleCopyInput）。 */
export interface RoleCopyInput {
  name?: string | null
  code?: string | null
  copyMenus?: boolean
  copyDataScope?: boolean
}

/** 用户-角色分配条目（支持可选 UTC 到期时间，null 表示永久有效）。 */
export interface UserRoleAssignment {
  roleId: ApiId
  expiresAt?: string | null
}

/** 角色-用户分配条目（支持可选 UTC 到期时间，null 表示永久有效）。 */
export interface RoleUserAssignment {
  userId: ApiId
  expiresAt?: string | null
}

/** 数据范围类型(后端 DataScopeType;存库为 int,枚举值须与后端一致)。 */
export enum DataScopeType {
  All = 1,
  Org = 2,
  OrgAndChildren = 3,
  Self = 4,
  Custom = 5,
}

/** 角色数据范围配置(后端 SysRoleDataScope;数据范围抽屉回显)。customOrgIds 逗号分隔。 */
export interface SysRoleDataScope {
  id: ApiId
  roleId: ApiId
  scopeType: DataScopeType
  customOrgIds: string
}

/** 新增用户入参(后端 AddUserInput;account 建后不可改,password 留空=系统生成随机强口令)。 */
export interface AddUserInput {
  account: string
  password?: string | null
  name: string
  nickname?: string | null
  phone?: string | null
  tel?: string | null
  email?: string | null
  gender?: string | null
  avatar?: string | null
  orgId?: ApiId | null
  positionId?: ApiId | null
  directorId?: ApiId | null
  enabled: boolean
  remark?: string | null
  /** 建号即强制 TOTP。 */
  forceTotp?: boolean
  roleIds: ApiId[]
  roleAssignments?: UserRoleAssignment[] | null
  secondaryOrgs?: UserSecondaryOrgInput[] | null
}

/** 新增用户出参(后端 AddUserOutput):新 Id + 实际生效的初始口令明文——留空口令时是随机生成的,不展示给管理员就没人知道。 */
export interface AddUserOutput {
  id: ApiId
  initialPassword: string
}

/** 一条可授权路由;生成契约已完整表达该 DTO,直接引用以消除双重真源。 */
export type PermissionRouteItem = components['schemas']['PermissionRouteItem']

/** 更新用户入参(后端 UpdateUserInput;无 account/password。roleIds 由 detail 原样带回避免清空)。 */
export interface UpdateUserInput {
  name: string
  nickname?: string | null
  phone?: string | null
  /** 省略保留原值，显式 null 清空。 */
  tel?: string | null
  /** 省略保留原值，显式 null 清空。 */
  remark?: string | null
  email?: string | null
  gender?: string | null
  avatar?: string | null
  orgId?: ApiId | null
  positionId?: ApiId | null
  directorId?: ApiId | null
  enabled: boolean
  forceTotp?: boolean
  preserveSensitiveFields?: boolean
  roleIds: ApiId[]
  roleAssignments?: UserRoleAssignment[] | null
  secondaryOrgs?: UserSecondaryOrgInput[] | null
}

/** 用户详情(后端 UserDetail;列表字段 + roleIds,编辑回显用)。 */
export interface UserDetail {
  id: ApiId
  account: string
  name: string
  nickname?: string | null
  phone?: string | null
  tel?: string | null
  email?: string | null
  gender?: string | null
  avatar?: string | null
  orgId?: ApiId | null
  positionId?: ApiId | null
  directorId?: ApiId | null
  enabled: boolean
  remark?: string | null
  isSuperAdmin: boolean
  forceTotp?: boolean
  totpEnabled?: boolean
  secondaryOrgs?: UserSecondaryOrg[]
  roleIds: ApiId[]
  roleAssignments?: UserRoleAssignment[]
  sensitiveMasked?: boolean
  createTime?: string
}

/** 用户敏感字段明文出参(按需受审计揭敏返回)。 */
export interface UserSensitiveOutput {
  id: ApiId
  phone?: string | null
  tel?: string | null
  email?: string | null
}

/** 通知类型(后端 NoticeType;存库 int,枚举值须与后端一致)。 */
export enum NoticeType {
  Notice = 1,
  Announcement = 2,
  Message = 3,
}

/** 接收范围(后端 ReceiverType;All=0 对全体广播,Role/User 定向)。 */
export enum ReceiverType {
  All = 0,
  Role = 1,
  User = 2,
}

/** 通知行(后端 SysNotice;管理端列表全字段,int64 收敛为 number)。 */
export interface SysNotice {
  id: ApiId
  title: string
  content?: string | null
  type: NoticeType
  createTime?: string
}

/** 我的通知项(后端 NoticeMineItem;含当前用户已读标记)。 */
export interface NoticeMineItem {
  id: ApiId
  title: string
  content?: string | null
  type: NoticeType
  publishTime: string
  isRead: boolean
}

/** 发布通知入参(后端 NoticePublishInput)。 */
export interface NoticePublishInput {
  title: string
  content?: string | null
  type: NoticeType
  /** 接收范围;缺省 All 广播全体。 */
  receiverType: ReceiverType
  /** 接收目标 Id(角色 Id 或用户 Id,取决于 receiverType);All 时忽略。 */
  receiverIds?: ApiId[]
}

// ── 导入 / 导出(excel-ledger §4.3;与后端 Core DTO 对齐) ──

/** 导入列声明。 */
export interface ImportColumn {
  key: string
  title: string
  required?: boolean
  dictTypeCode?: string | null
  hint?: string | null
  width?: number
}

/** 导出列声明(前端选列弹窗用;DefaultSelected 决定默认勾选)。 */
export interface ExportColumnDef {
  key: string
  title: string
  defaultSelected?: boolean
}

/** 单元格级错误:只带码与语义 msgKey,文案由前端 translateError(err) 渲染(设计 §13.2)。 */
export interface CellError {
  columnKey: string
  code: number
  msgKey?: string | null
  args?: Record<string, unknown> | null
}

/** 一行导入数据;单元格一律字符串。 */
export interface ImportRow {
  index: number
  cells: Record<string, string | null | undefined>
  errors: CellError[]
}

/** 预览 / 重验结果。 */
export interface ImportPreview {
  headers: string[]
  /** 表头文本 → 列 Key */
  mapping: Record<string, string>
  columns: ImportColumn[]
  rows: ImportRow[]
  total: number
  errorRows: number
  columnErrors: CellError[]
}

/** 重复处理策略(与后端 DuplicateStrategy 一致)。 */
export enum DuplicateStrategy {
  Skip = 0,
  Overwrite = 1,
  Error = 2,
}

/** 提交结果。 */
export interface ImportCommitResult {
  total: number
  inserted: number
  updated: number
  skipped: number
  failed: number
  failures: ImportRow[]
}

// ── 定时任务(scheduling-ledger §11;与后端 SysJob/SysJobLog/JobInput 对齐) ──

/** 载荷类型(后端 JobHandlerKind;存库 int)。 */
export enum JobHandlerKind {
  Compiled = 1,
  Http = 2,
  Sql = 3,
}

/** 触发类型(后端 JobTriggerKind)。 */
export enum JobTriggerKind {
  Cron = 1,
  Interval = 2,
  OneShot = 3,
}

/** 错过策略(后端 JobMisfireStrategy)。 */
export enum JobMisfireStrategy {
  Skip = 1,
  FireOnceNow = 2,
}

/** 并发模式(后端 JobConcurrencyMode;SerialSkip=上次未结束则跳过本次)。 */
export enum JobConcurrencyMode {
  SerialSkip = 1,
  Parallel = 2,
}

/** 任务状态(后端 JobStatus;无 Running 态——"正在运行"由未闭合执行记录推导)。 */
export enum JobStatus {
  Ready = 1,
  Paused = 2,
  Completed = 3,
  Panic = 4,
}

/** 单次执行结果(后端 JobRunStatus)。 */
export enum JobRunStatus {
  Running = 1,
  Success = 2,
  Failed = 3,
  Timeout = 4,
  Cancelled = 5,
  Skipped = 6,
}

/** 触发来源(后端 JobFireMode)。 */
export enum JobFireMode {
  Schedule = 1,
  Manual = 2,
  Misfire = 3,
  MissedSkipped = 4,
}

/** 执行记录留存策略(后端 JobLogMode)。 */
export enum JobLogMode {
  Always = 0,
  SkipWhenIdle = 1,
  FailureOnly = 2,
}

/** 任务行(后端 SysJob;page 返回整行,编辑表单直接用行数据回填)。 */
export interface SysJob {
  id: ApiId
  code: string
  name: string
  handlerKind: JobHandlerKind
  handlerName: string
  /** 属性包 JSON(Dictionary<string,string?> 字符串化;HTTP 的 headers 值读取时已被掩码)。 */
  propsJson?: string | null
  triggerKind: JobTriggerKind
  cronExpression?: string | null
  intervalSeconds?: number | null
  oneShotTime?: string | null
  startTime?: string | null
  endTime?: string | null
  misfireStrategy: JobMisfireStrategy
  concurrencyMode: JobConcurrencyMode
  logMode?: JobLogMode
  status: JobStatus
  nextRunTime?: string | null
  lastRunTime?: string | null
  numberOfRuns: number
  numberOfErrors: number
  consecutiveErrors: number
  timeoutSeconds: number
  retryCount: number
  retryIntervalSeconds: number
  failAlertThreshold: number
  alertByNotice: boolean
  alertEmails?: string | null
  isSystem: boolean
  remark?: string | null
  createTime?: string
}

/** 任务新增/编辑入参(后端 JobInput;code 仅新增时生效,更新被服务层忽略)。 */
export interface JobInput {
  code: string
  name: string
  handlerKind: JobHandlerKind
  /** 编译类填处理器标识;HTTP/SQL 由服务端固定填内置处理器名,传空即可。 */
  handlerName: string
  /** 属性包对象(非字符串!后端存成 propsJson;HTTP 的 headers 子键值对序列化成 JSON 字符串放 properties.headers)。 */
  properties?: Record<string, string> | null
  triggerKind: JobTriggerKind
  cronExpression?: string | null
  /** ≥5(<5 后端拒 47004)。 */
  intervalSeconds?: number | null
  oneShotTime?: string | null
  startTime?: string | null
  endTime?: string | null
  misfireStrategy: JobMisfireStrategy
  concurrencyMode: JobConcurrencyMode
  logMode?: JobLogMode
  timeoutSeconds: number
  retryCount: number
  retryIntervalSeconds: number
  failAlertThreshold: number
  alertByNotice: boolean
  alertEmails?: string | null
  remark?: string | null
}

/** 执行记录行(后端 SysJobLog;endTime 为空 = 运行中,同 fireInstanceId 聚合重试)。 */
export interface SysJobLog {
  id: ApiId
  jobId: ApiId
  jobName: string
  fireInstanceId: ApiId
  retryIndex: number
  fireMode: JobFireMode
  scheduledTime: string
  startTime: string
  endTime?: string | null
  runStatus: JobRunStatus
  elapsedMs: number
  nodeName: string
  killRequested: boolean
  messageText?: string | null
  errorText?: string | null
  createTime?: string
}

/** cron 预览结果(后端 CronPreviewOutput)。 */
export interface CronPreviewOutput {
  normalized: string
  occurrences: string[]
  /** 秒段等效每秒执行的告警(仅提示,不拦截)。 */
  everySecondWarning: boolean
}

/** 处理器清单(后端 JobHandlersOutput)。 */
export interface JobHandlersOutput {
  /** 已注册的编译类处理器名(IAdminJob.Name)。 */
  handlers: string[]
  /** SQL 载荷总闸(TenonAdmin:Jobs:Sql:Enabled);false 时前端禁选 SQL 并提示。 */
  sqlEnabled: boolean
}

/** 成败趋势的一天。 */
export interface JobTrendPoint {
  date: string
  success: number
  failed: number
}

/** 即将执行的一项。 */
export interface JobUpcomingItem {
  jobId: ApiId
  name: string
  nextRunTime: string
}

/** 集群节点一行(角色由与锁行比对得出)。 */
export interface JobNodeItem {
  nodeName: string
  hostName: string
  isLeader: boolean
  lastHeartbeat: string
  workerId: number
  pid: number
  isOnline?: boolean
}

/** 任务监控仪表盘(后端 JobDashboardOutput)。 */
export interface JobDashboard {
  todaySuccess: number
  todayFailed: number
  running: number
  totalJobs: number
  /** 按状态的任务数(键 = Ready/Paused/Completed/Panic)。 */
  statusCounts: Record<string, number>
  trend: JobTrendPoint[]
  upcoming: JobUpcomingItem[]
  nodes: JobNodeItem[]
}

/** 权限洞察可交互跳转实体 */
export interface InsightEntityRef {
  kind: 'user' | 'role' | 'menu' | string
  id: ApiId
  label: string
  subLabel?: string | null
  disabled: boolean
}

/** 结构化权限诊断卡片 */
export interface InsightDiagnosticCard {
  code: string
  severity: 'info' | 'warning' | 'danger' | 'success' | string
  count: number
  relatedEntities: InsightEntityRef[]
}

export interface InsightModuleNode {
  id: ApiId
  code: string
  title: string
  icon?: string | null
  sort: number
  enabled: boolean
}

export interface InsightMenuNode {
  id: ApiId
  parentId: ApiId
  moduleId?: ApiId | null
  type: number
  title: string
  permission: string
  path?: string | null
  icon?: string | null
  sort: number
  enabled: boolean
  visible: boolean
  isHighSensitivity: boolean
  grantingRoleCount: number
}

export interface InsightOrgNode {
  id: ApiId
  parentId: ApiId
  name: string
  code: string
  sort: number
  enabled: boolean
}

export interface InsightRoleSummary {
  id: ApiId
  name: string
  code: string
  sort: number
  enabled: boolean
  isDelegatable?: boolean | null
  remark?: string | null
  scopeType?: DataScopeType | null
  customOrgIds: ApiId[]
  menuIds: ApiId[]
  exclusiveMenuCount: number
  holderCount: number
  activeHolderCount: number
}

export interface InsightHealthSummary {
  unusedRoleIds: ApiId[]
  orphanMenuIds: ApiId[]
  buttonsWithoutPermissionIds: ApiId[]
  usersWithoutRoleCount: number
  overlapUsersCount: number
  highSensitivityMenuIds: ApiId[]
  superAdminCount: number
}

export interface PermissionInsightOverview {
  modules: InsightModuleNode[]
  menus: InsightMenuNode[]
  orgs: InsightOrgNode[]
  roles: InsightRoleSummary[]
  health: InsightHealthSummary
}

export interface InsightUserItem {
  id: ApiId
  account: string
  name: string
  orgId?: ApiId | null
  orgName?: string | null
  enabled: boolean
  isSuperAdmin: boolean
  activeRoleIds: ApiId[]
  disabledRoleIds: ApiId[]
}

export interface InsightUserRoleDetail {
  roleId: ApiId
  name: string
  code: string
  enabled: boolean
  isDelegatable?: boolean | null
  expiresAt?: string | null
  scopeType?: DataScopeType | null
  customOrgIds: ApiId[]
  grantedMenuIds: ApiId[]
  exclusiveMenuIds: ApiId[]
}

export interface InsightOrgScopeHit {
  orgId: ApiId
  sourceRoleIds: ApiId[]
  ruleKinds: string[]
}

export interface UserPermissionTrace {
  user: InsightUserItem
  roles: InsightUserRoleDetail[]
  effectiveMenuIds: ApiId[]
  assignedMenuIds: ApiId[]
  isScopeUnrestricted: boolean
  includeSelf: boolean
  visibleOrgIds: ApiId[]
  orgHits: InsightOrgScopeHit[]
  diagnostics: InsightDiagnosticCard[]
}

export interface RolePermissionTrace {
  role: InsightRoleSummary
  exclusiveMenuIds: ApiId[]
  holders: InsightUserItem[]
  totalHolderCount: number
  hiddenHolderCount: number
  diagnostics: InsightDiagnosticCard[]
}

export interface MenuPermissionTrace {
  menu: InsightMenuNode
  breadcrumb: string[]
  grantingRoles: InsightRoleSummary[]
  holders: InsightUserItem[]
  totalActiveHolderCount: number
  hiddenHolderCount: number
  superAdminCount: number
  diagnostics: InsightDiagnosticCard[]
}

export interface SetRoleMenusBatchItem {
  roleId: ApiId
  menuIds: ApiId[]
}
