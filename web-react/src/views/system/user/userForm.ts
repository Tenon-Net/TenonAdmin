// 用户新增/编辑表单的**纯逻辑**:表单模型、空值语义映射、超管/权限判据。
// 抽出来是为了能被 userForm.spec 变异钉死 —— 页面 index.tsx 只做接线(弹窗/表格),
// 真正会静默出错的两处(空值语义、超管自锁保护)在这里,单测覆盖。
import type { AddUserInput, ApiId, UpdateUserInput, UserDetail, UserRoleAssignment, UserSecondaryOrgInput } from '@/types/api'

/** 将 ApiId 统一规整为字符串 Map 键，禁止 Number()/parseInt() 转换导致大雪花 ID 精度丢失。 */
export const roleIdKey = (id: ApiId): string => String(id)

export interface UserSecondaryOrgRow {
  orgId: ApiId | null
  positionId: ApiId | null
}

/**
 * 编辑弹窗的字段模型。账号/姓名/昵称/手机/座机/邮箱/性别/机构/职位/主管/角色/状态都有编辑控件;
 * `avatar` 无 Form 控件(受控 state 挂上传组件),save 时并回。模型必须涵盖**全部可写字段**:
 * 更新采用全量替换，座机按字段是否传入更新。
 */
export interface UserForm {
  account: string
  password: string
  name: string
  nickname: string
  phone: string
  tel: string
  email: string
  gender: string | null
  enabled: boolean
  remark: string
  forceTotp: boolean
  /** 只读回显;不写入 Update 入参 */
  totpEnabled: boolean
  /** 详情中的联系方式是否已脱敏(只读回显,不写入 Update 入参) */
  sensitiveMasked: boolean
  /** 兼职归属机构行（保存时剥离空行与主机构并写入 secondaryOrgs） */
  secondaryOrgs: UserSecondaryOrgRow[]
  roleIds: ApiId[]
  /** 按 String(roleId) 记录可选 UTC 到期时间（ISO 字符串或 null）；save 时裁剪为当前所选 roleIds 并转为 roleAssignments */
  roleExpiries: Record<string, string | null>
  orgId: ApiId | null
  positionId: ApiId | null
  directorId: ApiId | null
  // 无 Form 控件(受控 state 挂上传组件),save 时并回;仍进模型防全量替换清空
  avatar: string | null
}

export const blankForm = (): UserForm => ({
  account: '', password: '', name: '', nickname: '', phone: '', tel: '', email: '',
  gender: null, enabled: true, remark: '', forceTotp: false, totpEnabled: false, sensitiveMasked: false,
  secondaryOrgs: [], roleIds: [], roleExpiries: {},
  orgId: null, positionId: null, directorId: null, avatar: null,
})

/** 判断兼职机构列表中是否存在与主机构重复或彼此重复的项（按 String(id) 比对）。 */
export function hasSecondaryOrgConflict(
  rows: readonly UserSecondaryOrgRow[],
  primaryOrgId: ApiId | null | undefined,
): boolean {
  const seen = new Set<string>()
  const primaryKey = primaryOrgId != null ? roleIdKey(primaryOrgId) : null
  for (const row of rows) {
    if (row.orgId == null) continue
    const key = roleIdKey(row.orgId)
    if ((primaryKey !== null && key === primaryKey) || seen.has(key))
      return true
    seen.add(key)
  }
  return false
}

/** 归一兼职机构行：剔除空机构、与主属机构重复及重复出现的项，返回传给后端的入参。 */
export function normalizeSecondaryOrgs(
  rows: readonly UserSecondaryOrgRow[],
  primaryOrgId: ApiId | null | undefined,
): UserSecondaryOrgInput[] {
  const seen = new Set<string>()
  const primaryKey = primaryOrgId != null ? roleIdKey(primaryOrgId) : null
  const result: UserSecondaryOrgInput[] = []
  for (const row of rows) {
    if (row.orgId == null) continue
    const key = roleIdKey(row.orgId)
    if ((primaryKey !== null && key === primaryKey) || seen.has(key)) continue
    seen.add(key)
    result.push({ orgId: row.orgId, positionId: row.positionId ?? null })
  }
  return result
}

function hydrateRoleExpiries(assignments?: readonly UserRoleAssignment[] | null): Record<string, string | null> {
  const result: Record<string, string | null> = {}
  if (!assignments) return result
  for (const item of assignments)
    result[roleIdKey(item.roleId)] = item.expiresAt ?? null
  return result
}

export function buildRoleAssignments(
  roleIds: readonly ApiId[],
  roleExpiries: Readonly<Record<string, string | null | undefined>>,
): UserRoleAssignment[] {
  const seen = new Set<string>()
  const result: UserRoleAssignment[] = []
  for (const roleId of roleIds) {
    const key = roleIdKey(roleId)
    if (seen.has(key)) continue
    seen.add(key)
    result.push({ roleId, expiresAt: roleExpiries[key] || null })
  }
  return result
}

/** detail → 编辑回显。password 永远空(编辑不改密,改密走专用重置端点);可空文本 null → '' 便于绑 input。 */
export function detailToForm(d: UserDetail): UserForm {
  return {
    account: d.account,
    password: '',
    name: d.name,
    nickname: d.nickname ?? '',
    phone: d.phone ?? '',
    tel: d.tel ?? '',
    email: d.email ?? '',
    gender: d.gender ?? null,
    enabled: d.enabled,
    remark: d.remark ?? '',
    forceTotp: !!d.forceTotp,
    totpEnabled: !!d.totpEnabled,
    sensitiveMasked: !!d.sensitiveMasked,
    secondaryOrgs: (d.secondaryOrgs ?? []).map((item) => ({
      orgId: item.orgId,
      positionId: item.positionId ?? null,
    })),
    roleIds: d.roleIds ?? [],
    roleExpiries: hydrateRoleExpiries(d.roleAssignments),
    orgId: d.orgId ?? null,
    positionId: d.positionId ?? null,
    directorId: d.directorId ?? null,
    avatar: d.avatar ?? null,
  }
}

/**
 * 新增入参。**两种空值语义不同,别统一**:
 *   - password 留空 → `undefined`(**省略字段**)→ 后端生成随机强口令(经出参回传,当场展示一次)。
 *     若写成 `|| null` 会把 null 当"显式设空口令"送过去,建出无法登录的号。
 *   - 其余可空文本留空 → `null`(**显式置空**),与后端"缺字段即置空"一致。
 */
export function toAddInput(f: UserForm): AddUserInput {
  return {
    account: f.account,
    password: f.password || undefined,
    name: f.name,
    nickname: f.nickname || null,
    phone: f.phone || null,
    tel: f.tel.trim() || null,
    email: f.email || null,
    gender: f.gender,
    avatar: f.avatar,
    orgId: f.orgId,
    positionId: f.positionId,
    directorId: f.directorId,
    enabled: f.enabled,
    remark: f.remark.trim() || null,
    forceTotp: f.forceTotp,
    roleIds: f.roleIds,
    roleAssignments: buildRoleAssignments(f.roleIds, f.roleExpiries),
    secondaryOrgs: normalizeSecondaryOrgs(f.secondaryOrgs, f.orgId),
  }
}

/** 脱敏只读态省略座机，显式传 preserveSensitiveFields=true 保留原联系方式。 */
export function toUpdateInput(f: UserForm): UpdateUserInput {
  return {
    name: f.name,
    nickname: f.nickname || null,
    phone: f.sensitiveMasked ? null : f.phone || null,
    tel: f.sensitiveMasked ? undefined : f.tel.trim() || null,
    email: f.sensitiveMasked ? null : f.email || null,
    gender: f.gender,
    avatar: f.avatar,
    orgId: f.orgId,
    positionId: f.positionId,
    directorId: f.directorId,
    enabled: f.enabled,
    remark: f.remark.trim() || null,
    forceTotp: f.forceTotp,
    preserveSensitiveFields: f.sensitiveMasked,
    roleIds: f.roleIds,
    roleAssignments: buildRoleAssignments(f.roleIds, f.roleExpiries),
    secondaryOrgs: normalizeSecondaryOrgs(f.secondaryOrgs, f.orgId),
  }
}

// ── 行内动作判据 ──────────────────────────────────────────────
// 超管行禁删/禁停用是**自锁保护**(停了就没法从 UI 恢复,后端也会拒),不是样式;和权限码判据合成一个谓词,
// 这样列渲染只问"能不能",判据本身在这里被单测钉住。has = authStore.hasPerm。

// 编辑/重置不受自锁保护(超管也能改自己),签名仍收行参保持四个判据统一调用形态;行未用故 _r。
export const canEdit = (_r: { isSuperAdmin: boolean }, has: (c: string) => boolean) =>
  has('PUT:/api/v1/sys/user/{id}')

export const canReset = (_r: { isSuperAdmin: boolean }, has: (c: string) => boolean) =>
  has('PUT:/api/v1/sys/user/{id}/password')

/** 删除:超管行一律不可(自锁保护),叠加删除权限码。 */
export const canDelete = (r: { isSuperAdmin: boolean }, has: (c: string) => boolean) =>
  !r.isSuperAdmin && has('DELETE:/api/v1/sys/user/{id}')

/** 启停:超管行一律不可(自锁保护),叠加启停权限码。 */
export const canToggleEnabled = (r: { isSuperAdmin: boolean }, has: (c: string) => boolean) =>
  !r.isSuperAdmin && has('PUT:/api/v1/sys/user/{id}/enabled')

/** 列表/详情敏感字段按需揭敏权限判据。 */
export const canRevealSensitive = (has: (c: string) => boolean) =>
  has('GET:/api/v1/sys/user/{id}/sensitive')
