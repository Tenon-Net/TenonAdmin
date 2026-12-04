import { MenuType } from '@/types/menu'
import type {
  ApiId,
  InsightMenuNode,
  InsightModuleNode,
  InsightRoleSummary,
  SetRoleMenusBatchItem,
} from '@/types/api'

export interface MatrixRow {
  menu: InsightMenuNode
  key: string
  parentKey: string
  depth: number
  hasChildren: boolean
  expandable: boolean
  hasDiff: boolean
}

export interface MatrixRelationIndex {
  descendants: Map<string, string[]>
  parentOf: Map<string, string | null>
  catalogKeys: Set<string>
}

const keyOf = (id: ApiId | null | undefined): string => (id == null ? '' : String(id))

/** 预构建父链与后代集合索引，供级联勾选 O(1)/O(子树) 使用。 */
export function buildMatrixRelationIndex(menus: InsightMenuNode[]): MatrixRelationIndex {
  const childrenMap = new Map<string, string[]>()
  const parentOf = new Map<string, string | null>()
  const catalogKeys = new Set<string>()
  for (const m of menus) {
    const id = keyOf(m.id)
    const pid = keyOf(m.parentId)
    parentOf.set(id, pid === '0' ? null : pid)
    if (m.type === MenuType.Catalog) catalogKeys.add(id)
    const arr = childrenMap.get(pid)
    if (arr) arr.push(id)
    else childrenMap.set(pid, [id])
  }

  const descendants = new Map<string, string[]>()
  const visit = (id: string): string[] => {
    const cached = descendants.get(id)
    if (cached) return cached
    const direct = childrenMap.get(id) ?? []
    const all: string[] = [...direct]
    for (const c of direct) all.push(...visit(c))
    descendants.set(id, all)
    return all
  }
  for (const m of menus) visit(keyOf(m.id))

  return { descendants, parentOf, catalogKeys }
}

/** 切换单个矩阵格子的选中状态（勾选联动祖先+后代；取消联动后代，并裁剪无剩馀已选子孙的空目录）。 */
export function toggleMatrixCell(
  current: ReadonlySet<string>,
  menuKey: string,
  checked: boolean,
  index: MatrixRelationIndex,
): Set<string> {
  const next = new Set(current)
  const desc = index.descendants.get(menuKey) ?? []
  if (checked) {
    next.add(menuKey)
    for (const d of desc) next.add(d)
    let cur = index.parentOf.get(menuKey) ?? null
    let guard = 0
    while (cur && guard++ < 64) {
      next.add(cur)
      cur = index.parentOf.get(cur) ?? null
    }
  } else {
    next.delete(menuKey)
    for (const d of desc) next.delete(d)
    let cur = index.parentOf.get(menuKey) ?? null
    let guard = 0
    while (cur && guard++ < 64) {
      if (!index.catalogKeys.has(cur)) break
      const curDesc = index.descendants.get(cur) ?? []
      if (curDesc.some((d) => next.has(d))) break
      next.delete(cur)
      cur = index.parentOf.get(cur) ?? null
    }
  }
  return next
}

/**
 * 组装按模块/关键词筛选、并可选「仅看差异行」与折叠展开控制的矩阵平铺行。
 */
export function buildMatrixRows(params: {
  menus: InsightMenuNode[]
  roles: InsightRoleSummary[]
  draftByRole: ReadonlyMap<string, ReadonlySet<string>>
  moduleFilter: string
  keyword: string
  onlyDiff: boolean
  collapsedKeys: ReadonlySet<string>
}): MatrixRow[] {
  const kw = params.keyword.trim().toLowerCase()
  const scopedMenus = params.menus.filter((m) => {
    if (params.moduleFilter === '__all__') return true
    if (params.moduleFilter === '__unassigned__') return m.moduleId == null
    return keyOf(m.moduleId) === params.moduleFilter
  })

  const byParent = new Map<string, InsightMenuNode[]>()
  for (const m of scopedMenus) {
    const pk = keyOf(m.parentId)
    const bucket = byParent.get(pk)
    if (bucket) bucket.push(m)
    else byParent.set(pk, [m])
  }
  for (const bucket of byParent.values()) {
    bucket.sort((a, b) => a.sort - b.sort || String(a.id).localeCompare(String(b.id)))
  }

  const isDiff = (menuKey: string): boolean => {
    if (params.roles.length <= 1) return false
    const first = params.draftByRole.get(keyOf(params.roles[0]!.id))?.has(menuKey) ?? false
    return params.roles.some((r) => (params.draftByRole.get(keyOf(r.id))?.has(menuKey) ?? false) !== first)
  }

  const matchesSelf = (m: InsightMenuNode): boolean =>
    !kw ||
    m.title.toLowerCase().includes(kw) ||
    (m.path ?? '').toLowerCase().includes(kw) ||
    m.permission.toLowerCase().includes(kw)

  // 当启用关键词或「仅看差异行」时，自底向上判定哪些节点应保留显示（命中本身或子孙命中）。
  const keepSet = new Set<string>()
  const evalKeep = (m: InsightMenuNode): boolean => {
    const k = keyOf(m.id)
    const children = byParent.get(k) ?? []
    let childKept = false
    for (const c of children) {
      if (evalKeep(c)) childKept = true
    }
    const selfOk = matchesSelf(m) && (!params.onlyDiff || params.roles.length <= 1 || isDiff(k))
    if (selfOk || childKept) {
      keepSet.add(k)
      return true
    }
    return false
  }
  for (const root of byParent.get('0') ?? []) evalKeep(root)

  const rows: MatrixRow[] = []
  const flatten = (parentKey: string, depth: number) => {
    for (const m of byParent.get(parentKey) ?? []) {
      const k = keyOf(m.id)
      if (!keepSet.has(k)) continue
      const keptChildren = (byParent.get(k) ?? []).filter((c) => keepSet.has(keyOf(c.id)))
      const hasChildren = keptChildren.length > 0
      rows.push({
        menu: m,
        key: k,
        parentKey,
        depth,
        hasChildren,
        expandable: hasChildren,
        hasDiff: isDiff(k),
      })
      if (hasChildren && !params.collapsedKeys.has(k)) {
        flatten(k, depth + 1)
      }
    }
  }
  flatten('0', 0)
  return rows
}

/** 统计当前筛选条件下真正可折叠/展开的父节点键集合。 */
export function collectExpandableMatrixKeys(params: {
  menus: InsightMenuNode[]
  roles: InsightRoleSummary[]
  draftByRole: ReadonlyMap<string, ReadonlySet<string>>
  moduleFilter: string
  keyword: string
  onlyDiff: boolean
}): Set<string> {
  const expandedRows = buildMatrixRows({ ...params, collapsedKeys: new Set() })
  const keys = new Set<string>()
  for (const row of expandedRows) {
    if (row.expandable) keys.add(row.key)
  }
  return keys
}

/** 对比初始基线与草稿状态，产出批量保存负载与改动单元格计数。 */
export function computeMatrixChanges(
  roles: InsightRoleSummary[],
  menus: InsightMenuNode[],
  initialByRole: ReadonlyMap<string, ReadonlySet<string>>,
  draftByRole: ReadonlyMap<string, ReadonlySet<string>>,
): { changedCellCount: number; items: SetRoleMenusBatchItem[] } {
  const idByKey = new Map<string, ApiId>()
  for (const m of menus) idByKey.set(keyOf(m.id), m.id)

  let changedCellCount = 0
  const items: SetRoleMenusBatchItem[] = []

  for (const r of roles) {
    const rk = keyOf(r.id)
    const initSet = initialByRole.get(rk) ?? new Set<string>()
    const draftSet = draftByRole.get(rk) ?? new Set<string>()

    let roleDiff = 0
    for (const k of initSet) if (!draftSet.has(k)) roleDiff++
    for (const k of draftSet) if (!initSet.has(k)) roleDiff++

    if (roleDiff > 0) {
      changedCellCount += roleDiff
      items.push({
        roleId: r.id,
        menuIds: [...draftSet].map((k) => idByKey.get(k) ?? k),
      })
    }
  }

  return { changedCellCount, items }
}

export function buildModuleOptions(modules: InsightModuleNode[], allLabel: string, unassignedLabel: string) {
  return [
    { label: allLabel, value: '__all__' },
    ...modules.map((m) => ({ label: m.title, value: keyOf(m.id) })),
    { label: unassignedLabel, value: '__unassigned__' },
  ]
}

/** 角色数较少（<= autoAllThreshold）时默认全选；角色多时默认优先取前 maxDefault 个启用角色，避免横向过宽与卡顿。 */
export function resolveDefaultSelectedRoleKeys(
  roles: InsightRoleSummary[],
  maxDefault = 6,
  autoAllThreshold = 8,
): string[] {
  if (roles.length <= autoAllThreshold) return roles.map((r) => keyOf(r.id))
  const enabled = roles.filter((r) => r.enabled)
  const disabled = roles.filter((r) => !r.enabled)
  return [...enabled, ...disabled].slice(0, maxDefault).map((r) => keyOf(r.id))
}

/** 按用户所选顺序筛选当前展示在矩阵中的角色列。 */
export function filterVisibleRoles(
  roles: InsightRoleSummary[],
  selectedRoleKeys: readonly string[],
): InsightRoleSummary[] {
  const byKey = new Map(roles.map((r) => [keyOf(r.id), r]))
  const out: InsightRoleSummary[] = []
  for (const k of selectedRoleKeys) {
    const r = byKey.get(k)
    if (r) out.push(r)
  }
  return out
}
