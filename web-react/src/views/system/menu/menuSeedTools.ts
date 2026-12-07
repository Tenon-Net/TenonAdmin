import { MenuType, type MenuTreeNode } from '@/types/menu'
import type { ApiId, PermissionRouteItem } from '@/types/api'

/** 消费者自定义种子 Id 最小保留值（与后端 TenonSeedIds.ConsumerMin 保持一致，[1, 999] 归内核）。 */
export const CONSUMER_SEED_MIN = 1000

// 与后端 SnowflakeIdGenerator.EPOCH (2020-02-20 02:20:02 UTC) 保持一致
const SNOWFLAKE_EPOCH_MS = Date.UTC(2020, 1, 20, 2, 20, 2)
const SNOWFLAKE_TIMESTAMP_SHIFT = 12n

export type MenuSeedIdStrategy = 'preserve' | 'renumber'

/** 计算与后端 SnowflakeIdGenerator.CurrentFloor 一致的动态雪花地板。 */
export function computeSnowflakeFloor(nowMs: number = Date.now()): bigint {
  const elapsedMs = Math.max(0, Math.floor(nowMs - SNOWFLAKE_EPOCH_MS))
  return BigInt(elapsedMs) << SNOWFLAKE_TIMESTAMP_SHIFT
}

const ACTION_SUFFIXES = new Set([
  'page', 'list', 'tree', 'add', 'create', 'update', 'edit', 'delete',
  'batch-delete', 'batch-add', 'batch', 'export', 'import', 'preview', 'validate',
  'commit', 'error-report', 'template', 'enabled', 'status', 'copy', 'restore',
  'clear', 'run', 'kill', 'publish', 'disable', 'detail', 'all', 'download',
  'upload', 'routes', 'handlers', 'dashboard', 'overview',
])

export interface RoutePrefixGroup {
  prefix: string
  routes: PermissionRouteItem[]
}

export interface MenuSeedExportOptions {
  namespaceName?: string
  className?: string
  startId?: number
  excludeBuiltIn?: boolean
  idStrategy?: MenuSeedIdStrategy
  snowflakeFloor?: bigint
  rootId?: ApiId | null
  moduleFilter?: ApiId
  allModulesSentinel?: ApiId
  unassignedSentinel?: ApiId
}

export interface MenuSeedExportResult {
  code: string
  itemCount: number
  skippedBuiltInCount: number
  overflowError?: boolean
}

/**
 * 判断 Id 是否属于内核保留种子区间 [1, 999]。
 * 严禁对 ApiId 调用 Number()/parseInt()，避免大雪花 Id 失真。
 */
export function isBuiltInSeedId(id: ApiId): boolean {
  return /^[1-9]\d{0,2}$/.test(String(id).trim())
}

/**
 * 判断 Id 是否处于合法的消费方种子区间 `[1000, snowflakeFloor)`（纯 BigInt 字符串判定，不调用 Number/parseInt）。
 */
export function isValidConsumerSeedId(id: ApiId, snowflakeFloor: bigint = computeSnowflakeFloor()): boolean {
  const raw = String(id).trim()
  if (!/^\d+$/.test(raw)) return false
  const val = BigInt(raw)
  return val >= BigInt(CONSUMER_SEED_MIN) && val < snowflakeFloor
}

/** 递归收集菜单树中所有非空权限码。 */
export function collectMountedPermissions(tree: MenuTreeNode[]): Set<string> {
  const mounted = new Set<string>()
  const walk = (nodes: MenuTreeNode[]) => {
    for (const node of nodes) {
      const code = node.permission.trim()
      if (code) mounted.add(code)
      if (node.children.length) walk(node.children)
    }
  }
  walk(tree)
  return mounted
}

/** 返回尚未在当前菜单树挂载的受保护后端路由清单。 */
export function findUnmountedRoutes(routes: PermissionRouteItem[], tree: MenuTreeNode[]): PermissionRouteItem[] {
  const mounted = collectMountedPermissions(tree)
  return routes.filter((r) => !mounted.has(r.code))
}

/** 从路由模板提取资源前缀（遇到首个 `{...}` 参数段前止，按三段/四段惯例裁剪动作后缀）。 */
export function extractRoutePrefix(path: string): string {
  const rawSegments = path.trim().split('/').filter(Boolean)
  const staticSegments: string[] = []
  for (const seg of rawSegments) {
    if (seg.startsWith('{') && seg.endsWith('}')) break
    staticSegments.push(seg)
  }
  if (!staticSegments.length) return '/'

  if (staticSegments[0].toLowerCase() === 'api' && /^v\d+$/i.test(staticSegments[1] ?? '')) {
    if (staticSegments.length >= 4) {
      const fourth = staticSegments[3].toLowerCase()
      return ACTION_SUFFIXES.has(fourth)
        ? `/${staticSegments.slice(0, 3).join('/')}`
        : `/${staticSegments.slice(0, 4).join('/')}`
    }
  }
  return `/${staticSegments.join('/')}`
}

/** 按资源前缀聚合路由并按前缀字典序升序返回。 */
export function groupRoutesByPrefix(routes: PermissionRouteItem[]): RoutePrefixGroup[] {
  const groups = new Map<string, PermissionRouteItem[]>()
  for (const route of routes) {
    const prefix = extractRoutePrefix(route.path)
    const bucket = groups.get(prefix)
    if (bucket) bucket.push(route)
    else groups.set(prefix, [route])
  }
  return [...groups.entries()]
    .sort(([a], [b]) => a.localeCompare(b))
    .map(([prefix, list]) => ({ prefix, routes: list }))
}

/** 结合路径语义与 HTTP 方法推荐按钮标题 i18n 键。 */
export function suggestButtonTitleKey(route: PermissionRouteItem): string | null {
  const path = route.path.trim().toLowerCase().replace(/\/+$/, '')
  const method = route.method.toUpperCase()

  if (path.endsWith('/page')) return 'menu.btnPage'
  if (path.endsWith('/list') || path.endsWith('/tree')) return 'menu.btnList'
  if (path.endsWith('/export')) return 'menu.btnExport'
  if (path.endsWith('/import') || /\/import\/(preview|validate|commit|error-report)$/.test(path)) {
    return 'menu.btnImport'
  }
  if (path.endsWith('/batch-delete')) return 'menu.btnBatchDelete'
  if (path.endsWith('/batch-add')) return 'menu.btnBatchAdd'
  if (path.endsWith('/enabled')) return 'menu.btnToggleStatus'
  if (path.endsWith('/copy')) return 'menu.btnCopy'
  if (path.endsWith('/restore')) return 'menu.btnRestore'
  if (path.endsWith('/clear')) return 'menu.btnClear'
  if (path.endsWith('/download')) return 'menu.btnDownload'
  if (path.endsWith('/upload')) return 'menu.btnUpload'
  if (method === 'GET' && path.endsWith('}')) return 'menu.btnDetail'

  if (method === 'GET') return 'menu.btnQuery'
  if (method === 'POST') return 'menu.btnCreate'
  if (method === 'PUT' || method === 'PATCH') return 'menu.btnUpdate'
  if (method === 'DELETE') return 'menu.btnDelete'
  return null
}

/** 根据路由前缀猜测目标父页面 Id（优先命中已挂同前缀按钮的页面，其次按末段路由路径匹配）。 */
export function suggestParentIdForPrefix(tree: MenuTreeNode[], prefix: string): ApiId | null {
  if (!prefix) return null
  const pages: MenuTreeNode[] = []
  const collect = (nodes: MenuTreeNode[]) => {
    for (const node of nodes) {
      if (node.type === MenuType.Menu) pages.push(node)
      if (node.children.length) collect(node.children)
    }
  }
  collect(tree)

  const normPrefix = prefix.toLowerCase()
  for (const page of pages) {
    for (const child of page.children) {
      if (child.type !== MenuType.Button || !child.permission) continue
      const colonIdx = child.permission.indexOf(':')
      const routePart = (colonIdx >= 0 ? child.permission.slice(colonIdx + 1) : child.permission).toLowerCase()
      if (routePart === normPrefix || routePart.startsWith(`${normPrefix}/`)) {
        return page.id
      }
    }
  }

  const lastSeg = normPrefix.split('/').filter(Boolean).pop()
  if (!lastSeg) return null
  for (const page of pages) {
    const p = (page.path ?? '').trim().toLowerCase().replace(/\/+$/, '')
    if (p === lastSeg || p.endsWith(`/${lastSeg}`)) return page.id
  }
  return null
}

const CSHARP_RESERVED_KEYWORDS = new Set([
  'abstract', 'as', 'base', 'bool', 'break', 'byte', 'case', 'catch', 'char', 'checked', 'class', 'const',
  'continue', 'decimal', 'default', 'delegate', 'do', 'double', 'else', 'enum', 'event', 'explicit', 'extern',
  'false', 'file', 'finally', 'fixed', 'float', 'for', 'foreach', 'goto', 'if', 'implicit', 'in', 'int',
  'interface', 'internal', 'is', 'lock', 'long', 'namespace', 'new', 'null', 'object', 'operator', 'out',
  'override', 'params', 'private', 'protected', 'public', 'readonly', 'ref', 'return', 'sbyte', 'sealed',
  'short', 'sizeof', 'stackalloc', 'static', 'string', 'struct', 'switch', 'this', 'throw', 'true', 'try',
  'typeof', 'uint', 'ulong', 'unchecked', 'unsafe', 'ushort', 'using', 'virtual', 'void', 'volatile', 'while',
])

function sanitizeIdentifier(raw: string | undefined, fallback: string): string {
  const cleaned = (raw ?? '').trim().replace(/[^A-Za-z0-9_]/g, '')
  if (!cleaned) return fallback
  const ident = /^[A-Za-z_]/.test(cleaned) ? cleaned : `_${cleaned}`
  return CSHARP_RESERVED_KEYWORDS.has(ident) ? `@${ident}` : ident
}

function sanitizeNamespace(raw: string | undefined, fallback: string): string {
  const parts = (raw ?? '')
    .split('.')
    .map((p) => sanitizeIdentifier(p, ''))
    .filter(Boolean)
  return parts.length ? parts.join('.') : fallback
}

function escapeCSharpString(value: string): string {
  return value
    .replace(/\\/g, '\\\\')
    .replace(/"/g, '\\"')
    .replaceAll('\0', '\\0')
    .replace(/\r/g, '\\r')
    .replace(/\n/g, '\\n')
    .replace(/\t/g, '\\t')
    .replace(/\u2028/g, '\\u2028')
    .replace(/\u2029/g, '\\u2029')
}

function sanitizeSingleLineComment(value: string): string {
  return value.replace(/[\r\n\u2028\u2029]+/g, ' ').trim()
}

function findSubtreeRoot(nodes: MenuTreeNode[], rootId: ApiId): MenuTreeNode | null {
  const target = String(rootId)
  for (const n of nodes) {
    if (String(n.id) === target) return n
    const hit = findSubtreeRoot(n.children, rootId)
    if (hit) return hit
  }
  return null
}

function menuTypeLiteral(type: MenuType): string {
  if (type === MenuType.Catalog) return 'MenuType.Catalog'
  if (type === MenuType.Button) return 'MenuType.Button'
  return 'MenuType.Menu'
}

function formatSeedIdExpr(id: bigint): string {
  const consumerMin = BigInt(CONSUMER_SEED_MIN)
  if (id === consumerMin) return 'TenonSeedIds.ConsumerMin'
  if (id <= 9_999_999n) return `TenonSeedIds.ConsumerMin + ${(id - consumerMin).toString()}`
  return `${id.toString()}L`
}

/**
 * 将当前菜单树（全量 / 应用筛选 / 指定子树）导出为可直接放进消费方工程的 `ISeedData<SysMenu>` C# 代码。
 * 支持 `preserve`（按动态雪花地板保留合法消费方固定 Id，避免重复导出漂移）与 `renumber`（按起始 Id 顺序重编）；
 * 子树导出晋升为根节点时自动继承原完整菜单树中祖先目录的 `ModuleId`。
 */
export function generateMenuSeedCode(
  tree: MenuTreeNode[],
  options: MenuSeedExportOptions = {},
): MenuSeedExportResult {
  const excludeBuiltIn = options.excludeBuiltIn !== false
  const idStrategy: MenuSeedIdStrategy = options.idStrategy ?? 'preserve'
  const floor = options.snowflakeFloor ?? computeSnowflakeFloor()
  const rawStart = typeof options.startId === 'number' && Number.isFinite(options.startId)
    ? Math.trunc(options.startId)
    : CONSUMER_SEED_MIN
  const startId = Math.max(CONSUMER_SEED_MIN, rawStart)
  const ns = sanitizeNamespace(options.namespaceName, 'MyApp.Seed')
  const cls = sanitizeIdentifier(options.className, 'AppMenuSeed')

  // 先在完整树上收集全量合法消费方 Id 及每个节点继承到的顶级 ModuleId
  const usedIds = new Set<bigint>()
  const inheritedModuleById = new Map<string, ApiId | null>()
  const collectMeta = (nodes: MenuTreeNode[], ancestorModuleId: ApiId | null) => {
    for (const node of nodes) {
      if (idStrategy === 'preserve' && isValidConsumerSeedId(node.id, floor)) {
        usedIds.add(BigInt(String(node.id).trim()))
      }
      const effectiveModuleId = String(node.parentId) === '0' || String(node.parentId) === ''
        ? (node.moduleId ?? null)
        : (node.moduleId ?? ancestorModuleId)
      inheritedModuleById.set(String(node.id), effectiveModuleId)
      if (node.children.length) collectMeta(node.children, effectiveModuleId)
    }
  }
  collectMeta(tree, null)

  let roots: MenuTreeNode[] = []
  if (options.rootId != null) {
    const found = findSubtreeRoot(tree, options.rootId)
    if (found) roots = [found]
  } else {
    roots = tree.filter((r) => {
      if (options.moduleFilter === undefined || options.moduleFilter === options.allModulesSentinel) return true
      if (options.moduleFilter === options.unassignedSentinel) return r.moduleId == null
      return String(r.moduleId ?? '') === String(options.moduleFilter)
    })
  }

  const exported: MenuTreeNode[] = []
  let skippedBuiltInCount = 0
  const walk = (nodes: MenuTreeNode[]) => {
    for (const node of nodes) {
      if (excludeBuiltIn && isBuiltInSeedId(node.id)) {
        skippedBuiltInCount += 1
      } else {
        exported.push(node)
      }
      if (node.children.length) walk(node.children)
    }
  }
  walk(roots)

  if (!exported.length) {
    return { code: '', itemCount: 0, skippedBuiltInCount }
  }

  const exportedKeys = new Set(exported.map((n) => String(n.id)))
  const hasExportedChild = new Set<string>()
  for (const node of exported) {
    const pKey = String(node.parentId)
    if (pKey !== '0' && exportedKeys.has(pKey)) {
      hasExportedChild.add(pKey)
    }
  }

  const idExprByKey = new Map<string, string>()
  const parentConstLines: string[] = []
  let parentSeq = 1
  let nextNewId = BigInt(startId)

  for (const node of exported) {
    let assignedId: bigint
    if (idStrategy === 'preserve' && isValidConsumerSeedId(node.id, floor)) {
      assignedId = BigInt(String(node.id).trim())
    } else {
      while (usedIds.has(nextNewId)) nextNewId += 1n
      // 消费方固定 Id 必须严格小于动态雪花地板，否则触发启动期 SeedIdRange 校验或运行期雪花冲突
      if (nextNewId >= floor) {
        return { code: '', itemCount: 0, skippedBuiltInCount, overflowError: true }
      }
      assignedId = nextNewId
      usedIds.add(assignedId)
      nextNewId += 1n
    }

    const rawExpr = formatSeedIdExpr(assignedId)
    const key = String(node.id)
    if (hasExportedChild.has(key)) {
      const constName = `Node${parentSeq++}Id`
      parentConstLines.push(`    private const long ${constName} = ${rawExpr}; // ${sanitizeSingleLineComment(node.title)}`)
      idExprByKey.set(key, constName)
    } else {
      idExprByKey.set(key, rawExpr)
    }
  }

  const rowLines = exported.map((node) => {
    const key = String(node.id)
    const idExpr = idExprByKey.get(key)!
    const pKey = String(node.parentId)

    let parentExpr = '0'
    let trailingComment = ''
    if (pKey !== '0' && pKey !== '') {
      if (idExprByKey.has(pKey)) {
        parentExpr = idExprByKey.get(pKey)!
      } else if (isBuiltInSeedId(node.parentId)) {
        parentExpr = pKey
        trailingComment = ' // 挂载到内置菜单'
      } else {
        parentExpr = '0'
        trailingComment = ' // 原父节点未包含在本次导出中（已提升为根节点并继承 ModuleId）'
      }
    }

    const effectiveModuleId = node.moduleId ?? inheritedModuleById.get(key) ?? null
    const fields = [
      `Id = ${idExpr}`,
      `ParentId = ${parentExpr}`,
      `Type = ${menuTypeLiteral(node.type)}`,
      `Title = "${escapeCSharpString(node.title)}"`,
      `Permission = "${escapeCSharpString(node.permission)}"`,
    ]
    if (node.path) fields.push(`Path = "${escapeCSharpString(node.path)}"`)
    if (node.component) fields.push(`Component = "${escapeCSharpString(node.component)}"`)
    if (node.icon) fields.push(`Icon = "${escapeCSharpString(node.icon)}"`)
    fields.push(`Sort = ${node.sort}`)
    fields.push(`Enabled = ${node.enabled ? 'true' : 'false'}`)
    if (!node.visible) fields.push('Visible = false')
    if (parentExpr === '0' && effectiveModuleId != null) fields.push(`ModuleId = ${effectiveModuleId}`)

    return `        new() { ${fields.join(', ')} },${trailingComment}`
  })

  const lines = [
    'using TenonAdmin.Core;',
    'using TenonAdmin.Services;',
    'using TenonAdmin.SqlSugar;',
    '',
    `namespace ${ns};`,
    '',
    '/// <summary>',
    `/// 导出菜单种子数据（共 ${exported.length} 条；请在 Program.cs 注册：`,
    `/// builder.Services.TryAddEnumerable(ServiceDescriptor.Transient<ISeedData, ${cls}>());）`,
    '/// </summary>',
    `public sealed class ${cls} : ISeedData<SysMenu>`,
    '{',
    ...(parentConstLines.length ? [...parentConstLines, ''] : []),
    '    public IEnumerable<SysMenu> HasData() =>',
    '    [',
    ...rowLines,
    '    ];',
    '}',
  ]

  return {
    code: lines.join('\n'),
    itemCount: exported.length,
    skippedBuiltInCount,
    overflowError: false,
  }
}
