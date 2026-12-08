import { describe, expect, it } from 'vitest'
import {
  addDaysTimestamp,
  buildUserRoleAssignments,
  hydrateRoleExpiries,
  isDateBeforeToday,
} from './roleAssignments'

describe('roleAssignments 工具函数', () => {
  it('hydrateRoleExpiries 回显永久与临时授权，并保留大雪花字符串 Id 键', () => {
    const bigRoleId = '9007199254740993'
    const iso = '2027-01-15T08:30:00.000Z'
    const map = hydrateRoleExpiries([
      { roleId: 2, expiresAt: null },
      { roleId: bigRoleId, expiresAt: iso },
    ])
    expect(map['2']).toBeNull()
    expect(map[bigRoleId]).toBe(Date.parse(iso))
  })

  it('buildUserRoleAssignments 剔除已取消勾选的角色并序列化 ISO 到期时间', () => {
    const ts = Date.parse('2027-06-01T12:00:00.000Z')
    const bigRoleId = '9007199254740995'
    const result = buildUserRoleAssignments([1, bigRoleId, 1], {
      '1': null,
      [bigRoleId]: ts,
      '99': ts,
    })
    expect(result).toEqual([
      { roleId: 1, expiresAt: null },
      { roleId: bigRoleId, expiresAt: '2027-06-01T12:00:00.000Z' },
    ])
  })

  it('addDaysTimestamp 与 isDateBeforeToday 计算边界准确', () => {
    const now = new Date(2026, 5, 10, 14, 30, 0)
    expect(addDaysTimestamp(7, now.getTime())).toBe(now.getTime() + 7 * 86400 * 1000)
    expect(isDateBeforeToday(new Date(2026, 5, 9, 23, 59, 59).getTime(), now)).toBe(true)
    expect(isDateBeforeToday(new Date(2026, 5, 10, 0, 0, 0).getTime(), now)).toBe(false)
  })
})
