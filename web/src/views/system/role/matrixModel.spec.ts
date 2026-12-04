import { describe, expect, it } from 'vitest'
import { MenuType } from '@/types/menu'
import type { InsightMenuNode, InsightRoleSummary } from '@/types/api'
import {
  buildMatrixRelationIndex,
  buildMatrixRows,
  collectExpandableMatrixKeys,
  computeMatrixChanges,
  filterVisibleRoles,
  resolveDefaultSelectedRoleKeys,
  toggleMatrixCell,
} from './matrixModel'

const menus: InsightMenuNode[] = [
  { id: 10, parentId: 0, moduleId: 1, type: MenuType.Catalog, title: '组织管理', permission: '', sort: 1, enabled: true, visible: true, isHighSensitivity: false, grantingRoleCount: 2 },
  { id: 15, parentId: 10, moduleId: 1, type: MenuType.Menu, title: '用户管理', permission: '', sort: 1, enabled: true, visible: true, isHighSensitivity: false, grantingRoleCount: 2 },
  { id: 11, parentId: 15, moduleId: 1, type: MenuType.Button, title: '用户-分页', permission: 'GET:/api/v1/sys/user/page', sort: 1, enabled: true, visible: true, isHighSensitivity: false, grantingRoleCount: 2 },
  { id: 12, parentId: 15, moduleId: 1, type: MenuType.Button, title: '用户-新增', permission: 'POST:/api/v1/sys/user', sort: 2, enabled: true, visible: true, isHighSensitivity: true, grantingRoleCount: 1 },
]

const roles: InsightRoleSummary[] = [
  { id: 1, name: '管理员', code: 'admin', sort: 1, enabled: true, customOrgIds: [], menuIds: [10, 15, 11, 12], exclusiveMenuCount: 1, holderCount: 1, activeHolderCount: 1 },
  { id: 2, name: '只读员', code: 'viewer', sort: 2, enabled: true, customOrgIds: [], menuIds: [10, 15, 11], exclusiveMenuCount: 0, holderCount: 2, activeHolderCount: 2 },
]

describe('role matrix model', () => {
  it('cascades parent/child check and uncheck correctly', () => {
    const idx = buildMatrixRelationIndex(menus)
    const added = toggleMatrixCell(new Set(), '15', true, idx)
    expect([...added].sort()).toEqual(['10', '11', '12', '15'])

    // 取消该目录下最后一个页面时，会自动裁剪空目录 10
    const removed = toggleMatrixCell(added, '15', false, idx)
    expect([...removed]).toEqual([])

    // 仅取消页面下的全部按钮时，保留页面 15 与目录 10 的访问权
    const withoutBtn1 = toggleMatrixCell(added, '11', false, idx)
    const withoutBothBtns = toggleMatrixCell(withoutBtn1, '12', false, idx)
    expect([...withoutBothBtns].sort()).toEqual(['10', '15'])
  })

  it('keeps parent catalog when sibling page remains checked and collects accurate expandable keys', () => {
    const extendedMenus: InsightMenuNode[] = [
      ...menus,
      { id: 16, parentId: 10, moduleId: 1, type: MenuType.Menu, title: '部门管理', permission: '', sort: 2, enabled: true, visible: true, isHighSensitivity: false, grantingRoleCount: 1 },
      { id: 20, parentId: 0, moduleId: 2, type: MenuType.Menu, title: '独立工作台', permission: '', sort: 1, enabled: true, visible: true, isHighSensitivity: false, grantingRoleCount: 1 },
    ]
    const idx = buildMatrixRelationIndex(extendedMenus)
    const bothPages = toggleMatrixCell(toggleMatrixCell(new Set(), '15', true, idx), '16', true, idx)
    const afterUncheck15 = toggleMatrixCell(bothPages, '15', false, idx)
    expect([...afterUncheck15].sort()).toEqual(['10', '16'])

    // 叶子页面（部门管理 16、工作台 20）没有子节点，不应纳入可折叠键；同时按模块过滤生效
    const allExpandable = collectExpandableMatrixKeys({
      menus: extendedMenus,
      roles,
      draftByRole: new Map(),
      moduleFilter: '__all__',
      keyword: '',
      onlyDiff: false,
    })
    expect([...allExpandable].sort()).toEqual(['10', '15'])

    const mod2Expandable = collectExpandableMatrixKeys({
      menus: extendedMenus,
      roles,
      draftByRole: new Map(),
      moduleFilter: '2',
      keyword: '',
      onlyDiff: false,
    })
    expect([...mod2Expandable]).toEqual([])
  })

  it('filters only differing rows while preserving parent ancestors', () => {
    const draft = new Map<string, Set<string>>([
      ['1', new Set(['10', '15', '11', '12'])],
      ['2', new Set(['10', '15', '11'])],
    ])
    const rows = buildMatrixRows({
      menus,
      roles,
      draftByRole: draft,
      moduleFilter: '__all__',
      keyword: '',
      onlyDiff: true,
      collapsedKeys: new Set(),
    })
    // 仅 12 存在差异，但祖先 10 -> 15 作为结构脚手架保留；相同项 11 被隐藏
    expect(rows.map((r) => r.menu.id)).toEqual([10, 15, 12])
  })

  it('computes changed roles and preserves original ApiId values', () => {
    const bigMenu: InsightMenuNode = { ...menus[3]!, id: '9007199254740999' }
    const init = new Map<string, Set<string>>([
      ['1', new Set(['10', '15', '11', '9007199254740999'])],
      ['2', new Set(['10', '15', '11'])],
    ])
    const draft = new Map<string, Set<string>>([
      ['1', new Set(['10', '15', '11', '9007199254740999'])],
      ['2', new Set(['10', '15', '11', '9007199254740999'])],
    ])
    const res = computeMatrixChanges(roles, [...menus.slice(0, 3), bigMenu], init, draft)
    expect(res.changedCellCount).toBe(1)
    expect(res.items).toHaveLength(1)
    expect(res.items[0]!.roleId).toBe(2)
    expect(res.items[0]!.menuIds).toContain('9007199254740999')
  })

  it('limits default columns when many roles exist and preserves selected order', () => {
    const many: InsightRoleSummary[] = Array.from({ length: 12 }, (_, i) => ({
      id: i + 1,
      name: `角色${i + 1}`,
      code: `r${i + 1}`,
      sort: i + 1,
      enabled: i !== 0,
      customOrgIds: [],
      menuIds: [],
      exclusiveMenuCount: 0,
      holderCount: 0,
      activeHolderCount: 0,
    }))

    // <= 8 全选
    expect(resolveDefaultSelectedRoleKeys(many.slice(0, 6))).toEqual(['1', '2', '3', '4', '5', '6'])
    // > 8 优先选启用角色，默认取前 6 个（跳过停用的 id=1）
    expect(resolveDefaultSelectedRoleKeys(many)).toEqual(['2', '3', '4', '5', '6', '7'])

    const ordered = filterVisibleRoles(many, ['9', '3'])
    expect(ordered.map((r) => r.id)).toEqual([9, 3])
  })
})
