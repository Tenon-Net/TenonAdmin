import { describe, it, expect } from 'vitest'
import { MenuType, type MenuTreeNode } from '@/types/menu'
import type { PermissionRouteItem } from '@/types/api'
import {
  CONSUMER_SEED_MIN,
  computeSnowflakeFloor,
  extractRoutePrefix,
  findUnmountedRoutes,
  generateMenuSeedCode,
  groupRoutesByPrefix,
  isBuiltInSeedId,
  isValidConsumerSeedId,
  suggestButtonTitleKey,
  suggestParentIdForPrefix,
} from './menuSeedTools'

const makeNode = (
  id: number | string,
  parentId: number | string,
  type: MenuType,
  over: Partial<MenuTreeNode> = {},
  children: MenuTreeNode[] = [],
): MenuTreeNode => ({
  id,
  parentId,
  type,
  title: `Node-${id}`,
  permission: '',
  sort: 1,
  enabled: true,
  moduleId: null,
  path: null,
  component: null,
  icon: null,
  visible: true,
  children,
  ...over,
})

const TREE: MenuTreeNode[] = [
  makeNode(10, 0, MenuType.Catalog, { title: '组织管理', moduleId: 1 }, [
    makeNode(15, 10, MenuType.Menu, { title: '用户管理', path: '/system/user' }, [
      makeNode(50, 15, MenuType.Button, { title: '用户-分页', permission: 'GET:/api/v1/sys/user/page' }),
    ]),
  ]),
  makeNode('7281930471829301234', 0, MenuType.Catalog, { title: '业务中心', moduleId: 2, sort: 2 }, [
    makeNode('7281930471829301235', '7281930471829301234', MenuType.Menu, { title: '订单管理', path: '/biz/orders' }, [
      makeNode('7281930471829301236', '7281930471829301235', MenuType.Button, {
        title: '订单-分页',
        permission: 'GET:/api/v1/biz/orders/page',
        sort: 1,
      }),
    ]),
  ]),
]

const ROUTES: PermissionRouteItem[] = [
  { code: 'GET:/api/v1/sys/user/page', method: 'GET', path: '/api/v1/sys/user/page' },
  { code: 'GET:/api/v1/biz/orders/page', method: 'GET', path: '/api/v1/biz/orders/page' },
  { code: 'POST:/api/v1/biz/orders/add', method: 'POST', path: '/api/v1/biz/orders/add' },
  { code: 'GET:/api/v1/biz/orders/export', method: 'GET', path: '/api/v1/biz/orders/export' },
  { code: 'DELETE:/api/v1/biz/orders/{id}', method: 'DELETE', path: '/api/v1/biz/orders/{id}' },
]

describe('isBuiltInSeedId', () => {
  it('正确识别 [1, 999] 与超出安全整数的雪花 Id', () => {
    expect(isBuiltInSeedId(1)).toBe(true)
    expect(isBuiltInSeedId('999')).toBe(true)
    expect(isBuiltInSeedId(0)).toBe(false)
    expect(isBuiltInSeedId(1000)).toBe(false)
    expect(isBuiltInSeedId('9007199254740993')).toBe(false)
  })
})

describe('findUnmountedRoutes & extractRoutePrefix', () => {
  it('过滤已挂载路由并按三段/四段惯例提取前缀', () => {
    const unmounted = findUnmountedRoutes(ROUTES, TREE)
    expect(unmounted.map((r) => r.code)).toEqual([
      'POST:/api/v1/biz/orders/add',
      'GET:/api/v1/biz/orders/export',
      'DELETE:/api/v1/biz/orders/{id}',
    ])

    expect(extractRoutePrefix('/api/v1/sys/user/page')).toBe('/api/v1/sys/user')
    expect(extractRoutePrefix('/api/v1/orders/page')).toBe('/api/v1/orders')
    expect(extractRoutePrefix('/api/v1/orders/{id:long}')).toBe('/api/v1/orders')
    expect(extractRoutePrefix('/api/v1/ping')).toBe('/api/v1/ping')

    const groups = groupRoutesByPrefix(unmounted)
    expect(groups).toHaveLength(1)
    expect(groups[0].prefix).toBe('/api/v1/biz/orders')
  })
})

describe('suggestButtonTitleKey & suggestParentIdForPrefix', () => {
  it('结合路径后缀推荐按钮名称并命中已有同前缀父页面', () => {
    expect(suggestButtonTitleKey({ code: 'GET:/api/v1/x/page', method: 'GET', path: '/api/v1/x/page' })).toBe('menu.btnPage')
    expect(suggestButtonTitleKey({ code: 'GET:/api/v1/x/{id:long}', method: 'GET', path: '/api/v1/x/{id:long}' })).toBe('menu.btnDetail')
    expect(suggestButtonTitleKey({ code: 'GET:/api/v1/x/export', method: 'GET', path: '/api/v1/x/export' })).toBe('menu.btnExport')
    expect(suggestButtonTitleKey({ code: 'POST:/api/v1/x/batch-delete', method: 'POST', path: '/api/v1/x/batch-delete' })).toBe('menu.btnBatchDelete')
    expect(suggestParentIdForPrefix(TREE, '/api/v1/biz/orders')).toBe('7281930471829301235')
  })
})

describe('generateMenuSeedCode', () => {
  it('默认跳过内置节点、从消费方起始号段分配常量并生成 ISeedData<SysMenu>', () => {
    const res = generateMenuSeedCode(TREE, { startId: CONSUMER_SEED_MIN, excludeBuiltIn: true })
    expect(res.itemCount).toBe(3)
    expect(res.skippedBuiltInCount).toBe(3)
    expect(res.code).toContain('public sealed class AppMenuSeed : ISeedData<SysMenu>')
    expect(res.code).toContain('private const long Node1Id = TenonSeedIds.ConsumerMin; // 业务中心')
    expect(res.code).toContain('ParentId = Node1Id')
    expect(res.code).toContain('ModuleId = 2')
  })

  it('子树导出若挂在内置父节点下保留内置 ParentId 并支持起始 Id 钳制', () => {
    const customUnderBuiltIn = makeNode('7281930471829302000', 10, MenuType.Menu, {
      title: '团队"管理"\\测试',
      path: '/system/team',
    })
    const res = generateMenuSeedCode([makeNode(10, 0, MenuType.Catalog, { moduleId: 1 }, [customUnderBuiltIn])], {
      rootId: '7281930471829302000',
      startId: 500, // 应钳制到 >= 1000
      namespaceName: '123Invalid.App',
      className: 'My-Seed!',
    })
    expect(res.itemCount).toBe(1)
    expect(res.code).toContain('namespace _123Invalid.App;')
    expect(res.code).toContain('public sealed class MySeed : ISeedData<SysMenu>')
    expect(res.code).toContain('Id = TenonSeedIds.ConsumerMin')
    expect(res.code).toContain('ParentId = 10')
    expect(res.code).toContain('Title = "团队\\"管理\\"\\\\测试"')
  })

  it('基于动态雪花地板识别合法大号段消费者种子 Id，避免 10^12 误判与重复导出漂移', () => {
    const floor = computeSnowflakeFloor(Date.UTC(2026, 11, 7, 12, 0, 0))
    expect(floor).toBe(878508433408000n)
    expect(isValidConsumerSeedId('878508433408000', floor)).toBe(false)
    expect(isValidConsumerSeedId(999, floor)).toBe(false)
    expect(isValidConsumerSeedId(1000, floor)).toBe(true)
    expect(isValidConsumerSeedId('1000000000000', floor)).toBe(true)
    expect(isValidConsumerSeedId('9007199254740993', floor)).toBe(false)

    const largeConsumerTree: MenuTreeNode[] = [
      makeNode('7281930471829309999', 0, MenuType.Menu, { title: '新增雪花页', moduleId: 2 }),
      makeNode('1000000000000', 0, MenuType.Catalog, { title: '大号段目录', moduleId: 2 }, [
        makeNode('1000000000001', '1000000000000', MenuType.Menu, { title: '大号段子页' }),
      ]),
    ]

    const fullRes = generateMenuSeedCode(largeConsumerTree, { startId: CONSUMER_SEED_MIN, snowflakeFloor: floor })
    expect(fullRes.itemCount).toBe(3)
    expect(fullRes.code).toContain('Id = TenonSeedIds.ConsumerMin, ParentId = 0, Type = MenuType.Menu, Title = "新增雪花页"')
    expect(fullRes.code).toContain('private const long Node1Id = 1000000000000L; // 大号段目录')
    expect(fullRes.code).toContain('Id = 1000000000001L, ParentId = Node1Id')

    // 单独导出其大号段子页子树时，原非内置父节点未在导出集合内，应提升为根并继承 ModuleId
    const subRes = generateMenuSeedCode(largeConsumerTree, { rootId: '1000000000001', snowflakeFloor: floor })
    expect(subRes.itemCount).toBe(1)
    expect(subRes.code).toContain('Id = 1000000000001L, ParentId = 0')
    expect(subRes.code).toContain('ModuleId = 2')

    // 导出界面创建的新建雪花子页子树（父节点同样小于当前地板且未随子树导出）时，不应保留悬空 ParentId
    const runtimeParentId = String(floor - 4096n)
    const runtimeTree: MenuTreeNode[] = [
      makeNode(runtimeParentId, 0, MenuType.Catalog, { title: '运行时新建目录', moduleId: 2 }, [
        makeNode('7281930471829309998', runtimeParentId, MenuType.Menu, { title: '运行时子页' }),
      ]),
    ]
    const runtimeSubRes = generateMenuSeedCode(runtimeTree, {
      rootId: '7281930471829309998',
      startId: CONSUMER_SEED_MIN,
      snowflakeFloor: floor,
    })
    expect(runtimeSubRes.code).toContain('Id = TenonSeedIds.ConsumerMin, ParentId = 0')
    expect(runtimeSubRes.code).toContain('ModuleId = 2')
    expect(runtimeSubRes.code).not.toContain(`ParentId = ${runtimeParentId}`)
  })

  it('renumber 模式按起始 Id 顺序重编，且未含自定义父目录时提升为根并保留继承的 ModuleId', () => {
    const res = generateMenuSeedCode(TREE, {
      rootId: '7281930471829301235',
      idStrategy: 'renumber',
      startId: CONSUMER_SEED_MIN,
    })
    expect(res.itemCount).toBe(2)
    expect(res.code).toContain('private const long Node1Id = TenonSeedIds.ConsumerMin; // 订单管理')
    expect(res.code).toContain('ParentId = 0, Type = MenuType.Menu, Title = "订单管理"')
    expect(res.code).toContain('ModuleId = 2')
  })

  it('多行菜单标题在常量注释中压缩为单行且字面量完整转义，不破坏 C# 语法', () => {
    const multilineTree: MenuTreeNode[] = [
      makeNode(1000, 0, MenuType.Catalog, { title: 'First line\r\nSecond line', moduleId: 2 }, [
        makeNode(1001, 1000, MenuType.Menu, { title: '子页' }),
      ]),
    ]
    const res = generateMenuSeedCode(multilineTree)
    expect(res.code).toContain('private const long Node1Id = TenonSeedIds.ConsumerMin; // First line Second line')
    expect(res.code).toContain('Title = "First line\\r\\nSecond line"')
    expect(res.code.split('\n').some((l) => l.trim().startsWith('Second line'))).toBe(false)
  })

  it('新分配 Id 触及或越过动态雪花地板时标记 overflowError 并阻断导出', () => {
    const smallTree: MenuTreeNode[] = [
      makeNode('7281930471829309001', 0, MenuType.Menu, { title: '页面 A', moduleId: 2 }),
      makeNode('7281930471829309002', 0, MenuType.Menu, { title: '页面 B', moduleId: 2 }),
    ]
    const res = generateMenuSeedCode(smallTree, {
      idStrategy: 'renumber',
      startId: 1001,
      snowflakeFloor: 1002n,
    })
    expect(res).toEqual({
      code: '',
      itemCount: 0,
      skippedBuiltInCount: 0,
      overflowError: true,
    })
  })

  it('命名空间或类名为 C# 保留关键字时自动加 @ 转义以生成可编译代码', () => {
    const simpleTree: MenuTreeNode[] = [
      makeNode(1000, 0, MenuType.Menu, { title: '测试页', moduleId: 2 }),
    ]
    const res = generateMenuSeedCode(simpleTree, {
      namespaceName: 'MyApp.@event.default',
      className: 'class',
    })
    expect(res.code).toContain('namespace MyApp.@event.@default;')
    expect(res.code).toContain('public sealed class @class : ISeedData<SysMenu>')
    expect(res.code).toContain('ServiceDescriptor.Transient<ISeedData, @class>()')
  })
})
