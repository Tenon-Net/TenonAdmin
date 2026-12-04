import { describe, expect, it } from 'vitest'
import { MenuType } from '@/types/menu'
import { DataScopeType, type InsightMenuNode, type InsightModuleNode, type InsightOrgNode } from '@/types/api'
import {
  buildColoredOrgTree,
  buildEnabledActionMenuSet,
  buildFunctionalPermissionTree,
  buildMenuSelectorTree,
  buildQuickSearchOptions,
  buildRoleMenuGroups,
  computeHolderTruncation,
  countEffectiveRoleMenus,
  countHealthIssues,
  formatFocusQuery,
  isDynamicRoleDataScope,
  parseFocusQuery,
} from './insightModel'

const modules: InsightModuleNode[] = [
  { id: 1, code: 'system', title: '系统管理', sort: 1, enabled: true },
]

const menus: InsightMenuNode[] = [
  { id: 10, parentId: 0, moduleId: 1, type: MenuType.Catalog, title: '组织管理', permission: '', sort: 1, enabled: true, visible: true, isHighSensitivity: false, grantingRoleCount: 0 },
  { id: 15, parentId: 10, moduleId: 1, type: MenuType.Menu, title: '用户管理', permission: '', path: '/system/user', sort: 1, enabled: true, visible: true, isHighSensitivity: false, grantingRoleCount: 2 },
  { id: 11, parentId: 15, moduleId: 1, type: MenuType.Button, title: '用户-分页', permission: 'GET:/api/v1/sys/user/page', sort: 1, enabled: true, visible: true, isHighSensitivity: false, grantingRoleCount: 2 },
  { id: 130, parentId: 15, moduleId: 1, type: MenuType.Button, title: '用户-导出', permission: 'GET:/api/v1/sys/user/export', sort: 2, enabled: true, visible: true, isHighSensitivity: true, grantingRoleCount: 1 },
  { id: 2, parentId: 10, moduleId: 1, type: MenuType.Button, title: '连通性探针', permission: 'GET:/api/v1/ping', sort: 9, enabled: true, visible: true, isHighSensitivity: false, grantingRoleCount: 0 },
]

describe('permission-insight model', () => {
  it('preserves 64-bit snowflake string ids in focus query', () => {
    const big = parseFocusQuery('user:9007199254740995')
    expect(big).toEqual({ kind: 'user', id: '9007199254740995' })
    expect(formatFocusQuery(big!)).toBe('user:9007199254740995')
    expect(parseFocusQuery('role:42')).toEqual({ kind: 'role', id: 42 })
    expect(parseFocusQuery('bad:12')).toBeNull()
  })

  it('filters ungranted items by default and reveals them when showUngranted is true', () => {
    const baseInput = {
      modules,
      menus,
      grantedMenuIds: new Set(['15', '11']),
      exclusiveMenuIds: new Set(['11']),
      highlightedMenuIds: null,
      roleNamesByMenuId: new Map([
        ['15', ['审计员']],
        ['11', ['审计员']],
      ]),
      moduleFilter: '__all__',
      keyword: '',
      onlyHighlightedRole: false,
      unassignedLabel: '未分配',
    }

    const grantedOnly = buildFunctionalPermissionTree({ ...baseInput, showUngranted: false })
    expect(grantedOnly).toHaveLength(1)
    expect(grantedOnly[0]!.groups[0]!.pages[0]!.buttons.map((b) => b.menu.id)).toEqual([11])
    expect(grantedOnly[0]!.groups[0]!.pages[0]!.buttons[0]!.exclusive).toBe(true)

    const withDiff = buildFunctionalPermissionTree({ ...baseInput, showUngranted: true })
    expect(withDiff[0]!.groups[0]!.pages[0]!.buttons.map((b) => b.menu.id)).toEqual([11, 130])
    expect(withDiff[0]!.groups[0]!.pages[0]!.buttons[1]!.granted).toBe(false)
    expect(withDiff[0]!.groups[0]!.directButtons.map((b) => b.menu.id)).toEqual([2])
  })

  it('annotates org tree visibility with hit roles and rules', () => {
    const orgs: InsightOrgNode[] = [
      { id: 1, parentId: 0, name: '总部', code: 'hq', sort: 1, enabled: true },
      { id: 2, parentId: 1, name: '研发部', code: 'dev', sort: 1, enabled: true },
      { id: 3, parentId: 1, name: '财务部', code: 'fin', sort: 2, enabled: true },
    ]
    const tree = buildColoredOrgTree(
      orgs,
      new Map([['10', '研发主管']]),
      [{ orgId: 2, sourceRoleIds: [10], ruleKinds: ['Org'] }],
      false,
    )
    expect(tree[0]!.visible).toBe(false)
    expect(tree[0]!.children[0]!.visible).toBe(true)
    expect(tree[0]!.children[0]!.hitRoles).toEqual(['研发主管'])
    expect(tree[0]!.children[1]!.visible).toBe(false)
  })

  it('groups role grants by module and builds searchable menu selector tree', () => {
    const groups = buildRoleMenuGroups(modules, menus, new Set(['15', '11', '2']), '未分配')
    expect(groups).toHaveLength(1)
    expect(groups[0]!.pageCount).toBe(1)
    expect(groups[0]!.buttonCount).toBe(2)
    expect(groups[0]!.pages[0]!.buttons.map((b) => b.id)).toEqual([11])
    expect(groups[0]!.directButtons.map((b) => b.id)).toEqual([2])

    const selector = buildMenuSelectorTree(modules, menus, 'export', '未分配')
    expect(selector).toHaveLength(1)
    expect(selector[0]!.pages).toHaveLength(1)
    expect(selector[0]!.pages[0]!.buttons.map((b) => b.id)).toEqual([130])

    expect(
      countHealthIssues({
        unusedRoleIds: [1],
        orphanMenuIds: [2, 3],
        buttonsWithoutPermissionIds: [99],
        usersWithoutRoleCount: 1,
        overlapUsersCount: 2,
        highSensitivityMenuIds: [130],
        superAdminCount: 1,
      }),
    ).toBe(8)

    const opts = buildQuickSearchOptions({
      keyword: 'export',
      users: [],
      roles: [],
      menus,
      canUser: false,
      canRole: false,
      canMenu: true,
    })
    expect(opts).toHaveLength(1)
    expect(opts[0]!.value).toBe('menu:130')
  })

  it('unifies role permission count and detects holder list truncation', () => {
    const disabledBtn: InsightMenuNode = {
      id: 99,
      parentId: 15,
      moduleId: 1,
      type: MenuType.Button,
      title: '已停用按钮',
      permission: 'POST:/api/v1/sys/user/disabled',
      sort: 3,
      enabled: false,
      visible: true,
      isHighSensitivity: false,
      grantingRoleCount: 1,
    }
    const enabledSet = buildEnabledActionMenuSet([...menus, disabledBtn])
    // 10(目录) 和 99(已停用) 不计入有效权限数
    expect(countEffectiveRoleMenus([10, 15, 11, 99, 11], enabledSet)).toBe(2)
    // 概览菜单为空时退回原长度，兼容部分权限视图
    expect(countEffectiveRoleMenus([10, 15, 11], new Set())).toBe(3)

    expect(computeHolderTruncation(260, 10, 200)).toEqual({ visibleTotal: 250, truncated: true })
    expect(computeHolderTruncation(12, 3, 9)).toEqual({ visibleTotal: 9, truncated: false })

    expect(isDynamicRoleDataScope(DataScopeType.All)).toBe(false)
    expect(isDynamicRoleDataScope(DataScopeType.Custom)).toBe(false)
    expect(isDynamicRoleDataScope(DataScopeType.Org)).toBe(true)
    expect(isDynamicRoleDataScope(DataScopeType.OrgAndChildren)).toBe(true)
    expect(isDynamicRoleDataScope(DataScopeType.Self)).toBe(true)
    expect(isDynamicRoleDataScope(null)).toBe(true)
    expect(isDynamicRoleDataScope(undefined)).toBe(true)
  })
})
