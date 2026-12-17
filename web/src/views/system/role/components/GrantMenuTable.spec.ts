import { afterEach, describe, expect, it, vi } from 'vitest'
import { createApp, defineComponent, h, nextTick, ref, type App, type PropType } from 'vue'
import { createI18n } from 'vue-i18n'
import zhCN from '@/locales/zh-CN'
import { MenuType, type MenuTreeNode } from '@/types/menu'
import type { ApiId, ModuleRow } from '@/types/api'
import GrantMenuTable from './GrantMenuTable.vue'

vi.mock('@/components/AppIcon.vue', () => ({ default: defineComponent(() => () => null) }))

vi.mock('naive-ui', () => ({
  NSelect: defineComponent({
    props: {
      value: { type: [Number, String, null] as PropType<ApiId | null>, default: null },
      options: { type: Array as PropType<Array<{ label: string; value: ApiId }>>, default: () => [] },
    },
    emits: ['update:value'],
    setup(props, { emit }) {
      return () => h(
        'select',
        {
          'data-testid': 'module-select',
          value: props.value == null ? '' : String(props.value),
          onChange: (event: Event) => {
            const raw = (event.target as HTMLSelectElement).value
            const matched = props.options.find((opt) => String(opt.value) === raw)
            emit('update:value', matched ? matched.value : raw)
          },
        },
        props.options.map((opt) =>
          h('option', { value: String(opt.value), 'data-module-option': String(opt.value) }, opt.label),
        ),
      )
    },
  }),
  NInput: defineComponent({
    props: { value: { type: String, default: '' } },
    emits: ['update:value'],
    setup(props, { emit }) {
      return () => h('input', {
        'data-testid': 'search-input',
        value: props.value,
        onInput: (event: Event) => emit('update:value', (event.target as HTMLInputElement).value),
      })
    },
  }),
  NButton: defineComponent({
    setup(_, { slots, attrs }) {
      return () => h('button', { type: 'button', ...attrs }, slots.default?.())
    },
  }),
  NCheckbox: defineComponent({
    props: {
      checked: { type: Boolean, default: false },
      indeterminate: { type: Boolean, default: false },
    },
    emits: ['update:checked'],
    setup(props, { emit, slots }) {
      return () => h('label', { class: 'mock-checkbox' }, [
        h('input', {
          type: 'checkbox',
          checked: props.checked,
          'data-indeterminate': String(props.indeterminate),
          onChange: (event: Event) => emit('update:checked', (event.target as HTMLInputElement).checked),
        }),
        slots.default?.(),
      ])
    },
  }),
}))

function makeModule(partial: Partial<ModuleRow> & Pick<ModuleRow, 'id' | 'title'>): ModuleRow {
  return {
    code: `mod_${partial.id}`,
    sort: 0,
    enabled: true,
    ...partial,
  }
}

function makeNode(partial: Partial<MenuTreeNode> & Pick<MenuTreeNode, 'id' | 'type' | 'title'>): MenuTreeNode {
  return {
    parentId: 0,
    permission: '',
    sort: 0,
    enabled: true,
    moduleId: null,
    visible: true,
    children: [],
    ...partial,
  }
}

let app: App<Element> | undefined
let host: HTMLDivElement | undefined

afterEach(() => {
  app?.unmount()
  app = undefined
  host?.remove()
  host = undefined
})

function mountTable(initial: {
  tree: MenuTreeNode[]
  granted: ApiId[]
  modules: ModuleRow[]
  defaultModuleId: ApiId
}) {
  const tree = ref<MenuTreeNode[]>(initial.tree)
  const granted = ref<ApiId[]>(initial.granted)
  const modules = ref<ModuleRow[]>(initial.modules)
  const defaultModuleId = ref<ApiId>(initial.defaultModuleId)
  const tableRef = ref<InstanceType<typeof GrantMenuTable> | null>(null)
  const onChecked = vi.fn((ids: ApiId[]) => {
    granted.value = ids
  })

  host = document.createElement('div')
  document.body.append(host)
  app = createApp(defineComponent({
    setup() {
      return () => h(GrantMenuTable, {
        ref: tableRef,
        tree: tree.value,
        granted: granted.value,
        modules: modules.value,
        defaultModuleId: defaultModuleId.value,
        'onUpdate:checked': onChecked,
      })
    },
  }))
  app.use(createI18n({ legacy: false, locale: 'zh-CN', messages: { 'zh-CN': zhCN } }))
  app.mount(host)

  return { host, tree, granted, modules, defaultModuleId, tableRef, onChecked }
}

function getModuleOptions(root: HTMLElement) {
  return Array.from(root.querySelectorAll<HTMLOptionElement>('[data-testid="module-select"] option')).map((opt) => ({
    value: opt.value,
    label: opt.textContent?.trim() ?? '',
  }))
}

async function selectModule(root: HTMLElement, value: ApiId) {
  const select = root.querySelector<HTMLSelectElement>('[data-testid="module-select"]')!
  select.value = String(value)
  select.dispatchEvent(new Event('change'))
  await nextTick()
}

async function clickCheckboxByLabel(root: HTMLElement, labelText: string) {
  const label = Array.from(root.querySelectorAll<HTMLLabelElement>('label.mock-checkbox')).find(
    (el) => el.textContent?.trim() === labelText,
  )
  expect(label, `未找到复选框: ${labelText}`).toBeTruthy()
  const input = label!.querySelector<HTMLInputElement>('input[type="checkbox"]')!
  input.checked = !input.checked
  input.dispatchEvent(new Event('change'))
  await nextTick()
}

describe('GrantMenuTable', () => {
  it('停用模块不出现在应用下拉选项，且无未分配启用节点时不出现「未分配」选项', async () => {
    const { host } = mountTable({
      modules: [
        makeModule({ id: 1, title: '系统管理', enabled: true }),
        makeModule({ id: 2, title: '已停用应用', enabled: false }),
      ],
      defaultModuleId: 2,
      granted: [],
      tree: [
        makeNode({
          id: 10,
          type: MenuType.Catalog,
          title: '权限中心',
          moduleId: 1,
          children: [
            makeNode({ id: 11, parentId: 10, type: MenuType.Menu, title: '角色管理', enabled: true }),
          ],
        }),
        // 未分配但已停用的目录
        makeNode({
          id: 20,
          type: MenuType.Catalog,
          title: '停用未分配目录',
          moduleId: null,
          enabled: false,
          children: [
            makeNode({ id: 21, parentId: 20, type: MenuType.Menu, title: '子菜单', enabled: true }),
          ],
        }),
        // 未分配且启用，但下属菜单全部停用（空目录）
        makeNode({
          id: 30,
          type: MenuType.Catalog,
          title: '空未分配目录',
          moduleId: null,
          enabled: true,
          children: [
            makeNode({ id: 31, parentId: 30, type: MenuType.Menu, title: '已停用子菜单', enabled: false }),
          ],
        }),
      ],
    })

    await nextTick()
    expect(getModuleOptions(host)).toEqual([{ value: '1', label: '系统管理' }])
    const select = host.querySelector<HTMLSelectElement>('[data-testid="module-select"]')!
    expect(select.value).toBe('1')
    expect(host.textContent).toContain('权限中心')
    expect(host.textContent).toContain('角色管理')
    expect(host.textContent).not.toContain('停用未分配目录')
    expect(host.textContent).not.toContain('空未分配目录')
  })

  it('存在未分配启用顶级节点时追加「未分配」选项并可切换查看', async () => {
    const { host } = mountTable({
      modules: [makeModule({ id: 1, title: '系统管理', enabled: true })],
      defaultModuleId: 1,
      granted: [],
      tree: [
        makeNode({
          id: 10,
          type: MenuType.Menu,
          title: '仪表盘',
          moduleId: 1,
        }),
        makeNode({
          id: 20,
          type: MenuType.Menu,
          title: '独立页面',
          moduleId: null,
        }),
      ],
    })

    await nextTick()
    expect(getModuleOptions(host)).toEqual([
      { value: '1', label: '系统管理' },
      { value: '0', label: zhCN.menu.moduleUnassigned },
    ])

    await selectModule(host, 0)
    expect(host.textContent).toContain('独立页面')
    expect(host.textContent).not.toContain('仪表盘')
  })

  it('过滤停用根目录、空目录、停用子菜单、停用按钮及归属停用模块的启用菜单，且勾选不会带入停用模块旧授权 ID', async () => {
    const { host, tableRef, onChecked } = mountTable({
      modules: [
        makeModule({ id: 1, title: '系统管理', enabled: true }),
        makeModule({ id: 2, title: '停用业务', enabled: false }),
      ],
      defaultModuleId: 1,
      granted: [10, 11, 112, 12, 121, 20, 21, 30, 31, 40, 41, 411],
      tree: [
        makeNode({
          id: 10,
          type: MenuType.Catalog,
          title: '系统目录',
          moduleId: 1,
          children: [
            makeNode({
              id: 11,
              parentId: 10,
              type: MenuType.Menu,
              title: '用户管理',
              enabled: true,
              children: [
                makeNode({ id: 111, parentId: 11, type: MenuType.Button, title: '新增用户', enabled: true }),
                makeNode({ id: 112, parentId: 11, type: MenuType.Button, title: '停用按钮', enabled: false }),
              ],
            }),
            makeNode({
              id: 12,
              parentId: 10,
              type: MenuType.Menu,
              title: '停用菜单',
              enabled: false,
              children: [
                makeNode({ id: 121, parentId: 12, type: MenuType.Button, title: '停用菜单下按钮', enabled: true }),
              ],
            }),
          ],
        }),
        makeNode({
          id: 20,
          type: MenuType.Catalog,
          title: '停用根目录',
          moduleId: 1,
          enabled: false,
          children: [
            makeNode({ id: 21, parentId: 20, type: MenuType.Menu, title: '停用目录下菜单', enabled: true }),
          ],
        }),
        makeNode({
          id: 30,
          type: MenuType.Catalog,
          title: '停用后变空目录',
          moduleId: 1,
          enabled: true,
          children: [
            makeNode({ id: 31, parentId: 30, type: MenuType.Menu, title: '唯一子菜单已停用', enabled: false }),
          ],
        }),
        // 节点本身 enabled=true，但归属停用模块 2
        makeNode({
          id: 40,
          type: MenuType.Catalog,
          title: '停用模块目录',
          moduleId: 2,
          enabled: true,
          children: [
            makeNode({
              id: 41,
              parentId: 40,
              type: MenuType.Menu,
              title: '停用模块启用菜单',
              enabled: true,
              children: [
                makeNode({ id: 411, parentId: 41, type: MenuType.Button, title: '停用模块按钮', enabled: true }),
              ],
            }),
          ],
        }),
      ],
    })

    await nextTick()
    const text = host.textContent ?? ''
    expect(text).toContain('系统目录')
    expect(text).toContain('用户管理')
    expect(text).toContain('新增用户')
    expect(text).not.toContain('停用按钮')
    expect(text).not.toContain('停用菜单')
    expect(text).not.toContain('停用根目录')
    expect(text).not.toContain('停用后变空目录')
    expect(text).not.toContain('停用模块目录')
    expect(text).not.toContain('停用模块启用菜单')

    // 勾选「新增用户」后，收集结果仅保留启用树中的有效授权，不带入停用模块或停用节点旧 ID
    await clickCheckboxByLabel(host, '新增用户')
    expect(onChecked).toHaveBeenLastCalledWith([10, 11, 111])
    expect(tableRef.value?.collectChecked()).toEqual([10, 11, 111])
  })

  it('跨多个启用应用勾选时完整收集双应用勾选结果，且顶级菜单（MenuType.Menu）ID 不重复', async () => {
    const { host, tableRef, onChecked } = mountTable({
      modules: [
        makeModule({ id: 1, title: '系统应用', enabled: true }),
        makeModule({ id: 2, title: '业务应用', enabled: true }),
      ],
      defaultModuleId: 1,
      granted: [],
      tree: [
        makeNode({
          id: 100,
          type: MenuType.Menu,
          title: '工作台',
          moduleId: 1,
          children: [
            makeNode({ id: 101, parentId: 100, type: MenuType.Button, title: '查看统计', enabled: true }),
          ],
        }),
        makeNode({
          id: 102,
          type: MenuType.Menu,
          title: '快捷入口',
          moduleId: 1,
          children: [],
        }),
        makeNode({
          id: 200,
          type: MenuType.Catalog,
          title: '业务管理',
          moduleId: 2,
          children: [
            makeNode({
              id: 201,
              parentId: 200,
              type: MenuType.Menu,
              title: '订单列表',
              enabled: true,
              children: [
                makeNode({ id: 202, parentId: 201, type: MenuType.Button, title: '导出订单', enabled: true }),
              ],
            }),
          ],
        }),
      ],
    })

    await nextTick()
    // 勾选顶级菜单「工作台」（带按钮）与「快捷入口」（无按钮）
    const workbenchCatalogCheckbox = host.querySelector<HTMLInputElement>('.grant-group > .col-catalog input[type="checkbox"]')!
    workbenchCatalogCheckbox.checked = true
    workbenchCatalogCheckbox.dispatchEvent(new Event('change'))
    await nextTick()
    expect(onChecked).toHaveBeenLastCalledWith([100, 101])

    const quickEntryCatalogCheckbox = host.querySelectorAll<HTMLInputElement>('.grant-group > .col-catalog input[type="checkbox"]')[1]!
    quickEntryCatalogCheckbox.checked = true
    quickEntryCatalogCheckbox.dispatchEvent(new Event('change'))
    await nextTick()
    expect(onChecked).toHaveBeenLastCalledWith([100, 101, 102])

    // 切换到「业务应用」并勾选「订单列表」
    await selectModule(host, 2)
    await clickCheckboxByLabel(host, '订单列表')

    const expected = [100, 101, 102, 200, 201, 202]
    expect(onChecked).toHaveBeenLastCalledWith(expected)
    expect(tableRef.value?.collectChecked()).toEqual(expected)
    expect(new Set(expected).size).toBe(expected.length)
  })

  it('模块列表动态变更导致当前选中应用失效时，自动回落到有效应用选项', async () => {
    const { host, modules, tableRef } = mountTable({
      modules: [
        makeModule({ id: 1, title: '系统应用', enabled: true }),
        makeModule({ id: 2, title: '业务应用', enabled: true }),
      ],
      defaultModuleId: 2,
      granted: [200, 201],
      tree: [
        makeNode({
          id: 100,
          type: MenuType.Menu,
          title: '工作台',
          moduleId: 1,
        }),
        makeNode({
          id: 200,
          type: MenuType.Catalog,
          title: '业务管理',
          moduleId: 2,
          children: [
            makeNode({ id: 201, parentId: 200, type: MenuType.Menu, title: '订单列表', enabled: true }),
          ],
        }),
      ],
    })

    await nextTick()
    const select = host.querySelector<HTMLSelectElement>('[data-testid="module-select"]')!
    expect(select.value).toBe('2')

    // 模拟业务应用被停用
    modules.value = [
      makeModule({ id: 1, title: '系统应用', enabled: true }),
      makeModule({ id: 2, title: '业务应用', enabled: false }),
    ]
    await nextTick()

    expect(getModuleOptions(host)).toEqual([{ value: '1', label: '系统应用' }])
    expect(select.value).toBe('1')
    expect(host.textContent).toContain('工作台')
    expect(host.textContent).not.toContain('业务管理')
    expect(tableRef.value?.collectChecked()).toEqual([])
  })
})
