import type { ApiId, UserRoleAssignment } from '@/types/api'

/**
 * 将 ApiId 统一规整为字符串 Map 键，禁止 Number()/parseInt() 转换导致大雪花 ID 精度丢失。
 */
export const roleIdKey = (id: ApiId): string => String(id)

/**
 * 将后端下发的 roleAssignments 还原为「roleId 字符串 -> 毫秒时间戳（null 表示永久有效）」映射。
 */
export function hydrateRoleExpiries(assignments?: readonly UserRoleAssignment[] | null): Record<string, number | null> {
  const result: Record<string, number | null> = {}
  if (!assignments) return result
  for (const item of assignments) {
    if (!item.expiresAt) {
      result[roleIdKey(item.roleId)] = null
      continue
    }
    const ms = Date.parse(item.expiresAt)
    result[roleIdKey(item.roleId)] = Number.isNaN(ms) ? null : ms
  }
  return result
}

/**
 * 根据当前勾选的 roleIds 与到期时间映射生成后端提交负载，自动剔除已被取消勾选的角色残留项。
 */
export function buildUserRoleAssignments(
  roleIds: readonly ApiId[],
  expiriesByKey: Readonly<Record<string, number | null | undefined>>,
): UserRoleAssignment[] {
  const seen = new Set<string>()
  const result: UserRoleAssignment[] = []
  for (const roleId of roleIds) {
    const key = roleIdKey(roleId)
    if (seen.has(key)) continue
    seen.add(key)
    const ts = expiriesByKey[key]
    result.push({
      roleId,
      expiresAt: typeof ts === 'number' && Number.isFinite(ts) ? new Date(ts).toISOString() : null,
    })
  }
  return result
}

/** 计算当前时间起 N 天后的毫秒时间戳（用于快捷有效期预设按钮）。 */
export function addDaysTimestamp(days: number, nowMs = Date.now()): number {
  return nowMs + days * 24 * 60 * 60 * 1000
}

/** 禁用今天之前的日历日期（用于 n-date-picker 的 is-date-disabled）。 */
export function isDateBeforeToday(ts: number, now = new Date()): boolean {
  const startOfToday = new Date(now.getFullYear(), now.getMonth(), now.getDate()).getTime()
  return ts < startOfToday
}

/** 按当前语言习惯格式化到期时间供关系图徽标展示。 */
export function formatExpiryDateTime(iso: string | null | undefined, locale?: string): string {
  if (!iso) return ''
  const ms = Date.parse(iso)
  if (Number.isNaN(ms)) return iso
  return new Date(ms).toLocaleString(locale || undefined, {
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
    hour12: false,
  })
}
