import { describe, it, expect } from 'vitest'
import {
  blankForm, buildRoleAssignments, canDelete, canEdit, canReset, canRevealSensitive, canToggleEnabled,
  detailToForm, hasSecondaryOrgConflict, normalizeSecondaryOrgs, toAddInput, toUpdateInput,
  type UserForm,
} from './userForm'
import type { UserDetail } from '@/types/api'

const filled: UserForm = {
  account: 'alice', password: 's3cret', name: 'Alice', nickname: 'A', phone: '13800000000', tel: '010-12345678-02', email: 'a@b.com',
  gender: 'M', enabled: true, remark: '外派驻场', forceTotp: true, totpEnabled: false, sensitiveMasked: false,
  secondaryOrgs: [], roleIds: [1, 2], roleExpiries: {},
  orgId: 7, positionId: 3, directorId: 9, avatar: 'a.png',
}

describe('toAddInput 空值语义', () => {
  it('password 留空 → 省略字段(undefined,非 null):否则后端把 null 当"设空口令",建出登不进去的号', () => {
    const r = toAddInput({ ...filled, password: '' })
    expect(r.password).toBeUndefined()
    expect(r.password).not.toBeNull() // 钉死 `|| undefined` 被改成 `|| null`
  })
  it('password 有值 → 原样带上', () => {
    expect(toAddInput({ ...filled, password: 'x' }).password).toBe('x')
  })
  it('可空文本留空 → null(显式置空),不是 undefined', () => {
    const r = toAddInput({ ...filled, nickname: '', phone: '', tel: '', email: '', remark: '   ' })
    expect(r.nickname).toBeNull()
    expect(r.phone).toBeNull()
    expect(r.tel).toBeNull()
    expect(r.email).toBeNull()
    expect(r.remark).toBeNull()
    expect(r.nickname).not.toBeUndefined() // 钉死 nickname 被改成 `|| undefined`
  })
  it('roleIds / enabled / forceTotp / gender / tel / remark 原样透传', () => {
    const r = toAddInput({ ...filled, roleIds: [5, 6], enabled: false, forceTotp: true, gender: 'F', remark: '  主联系人  ' })
    expect(r.roleIds).toEqual([5, 6])
    expect(r.enabled).toBe(false)
    expect(r.forceTotp).toBe(true)
    expect(r.gender).toBe('F')
    expect(r.tel).toBe('010-12345678-02')
    expect(r.remark).toBe('主联系人')
  })
})

describe('toUpdateInput 全量替换:透传字段不能丢', () => {
  it('orgId/positionId/directorId/avatar/forceTotp 原样回送(本页无编辑控件但必须带回,否则被后端置空 = 数据丢失)', () => {
    const r = toUpdateInput(filled)
    expect(r.orgId).toBe(7)
    expect(r.positionId).toBe(3)
    expect(r.directorId).toBe(9)
    expect(r.avatar).toBe('a.png')
    expect(r.remark).toBe('外派驻场')
    expect(r.forceTotp).toBe(true)
  })
  it('不含 account/password(更新入参无此两项)', () => {
    const r = toUpdateInput(filled) as unknown as Record<string, unknown>
    expect('account' in r).toBe(false)
    expect('password' in r).toBe(false)
  })
})

describe('detailToForm 回显', () => {
  const detail: UserDetail = {
    id: 1, account: 'bob', name: 'Bob', nickname: null, phone: null, email: null,
    gender: null, avatar: 'x.png', orgId: 5, positionId: null, directorId: null,
    enabled: false, isSuperAdmin: false, forceTotp: true, totpEnabled: true,
    roleIds: [3], createTime: '2026-01-01',
  }
  it('可空文本 null → 空串(绑 input);password 永远空串;透传字段带出', () => {
    const f = detailToForm(detail)
    expect(f.password).toBe('')
    expect(f.nickname).toBe('')
    expect(f.phone).toBe('')
    expect(f.tel).toBe('')
    expect(f.remark).toBe('')
    expect(f.gender).toBeNull() // gender 保持可空(select 而非 input)
    expect(f.avatar).toBe('x.png')
    expect(f.orgId).toBe(5)
    expect(f.roleIds).toEqual([3])
    expect(f.enabled).toBe(false)
    expect(f.forceTotp).toBe(true)
    expect(f.totpEnabled).toBe(true)
  })
  it('roleIds 缺省 → 空数组(不是 undefined)', () => {
    const f = detailToForm({ ...detail, roleIds: undefined as unknown as number[] })
    expect(f.roleIds).toEqual([])
  })
  it('roleAssignments 回显永久与临时授权，并保留大雪花字符串 Id', () => {
    const bigId = '9007199254740993'
    const f = detailToForm({
      ...detail,
      roleIds: [3, bigId],
      roleAssignments: [
        { roleId: 3, expiresAt: null },
        { roleId: bigId, expiresAt: '2027-03-01T00:00:00.000Z' },
      ],
    })
    expect(f.roleExpiries['3']).toBeNull()
    expect(f.roleExpiries[bigId]).toBe('2027-03-01T00:00:00.000Z')
  })
})

describe('buildRoleAssignments 临时角色分配裁剪与透传', () => {
  it('剔除已取消勾选的角色残留期限，并同步写入 add / update 入参', () => {
    const bigId = '9007199254740995'
    const form: UserForm = {
      ...filled,
      roleIds: [1, bigId],
      roleExpiries: { '1': null, [bigId]: '2027-08-01T08:00:00.000Z', '999': '2027-09-01T00:00:00.000Z' },
    }
    expect(buildRoleAssignments(form.roleIds, form.roleExpiries)).toEqual([
      { roleId: 1, expiresAt: null },
      { roleId: bigId, expiresAt: '2027-08-01T08:00:00.000Z' },
    ])
    expect(toAddInput(form).roleAssignments).toEqual([
      { roleId: 1, expiresAt: null },
      { roleId: bigId, expiresAt: '2027-08-01T08:00:00.000Z' },
    ])
    expect(toUpdateInput(form).roleAssignments).toEqual([
      { roleId: 1, expiresAt: null },
      { roleId: bigId, expiresAt: '2027-08-01T08:00:00.000Z' },
    ])
  })
})

describe('行内动作判据:超管自锁保护', () => {
  const yes = () => true
  const no = () => false
  it('canDelete:超管一律 false(即便有删除权限),普通用户看权限码', () => {
    expect(canDelete({ isSuperAdmin: true }, yes)).toBe(false)
    expect(canDelete({ isSuperAdmin: false }, yes)).toBe(true)
    expect(canDelete({ isSuperAdmin: false }, no)).toBe(false)
  })
  it('canToggleEnabled:超管一律 false(防停用自锁),普通用户看权限码', () => {
    expect(canToggleEnabled({ isSuperAdmin: true }, yes)).toBe(false)
    expect(canToggleEnabled({ isSuperAdmin: false }, yes)).toBe(true)
    expect(canToggleEnabled({ isSuperAdmin: false }, no)).toBe(false)
  })
  it('canEdit / canReset / canRevealSensitive 看对应权限码', () => {
    expect(canEdit({ isSuperAdmin: true }, yes)).toBe(true)
    expect(canReset({ isSuperAdmin: true }, yes)).toBe(true)
    expect(canRevealSensitive(yes)).toBe(true)
    expect(canEdit({ isSuperAdmin: false }, no)).toBe(false)
    expect(canReset({ isSuperAdmin: false }, no)).toBe(false)
    expect(canRevealSensitive(no)).toBe(false)
  })
})

describe('sensitiveMasked 回显与透传隔离', () => {
  it('detailToForm 回显 sensitiveMasked 且 toUpdateInput 置 preserveSensitiveFields=true 并清空掩码回传', () => {
    expect(blankForm().sensitiveMasked).toBe(false)
    const f = detailToForm({
      id: 1, account: 'bob', name: 'Bob', phone: '138****8000', tel: '010****5678', email: 'al***@example.com',
      enabled: true, isSuperAdmin: false, roleIds: [], sensitiveMasked: true,
    })
    expect(f.sensitiveMasked).toBe(true)
    const input = toUpdateInput(f)
    expect('sensitiveMasked' in input).toBe(false)
    expect(input.preserveSensitiveFields).toBe(true)
    expect(input.phone).toBeNull()
    expect(f.tel).toBe('010****5678')
    expect(input.tel).toBeUndefined()
    expect(toUpdateInput({ ...f, sensitiveMasked: false, tel: '' }).tel).toBeNull()
    expect(input.email).toBeNull()
    expect(toUpdateInput({ ...f, sensitiveMasked: false, phone: '13900139000' }).preserveSensitiveFields).toBe(false)
  })
})

describe('secondaryOrgs 兼职部门归并与冲突判定', () => {
  it('detailToForm 回显 secondaryOrgs 并支持大雪花字符串 Id', () => {
    const bigSecOrg = '9007199254740993'
    const bigPos = '9007199254740999'
    const f = detailToForm({
      id: 1,
      account: 'bob',
      name: 'Bob',
      enabled: true,
      isSuperAdmin: false,
      roleIds: [],
      secondaryOrgs: [{ orgId: bigSecOrg, orgName: '分部', positionId: bigPos, positionName: '负责人' }],
    })
    expect(f.secondaryOrgs).toEqual([{ orgId: bigSecOrg, positionId: bigPos }])
    expect(toUpdateInput(f).secondaryOrgs).toEqual([{ orgId: bigSecOrg, positionId: bigPos }])
  })

  it('hasSecondaryOrgConflict 识别与主机构相同及彼此重复的兼职机构', () => {
    const bigOrg = '9007199254740993'
    expect(hasSecondaryOrgConflict([{ orgId: '9007199254740993', positionId: null }], bigOrg)).toBe(true)
    expect(
      hasSecondaryOrgConflict(
        [
          { orgId: '9007199254740994', positionId: null },
          { orgId: '9007199254740994', positionId: 2 },
        ],
        bigOrg,
      ),
    ).toBe(true)
    expect(
      hasSecondaryOrgConflict(
        [
          { orgId: null, positionId: null },
          { orgId: '9007199254740994', positionId: null },
        ],
        bigOrg,
      ),
    ).toBe(false)
  })

  it('normalizeSecondaryOrgs 剔除空项、主机构与重复项，写入 toAddInput 与 toUpdateInput', () => {
    const normalized = normalizeSecondaryOrgs(
      [
        { orgId: null, positionId: 1 },
        { orgId: 7, positionId: 3 },
        { orgId: '9007199254740995', positionId: 11 },
        { orgId: '9007199254740995', positionId: 12 },
      ],
      7,
    )
    expect(normalized).toEqual([{ orgId: '9007199254740995', positionId: 11 }])
    expect(
      toAddInput({
        ...filled,
        secondaryOrgs: [{ orgId: '9007199254740995', positionId: null }],
      }).secondaryOrgs,
    ).toEqual([{ orgId: '9007199254740995', positionId: null }])
  })
})

describe('blankForm', () => {
  it('默认 enabled=true、forceTotp=false、空角色、透传字段全 null', () => {
    const b = blankForm()
    expect(b.enabled).toBe(true)
    expect(b.forceTotp).toBe(false)
    expect(b.totpEnabled).toBe(false)
    expect(b.roleIds).toEqual([])
    expect(b.orgId).toBeNull()
    expect(b.avatar).toBeNull()
    expect(b.password).toBe('')
  })
})
