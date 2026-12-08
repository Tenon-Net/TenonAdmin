/** 行政区划级联层级：1=省，2=省/市，3=省/市/区县 */
export type RegionLevel = 1 | 2 | 3

/** 级联选择器通用行政区划节点结构 */
export interface RegionOption {
  value: string
  label: string
  children?: RegionOption[]
}

/** 原始省/市/区字典结构（兼容 @vant/area-data） */
export interface RegionAreaList {
  province_list: Record<string, string>
  city_list: Record<string, string>
  county_list: Record<string, string>
}

let rawAreaListPromise: Promise<RegionAreaList> | null = null
const treeCache = new Map<RegionLevel, RegionOption[]>()

function sortEntries(record: Record<string, string>): [string, string][] {
  return Object.entries(record).sort(([a], [b]) => a.localeCompare(b))
}

function attachNonEmptyChildren(node: RegionOption, children: RegionOption[]): RegionOption {
  // 叶子节点保持 children 为 undefined，避免空数组 [] 导致级联组件无法选中该级
  return children.length > 0 ? { ...node, children } : node
}

/**
 * 将省/市/区扁平字典构建为级联树结构，按指定层级截断。
 * 遇到无对应地级市的区县编码（如省直辖县 XX90XX），自动回退挂接至所属省级节点下。
 */
export function buildRegionTree(
  areaList: RegionAreaList,
  level: RegionLevel = 3,
): RegionOption[] {
  const citiesByProvince = new Map<string, [string, string][]>()
  const cityCodeSet = new Set<string>()
  const countiesByCity = new Map<string, RegionOption[]>()
  const orphanCountiesByProvince = new Map<string, RegionOption[]>()

  if (level >= 2) {
    for (const [cityCode, cityLabel] of sortEntries(areaList.city_list)) {
      cityCodeSet.add(cityCode)
      const provinceCode = `${cityCode.slice(0, 2)}0000`
      const list = citiesByProvince.get(provinceCode) ?? []
      list.push([cityCode, cityLabel])
      citiesByProvince.set(provinceCode, list)
    }

    for (const [countyCode, countyLabel] of sortEntries(areaList.county_list)) {
      const cityCode = `${countyCode.slice(0, 4)}00`
      if (cityCodeSet.has(cityCode)) {
        if (level >= 3) {
          const list = countiesByCity.get(cityCode) ?? []
          list.push({ value: countyCode, label: countyLabel })
          countiesByCity.set(cityCode, list)
        }
        continue
      }

      // 缺少 XXYY00 地级市父节点时，降级挂到 XX0000 省级节点下
      const provinceCode = `${countyCode.slice(0, 2)}0000`
      const orphans = orphanCountiesByProvince.get(provinceCode) ?? []
      orphans.push({ value: countyCode, label: countyLabel })
      orphanCountiesByProvince.set(provinceCode, orphans)
    }
  }

  return sortEntries(areaList.province_list).map(([provinceCode, provinceLabel]) => {
    const provinceNode: RegionOption = { value: provinceCode, label: provinceLabel }
    if (level === 1) return provinceNode

    const cityNodes = (citiesByProvince.get(provinceCode) ?? []).map(([cityCode, cityLabel]) => {
      const cityNode: RegionOption = { value: cityCode, label: cityLabel }
      if (level < 3) return cityNode
      return attachNonEmptyChildren(cityNode, countiesByCity.get(cityCode) ?? [])
    })

    const orphanNodes = orphanCountiesByProvince.get(provinceCode) ?? []
    const mergedChildren =
      orphanNodes.length > 0
        ? [...cityNodes, ...orphanNodes].sort((a, b) => a.value.localeCompare(b.value))
        : cityNodes

    return attachNonEmptyChildren(provinceNode, mergedChildren)
  })
}

async function loadRawAreaList(): Promise<RegionAreaList> {
  if (!rawAreaListPromise) {
    // 仅在首次需要时动态分包加载，避免拖慢登录页与常规后台页面首屏，且保留内网离线可用性
    rawAreaListPromise = import('@vant/area-data')
      .then((mod) => mod.areaList)
      .catch((error) => {
        // 加载失败时清理失败的 Promise，允许用户后续重试
        rawAreaListPromise = null
        throw error
      })
  }
  return rawAreaListPromise
}

/** 按需离线加载行政区划树并按层级缓存结果 */
export async function loadRegionTree(level: RegionLevel = 3): Promise<RegionOption[]> {
  const cached = treeCache.get(level)
  if (cached) return cached

  const areaList = await loadRawAreaList()
  const existing = treeCache.get(level)
  if (existing) return existing

  const tree = buildRegionTree(areaList, level)
  treeCache.set(level, tree)
  return tree
}

/** 根据任意级区划编码在树中查找完整节点路径 */
export function findRegionPathByCode(options: RegionOption[], code: string): RegionOption[] {
  if (!code) return []
  for (const option of options) {
    if (option.value === code) return [option]
    if (!option.children?.length) continue
    const childPath = findRegionPathByCode(option.children, code)
    if (childPath.length > 0) return [option, ...childPath]
  }
  return []
}

/** 根据任意级区划编码查找对应的路径编码数组（常用于由末级编码回填级联值） */
export function findRegionCodesByCode(options: RegionOption[], code: string): string[] {
  return findRegionPathByCode(options, code).map((node) => node.value)
}

/** 根据编码路径从选项树中依次解析对应节点对象 */
export function resolveRegionOptionsByCodes(
  options: RegionOption[],
  codes: readonly string[] | null | undefined,
): RegionOption[] {
  if (!codes?.length) return []
  const resolved: RegionOption[] = []
  let currentLevel = options

  for (const code of codes) {
    const matched = currentLevel.find((item) => item.value === code)
    if (!matched) break
    resolved.push(matched)
    currentLevel = matched.children ?? []
  }

  return resolved
}

/** 将编码路径格式化为可读的省/市/区名称拼接串 */
export function formatRegionLabels(
  options: RegionOption[],
  codes: readonly string[] | null | undefined,
  separator = ' / ',
): string {
  const matched = resolveRegionOptionsByCodes(options, codes)
  return matched.map((item) => item.label).join(separator)
}

/** 支持按名称或 6 位行政区划编码模糊匹配级联路径 */
export function filterRegionPath(
  keyword: string,
  path: readonly Pick<RegionOption, 'label' | 'value'>[],
): boolean {
  const normalized = keyword.trim().toLowerCase()
  if (!normalized) return true
  return path.some(
    (node) =>
      node.label.toLowerCase().includes(normalized) ||
      node.value.toLowerCase().includes(normalized),
  )
}
