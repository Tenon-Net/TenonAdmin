import { afterEach, describe, expect, it, vi } from 'vitest'
import { areaList } from '@vant/area-data'
import {
  buildRegionTree,
  filterRegionPath,
  findRegionCodesByCode,
  findRegionPathByCode,
  formatRegionLabels,
  resolveRegionOptionsByCodes,
  type RegionAreaList,
} from './region'

afterEach(() => {
  vi.resetModules()
  vi.doUnmock('@vant/area-data')
})

describe('buildRegionTree', () => {
  it('按 @vant/area-data 完整构建三级树且不产生空 children 数组', () => {
    const tree = buildRegionTree(areaList, 3)
    expect(tree.length).toBeGreaterThanOrEqual(34)

    const assertNoEmptyChildren = (nodes: typeof tree) => {
      for (const node of nodes) {
        if (node.children !== undefined) {
          expect(node.children.length).toBeGreaterThan(0)
          assertNoEmptyChildren(node.children)
        }
      }
    }
    assertNoEmptyChildren(tree)

    const beijingPath = findRegionPathByCode(tree, '110105')
    expect(beijingPath.map((n) => n.label)).toEqual(['北京市', '北京市', '朝阳区'])

    // 东莞等不设区地级市在其下有镇街子节点，且每个末级镇街 children 为 undefined
    const dongguanLeaf = findRegionPathByCode(tree, '441904')
    expect(dongguanLeaf.map((n) => n.label)).toEqual(['广东省', '东莞市', '长安镇'])
    expect(dongguanLeaf.at(-1)?.children).toBeUndefined()
  })

  it('无下级区县的城市节点与省直辖县级节点能正确处理且保持叶节点可选择', () => {
    const custom: RegionAreaList = {
      province_list: { '420000': '湖北省', '440000': '广东省' },
      city_list: { '420100': '武汉市', '441900': '东莞市' },
      county_list: {
        '420102': '江岸区',
        '429004': '仙桃市',
      },
    }

    const tree = buildRegionTree(custom, 3)
    const hubei = tree.find((n) => n.value === '420000')
    expect(hubei?.children?.map((n) => n.value)).toEqual(['420100', '429004'])
    expect(hubei?.children?.[0].children?.map((n) => n.value)).toEqual(['420102'])
    expect(hubei?.children?.[1].children).toBeUndefined()

    // 广东东莞在本用例中没有区县记录，因此 children 必须为 undefined 而不是 []
    const guangdong = tree.find((n) => n.value === '440000')
    expect(guangdong?.children?.[0].value).toBe('441900')
    expect(guangdong?.children?.[0].children).toBeUndefined()
  })

  it('支持按 level 1 / 2 裁剪层级', () => {
    const level1 = buildRegionTree(areaList, 1)
    expect(level1.every((p) => p.children === undefined)).toBe(true)

    const level2 = buildRegionTree(areaList, 2)
    const zhejiang = level2.find((p) => p.value === '330000')
    expect(zhejiang?.children?.length).toBeGreaterThan(0)
    expect(zhejiang?.children?.every((c) => c.children === undefined)).toBe(true)
  })
})

describe('路径查询与搜索辅助函数', () => {
  const tree = buildRegionTree(areaList, 3)

  it('可通过末级编码反查编码路径并格式化拼接文案', () => {
    const codes = findRegionCodesByCode(tree, '330106')
    expect(codes).toEqual(['330000', '330100', '330106'])
    expect(formatRegionLabels(tree, codes)).toBe('浙江省 / 杭州市 / 西湖区')
    expect(formatRegionLabels(tree, codes, '-')).toBe('浙江省-杭州市-西湖区')
    expect(formatRegionLabels(tree, null)).toBe('')
  })

  it('编码不完整或不存在时安全停止并过滤不存在节点', () => {
    expect(findRegionPathByCode(tree, '999999')).toEqual([])
    expect(resolveRegionOptionsByCodes(tree, ['330000', '339999', '330106']).map((n) => n.value)).toEqual(['330000'])
  })

  it('filterRegionPath 支持按汉字名称（不区分大小写）和 6 位区划编码检索', () => {
    const path = findRegionPathByCode(tree, '110105')
    expect(filterRegionPath('', path)).toBe(true)
    expect(filterRegionPath('朝阳', path)).toBe(true)
    expect(filterRegionPath('110105', path)).toBe(true)
    expect(filterRegionPath('110000', path)).toBe(true)
    expect(filterRegionPath('浦东', path)).toBe(false)
  })
})

describe('loadRegionTree 动态加载、缓存与失败重试', () => {
  it('并发调用只导入一次数据，并在失败后允许重新加载', async () => {
    vi.resetModules()
    const sample: RegionAreaList = {
      province_list: { '110000': '北京市' },
      city_list: { '110100': '北京市' },
      county_list: { '110101': '东城区' },
    }
    const readAreaList = vi
      .fn<() => RegionAreaList>()
      .mockImplementationOnce(() => {
        throw new Error('chunk failed')
      })
      .mockImplementation(() => sample)

    vi.doMock('@vant/area-data', () => ({
      get areaList() {
        return readAreaList()
      },
    }))

    const regionMod = await import('./region')
    await expect(regionMod.loadRegionTree(3)).rejects.toThrow('chunk failed')

    const [first, second] = await Promise.all([regionMod.loadRegionTree(3), regionMod.loadRegionTree(3)])
    expect(first).toBe(second)
    expect(first[0].label).toBe('北京市')
    expect(readAreaList).toHaveBeenCalledTimes(2)
  })
})
