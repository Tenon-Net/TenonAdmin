import { MenuType } from '@/types/menu'
import {
  DataScopeType,
  type ApiId,
  type InsightMenuNode,
  type InsightModuleNode,
  type InsightOrgNode,
  type InsightOrgScopeHit,
  type InsightRoleSummary,
  type InsightUserItem,
  type PermissionInsightOverview,
} from '@/types/api'

export type InsightFocusKind = 'user' | 'role' | 'menu'

export interface InsightFocus {
  kind: InsightFocusKind
  id: ApiId
}

export type HealthFindingKey =
  | 'unusedRoles'
  | 'orphanMenus'
  | 'missingPermButtons'
  | 'overlapUsers'
  | 'noRoleUsers'
  | 'highSensitivity'

/** 64 位雪花 ID 统一转字符串建索引，严禁 Number() 强转丢失精度。 */
export function idKey(id: ApiId | null | undefined): string {
  return id == null ? '' : String(id)
}

/** 提取所有「已启用且非目录」的动作/页面菜单键集合，与后端 effectiveMenuIds 口径对齐。 */
export function buildEnabledActionMenuSet(menus: InsightMenuNode[]): Set<string> {
  const out = new Set<string>()
  for (const m of menus) {
    if (m.enabled && m.type !== MenuType.Catalog) out.add(idKey(m.id))
  }
  return out
}

/** 按「已启用且非目录」统一口径统计角色有效权限数；若概览菜单未加载则退回原长度。 */
export function countEffectiveRoleMenus(
  roleMenuIds: readonly ApiId[],
  enabledActionIds: ReadonlySet<string>,
): number {
  if (enabledActionIds.size === 0) return roleMenuIds.length
  const counted = new Set<string>()
  for (const id of roleMenuIds) {
    const k = idKey(id)
    if (enabledActionIds.has(k)) counted.add(k)
  }
  return counted.size
}

/** 计算持有用户列表在展示上限下的可见总数与截断状态。 */
export function computeHolderTruncation(
  totalCount: number,
  hiddenCount: number,
  shownCount: number,
): { visibleTotal: number; truncated: boolean } {
  const visibleTotal = Math.max(0, totalCount - hiddenCount)
  return { visibleTotal, truncated: visibleTotal > shownCount }
}

/** 判定角色数据范围是否依赖持有用户上下文动态计算（无法在角色视角静态着色到具体机构）。 */
export function isDynamicRoleDataScope(scopeType?: DataScopeType | null): boolean {
  return scopeType !== DataScopeType.All && scopeType !== DataScopeType.Custom
}

/** 解析路由 query `?focus=user:{id}`，超安全整数的长 ID 保留十进制字符串。 */
export function parseFocusQuery(raw: unknown): InsightFocus | null {
  const value = Array.isArray(raw) ? raw[0] : raw
  if (typeof value !== 'string') return null
  const idx = value.indexOf(':')
  if (idx <= 0) return null
  const kind = value.slice(0, idx).trim()
  const idRaw = value.slice(idx + 1).trim()
  if ((kind !== 'user' && kind !== 'role' && kind !== 'menu') || !/^\d+$/.test(idRaw)) return null
  const numeric = Number(idRaw)
  const id: ApiId = Number.isSafeInteger(numeric) ? numeric : idRaw
  return { kind, id }
}

export function formatFocusQuery(focus: InsightFocus): string {
  return `${focus.kind}:${String(focus.id)}`
}

export function parseHealthFindingQuery(raw: unknown): HealthFindingKey | null {
  const value = Array.isArray(raw) ? raw[0] : raw
  if (
    value === 'unusedRoles' ||
    value === 'orphanMenus' ||
    value === 'missingPermButtons' ||
    value === 'overlapUsers' ||
    value === 'noRoleUsers' ||
    value === 'highSensitivity'
  ) {
    return value
  }
  return null
}

export interface FunctionalButtonItem {
  menu: InsightMenuNode
  granted: boolean
  exclusive: boolean
  highlighted: boolean
  roleNames: string[]
}

export interface FunctionalPageRow {
  menu: InsightMenuNode
  granted: boolean
  exclusive: boolean
  highlighted: boolean
  roleNames: string[]
  buttons: FunctionalButtonItem[]
}

export interface FunctionalCatalogGroup {
  catalog: InsightMenuNode | null
  pages: FunctionalPageRow[]
  directButtons: FunctionalButtonItem[]
}

export interface FunctionalModuleGroup {
  moduleKey: string
  moduleTitle: string
  groups: FunctionalCatalogGroup[]
}

export interface BuildFunctionalTreeInput {
  modules: InsightModuleNode[]
  menus: InsightMenuNode[]
  grantedMenuIds: ReadonlySet<string>
  exclusiveMenuIds: ReadonlySet<string>
  highlightedMenuIds: ReadonlySet<string> | null
  roleNamesByMenuId: ReadonlyMap<string, string[]>
  moduleFilter: string
  keyword: string
  showUngranted: boolean
  onlyHighlightedRole: boolean
  unassignedLabel: string
}

/**
 * 组装三栏右侧「功能权限树」：按 模块 → 目录 → 页面行（内嵌横向按钮胶囊），
 * 支持筛选、对比未获授项以及按悬浮/选定角色高亮。
 */
export function buildFunctionalPermissionTree(input: BuildFunctionalTreeInput): FunctionalModuleGroup[] {
  const kw = input.keyword.trim().toLowerCase()
  const byParent = new Map<string, InsightMenuNode[]>()
  for (const m of input.menus) {
    const pk = idKey(m.parentId)
    const bucket = byParent.get(pk)
    if (bucket) bucket.push(m)
    else byParent.set(pk, [m])
  }
  for (const bucket of byParent.values()) {
    bucket.sort((a, b) => a.sort - b.sort || String(a.id).localeCompare(String(b.id)))
  }

  const matchesKeyword = (m: InsightMenuNode): boolean =>
    !kw ||
    m.title.toLowerCase().includes(kw) ||
    (m.path ?? '').toLowerCase().includes(kw) ||
    m.permission.toLowerCase().includes(kw)

  const makeButton = (btn: InsightMenuNode): FunctionalButtonItem | null => {
    const key = idKey(btn.id)
    const granted = input.grantedMenuIds.has(key)
    const highlighted = input.highlightedMenuIds ? input.highlightedMenuIds.has(key) : false
    if (input.onlyHighlightedRole && input.highlightedMenuIds && !highlighted) return null
    if (!input.showUngranted && !granted) return null
    return {
      menu: btn,
      granted,
      exclusive: input.exclusiveMenuIds.has(key),
      highlighted,
      roleNames: input.roleNamesByMenuId.get(key) ?? [],
    }
  }

  const collectPages = (root: InsightMenuNode): FunctionalPageRow[] => {
    const pages: FunctionalPageRow[] = []
    const visit = (node: InsightMenuNode) => {
      const children = byParent.get(idKey(node.id)) ?? []
      if (node.type === MenuType.Menu) {
        const key = idKey(node.id)
        const granted = input.grantedMenuIds.has(key)
        const highlighted = input.highlightedMenuIds ? input.highlightedMenuIds.has(key) : false
        const rawButtons = children.filter((c) => c.type === MenuType.Button)
        const pageMatched = matchesKeyword(node)
        const buttons = rawButtons
          .filter((b) => pageMatched || matchesKeyword(b))
          .map(makeButton)
          .filter((b): b is FunctionalButtonItem => b !== null)

        const keepPage =
          (input.onlyHighlightedRole && input.highlightedMenuIds
            ? highlighted || buttons.length > 0
            : input.showUngranted
              ? pageMatched || buttons.length > 0
              : (granted || buttons.length > 0) && (pageMatched || buttons.length > 0))

        if (keepPage) {
          pages.push({
            menu: node,
            granted,
            exclusive: input.exclusiveMenuIds.has(key),
            highlighted,
            roleNames: input.roleNamesByMenuId.get(key) ?? [],
            buttons,
          })
        }
      }
      for (const child of children) {
        if (child.type !== MenuType.Button) visit(child)
      }
    }
    visit(root)
    return pages
  }

  const roots = (byParent.get('0') ?? []).filter((r) => {
    if (input.moduleFilter === '__all__') return true
    if (input.moduleFilter === '__unassigned__') return r.moduleId == null
    return idKey(r.moduleId) === input.moduleFilter
  })

  const moduleTitleById = new Map<string, string>()
  const moduleOrder = new Map<string, number>()
  input.modules.forEach((mod, idx) => {
    moduleTitleById.set(idKey(mod.id), mod.title)
    moduleOrder.set(idKey(mod.id), idx)
  })

  const grouped = new Map<string, FunctionalModuleGroup>()
  for (const root of roots) {
    const modKey = root.moduleId == null ? '__unassigned__' : idKey(root.moduleId)
    const modTitle = root.moduleId == null ? input.unassignedLabel : (moduleTitleById.get(modKey) ?? input.unassignedLabel)

    let entry = grouped.get(modKey)
    if (!entry) {
      entry = { moduleKey: modKey, moduleTitle: modTitle, groups: [] }
      grouped.set(modKey, entry)
    }

    if (root.type === MenuType.Menu) {
      const pages = collectPages(root)
      if (pages.length > 0) entry.groups.push({ catalog: null, pages, directButtons: [] })
    } else if (root.type === MenuType.Catalog) {
      const children = byParent.get(idKey(root.id)) ?? []
      const catalogMatches = matchesKeyword(root)
      const directButtons = children
        .filter((c) => c.type === MenuType.Button && (catalogMatches || matchesKeyword(c)))
        .map(makeButton)
        .filter((b): b is FunctionalButtonItem => b !== null)
      const pages = children.flatMap((c) => (c.type !== MenuType.Button ? collectPages(c) : []))
      if (pages.length > 0 || directButtons.length > 0) {
        entry.groups.push({ catalog: root, pages, directButtons })
      }
    }
  }

  return [...grouped.values()]
    .filter((g) => g.groups.length > 0)
    .sort((a, b) => {
      if (a.moduleKey === '__unassigned__') return 1
      if (b.moduleKey === '__unassigned__') return -1
      return (moduleOrder.get(a.moduleKey) ?? 999) - (moduleOrder.get(b.moduleKey) ?? 999)
    })
}

export interface ColoredOrgTreeNode {
  org: InsightOrgNode
  visible: boolean
  hitRoles: string[]
  ruleKinds: string[]
  children: ColoredOrgTreeNode[]
}

/** 组装机构数据范围着色树，把命中的可见机构标注来源角色名与规则类型。 */
export function buildColoredOrgTree(
  orgs: InsightOrgNode[],
  roleNameById: ReadonlyMap<string, string>,
  orgHits: InsightOrgScopeHit[],
  isScopeUnrestricted: boolean,
): ColoredOrgTreeNode[] {
  const hitByOrgId = new Map<string, InsightOrgScopeHit>()
  for (const hit of orgHits) hitByOrgId.set(idKey(hit.orgId), hit)

  const byParent = new Map<string, InsightOrgNode[]>()
  for (const o of orgs) {
    const pk = idKey(o.parentId)
    const list = byParent.get(pk)
    if (list) list.push(o)
    else byParent.set(pk, [o])
  }
  for (const list of byParent.values()) {
    list.sort((a, b) => a.sort - b.sort || String(a.id).localeCompare(String(b.id)))
  }

  const visited = new Set<string>()
  const build = (parentId: string): ColoredOrgTreeNode[] =>
    (byParent.get(parentId) ?? []).flatMap((org) => {
      const ok = idKey(org.id)
      if (visited.has(ok)) return []
      visited.add(ok)
      const hit = hitByOrgId.get(ok)
      return [{
        org,
        visible: isScopeUnrestricted || hit != null,
        hitRoles: hit ? hit.sourceRoleIds.map((rid) => roleNameById.get(idKey(rid)) ?? String(rid)) : [],
        ruleKinds: isScopeUnrestricted ? ['All'] : (hit?.ruleKinds ?? []),
        children: build(ok),
      }]
    })

  return build('0')
}

/** 汇总权限异常总数，用于右上角「异常检查」轻入口角标。 */
export function countHealthIssues(health: PermissionInsightOverview['health']): number {
  return (
    health.unusedRoleIds.length +
    health.orphanMenuIds.length +
    health.buttonsWithoutPermissionIds.length +
    health.overlapUsersCount +
    health.usersWithoutRoleCount +
    health.highSensitivityMenuIds.length
  )
}

export function buildQuickSearchOptions(params: {
  keyword: string
  users: InsightUserItem[]
  roles: InsightRoleSummary[]
  menus: InsightMenuNode[]
  canUser: boolean
  canRole: boolean
  canMenu: boolean
}): { label: string; value: string }[] {
  const kw = params.keyword.trim().toLowerCase()
  if (!kw) return []
  const opts: { label: string; value: string }[] = []
  if (params.canUser) {
    for (const u of params.users) {
      if (u.name.toLowerCase().includes(kw) || u.account.toLowerCase().includes(kw)) {
        opts.push({ label: `${u.name} (${u.account})`, value: `user:${idKey(u.id)}` })
      }
      if (opts.length >= 8) break
    }
  }
  if (params.canRole) {
    for (const r of params.roles) {
      if (r.name.toLowerCase().includes(kw) || r.code.toLowerCase().includes(kw)) {
        opts.push({ label: `${r.name} · ${r.code}`, value: `role:${idKey(r.id)}` })
      }
      if (opts.length >= 16) break
    }
  }
  if (params.canMenu) {
    for (const m of params.menus) {
      if (
        m.title.toLowerCase().includes(kw) ||
        (m.path ?? '').toLowerCase().includes(kw) ||
        m.permission.toLowerCase().includes(kw)
      ) {
        opts.push({
          label: `${m.title}${m.permission ? ` · ${m.permission}` : m.path ? ` · ${m.path}` : ''}`,
          value: `menu:${idKey(m.id)}`,
        })
      }
      if (opts.length >= 26) break
    }
  }
  return opts
}

export interface RoleMenuPageBranch {
  menu: InsightMenuNode
  buttons: InsightMenuNode[]
}

export interface RoleMenuModuleBranch {
  moduleKey: string
  moduleTitle: string
  pageCount: number
  buttonCount: number
  pages: RoleMenuPageBranch[]
  directButtons: InsightMenuNode[]
}

/** 将单个角色（或超管全量）的已授权菜单按 模块 → 页面 → 按钮 组织，供横向关系图渲染。 */
export function buildRoleMenuGroups(
  modules: InsightModuleNode[],
  menus: InsightMenuNode[],
  grantedMenuIds: ReadonlySet<string>,
  unassignedLabel: string,
): RoleMenuModuleBranch[] {
  const byParent = new Map<string, InsightMenuNode[]>()
  for (const m of menus) {
    const pk = idKey(m.parentId)
    const bucket = byParent.get(pk)
    if (bucket) bucket.push(m)
    else byParent.set(pk, [m])
  }
  for (const bucket of byParent.values()) {
    bucket.sort((a, b) => a.sort - b.sort || String(a.id).localeCompare(String(b.id)))
  }

  const collectPages = (root: InsightMenuNode): RoleMenuPageBranch[] => {
    const pages: RoleMenuPageBranch[] = []
    const visit = (node: InsightMenuNode) => {
      const children = byParent.get(idKey(node.id)) ?? []
      if (node.type === MenuType.Menu) {
        const key = idKey(node.id)
        const buttons = children.filter((c) => c.type === MenuType.Button && grantedMenuIds.has(idKey(c.id)))
        if (grantedMenuIds.has(key) || buttons.length > 0) {
          pages.push({ menu: node, buttons })
        }
      }
      for (const child of children) {
        if (child.type !== MenuType.Button) visit(child)
      }
    }
    visit(root)
    return pages
  }

  const moduleTitleById = new Map<string, string>()
  const moduleOrder = new Map<string, number>()
  modules.forEach((mod, idx) => {
    moduleTitleById.set(idKey(mod.id), mod.title)
    moduleOrder.set(idKey(mod.id), idx)
  })

  const grouped = new Map<string, RoleMenuModuleBranch>()
  for (const root of byParent.get('0') ?? []) {
    const modKey = root.moduleId == null ? '__unassigned__' : idKey(root.moduleId)
    const modTitle = root.moduleId == null ? unassignedLabel : (moduleTitleById.get(modKey) ?? unassignedLabel)
    let entry = grouped.get(modKey)
    if (!entry) {
      entry = { moduleKey: modKey, moduleTitle: modTitle, pageCount: 0, buttonCount: 0, pages: [], directButtons: [] }
      grouped.set(modKey, entry)
    }

    if (root.type === MenuType.Menu) {
      entry.pages.push(...collectPages(root))
    } else if (root.type === MenuType.Catalog) {
      const children = byParent.get(idKey(root.id)) ?? []
      entry.directButtons.push(
        ...children.filter((c) => c.type === MenuType.Button && grantedMenuIds.has(idKey(c.id))),
      )
      for (const child of children) {
        if (child.type !== MenuType.Button) entry.pages.push(...collectPages(child))
      }
    }
  }

  return [...grouped.values()]
    .map((m) => ({
      ...m,
      pageCount: m.pages.length,
      buttonCount: m.directButtons.length + m.pages.reduce((sum, p) => sum + p.buttons.length, 0),
    }))
    .filter((m) => m.pageCount > 0 || m.buttonCount > 0)
    .sort((a, b) => {
      if (a.moduleKey === '__unassigned__') return 1
      if (b.moduleKey === '__unassigned__') return -1
      return (moduleOrder.get(a.moduleKey) ?? 999) - (moduleOrder.get(b.moduleKey) ?? 999)
    })
}

export interface MenuSelectorPage {
  menu: InsightMenuNode
  buttons: InsightMenuNode[]
}

export interface MenuSelectorModule {
  moduleKey: string
  moduleTitle: string
  pages: MenuSelectorPage[]
  directButtons: InsightMenuNode[]
}

/** 构造左栏「反查权限」模式下的菜单与按钮选择树（按应用模块分组）。 */
export function buildMenuSelectorTree(
  modules: InsightModuleNode[],
  menus: InsightMenuNode[],
  keyword: string,
  unassignedLabel: string,
): MenuSelectorModule[] {
  const kw = keyword.trim().toLowerCase()
  const byParent = new Map<string, InsightMenuNode[]>()
  for (const m of menus) {
    const pk = idKey(m.parentId)
    const bucket = byParent.get(pk)
    if (bucket) bucket.push(m)
    else byParent.set(pk, [m])
  }
  for (const bucket of byParent.values()) {
    bucket.sort((a, b) => a.sort - b.sort || String(a.id).localeCompare(String(b.id)))
  }

  const matches = (m: InsightMenuNode): boolean =>
    !kw ||
    m.title.toLowerCase().includes(kw) ||
    (m.path ?? '').toLowerCase().includes(kw) ||
    m.permission.toLowerCase().includes(kw)

  const collectPages = (root: InsightMenuNode): MenuSelectorPage[] => {
    const pages: MenuSelectorPage[] = []
    const visit = (node: InsightMenuNode) => {
      const children = byParent.get(idKey(node.id)) ?? []
      if (node.type === MenuType.Menu) {
        const pageHit = matches(node)
        const allButtons = children.filter((c) => c.type === MenuType.Button)
        const matchedButtons = pageHit ? allButtons : allButtons.filter(matches)
        if (pageHit || matchedButtons.length > 0) {
          pages.push({ menu: node, buttons: matchedButtons })
        }
      }
      for (const child of children) {
        if (child.type !== MenuType.Button) visit(child)
      }
    }
    visit(root)
    return pages
  }

  const moduleTitleById = new Map<string, string>()
  const moduleOrder = new Map<string, number>()
  modules.forEach((mod, idx) => {
    moduleTitleById.set(idKey(mod.id), mod.title)
    moduleOrder.set(idKey(mod.id), idx)
  })

  const grouped = new Map<string, MenuSelectorModule>()
  for (const root of byParent.get('0') ?? []) {
    const modKey = root.moduleId == null ? '__unassigned__' : idKey(root.moduleId)
    const modTitle = root.moduleId == null ? unassignedLabel : (moduleTitleById.get(modKey) ?? unassignedLabel)
    let entry = grouped.get(modKey)
    if (!entry) {
      entry = { moduleKey: modKey, moduleTitle: modTitle, pages: [], directButtons: [] }
      grouped.set(modKey, entry)
    }

    if (root.type === MenuType.Menu) {
      entry.pages.push(...collectPages(root))
    } else if (root.type === MenuType.Catalog) {
      const children = byParent.get(idKey(root.id)) ?? []
      const catalogHit = matches(root)
      entry.directButtons.push(
        ...children.filter((c) => c.type === MenuType.Button && (catalogHit || matches(c))),
      )
      for (const child of children) {
        if (child.type !== MenuType.Button) entry.pages.push(...collectPages(child))
      }
    }
  }

  return [...grouped.values()]
    .filter((m) => m.pages.length > 0 || m.directButtons.length > 0)
    .sort((a, b) => {
      if (a.moduleKey === '__unassigned__') return 1
      if (b.moduleKey === '__unassigned__') return -1
      return (moduleOrder.get(a.moduleKey) ?? 999) - (moduleOrder.get(b.moduleKey) ?? 999)
    })
}
