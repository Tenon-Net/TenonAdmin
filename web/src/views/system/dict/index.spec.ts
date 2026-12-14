import { afterEach, expect, it, vi } from 'vitest'
import { createApp, defineComponent, h, type App, type PropType } from 'vue'
import { createI18n } from 'vue-i18n'
import { NDataTable, type DataTableColumns } from 'naive-ui'
import zhCN from '@/locales/zh-CN'
import type { SysDictItem, SysDictType } from '@/types/api'
import DictPage from './index.vue'

const systemType: SysDictType = { id: 1, code: 'fixed', name: '内置类型', sort: 0, enabled: true, isSystem: true }
const normalType: SysDictType = { id: 2, code: 'normal', name: '普通类型', sort: 1, enabled: true }
const items: SysDictItem[] = [
  { id: 11, dictTypeCode: 'fixed', label: '内置项', value: 'locked', sort: 0, enabled: true, isSystem: true },
  { id: 12, dictTypeCode: 'fixed', label: '普通项', value: 'editable', sort: 1, enabled: true },
]

vi.mock('@/api', () => ({
  ApiError: class ApiError extends Error {},
  dictAdminApi: { items: async () => items },
}))
vi.mock('@/stores/auth', () => ({ useAuthStore: () => ({ hasPerm: () => true }) }))
vi.mock('@/stores/dict', () => ({ useDictStore: () => ({ invalidate: vi.fn() }) }))
vi.mock('@/composables/useConfirm', () => ({ useConfirm: () => ({ ask: vi.fn(), run: vi.fn() }) }))
vi.mock('@/components/AppIcon.vue', () => ({ default: defineComponent(() => () => null) }))
vi.mock('naive-ui', async (importOriginal) => ({
  ...await importOriginal<typeof import('naive-ui')>(),
  useMessage: () => ({ error: vi.fn(), success: vi.fn() }),
}))
vi.mock('tenon-naive-pro-table', () => ({
  ProTable: defineComponent({
    inheritAttrs: false,
    props: { columns: { type: Array as PropType<DataTableColumns<SysDictType>>, required: true } },
    emits: ['row-click'],
    setup(props, { emit }) {
      return () => h(NDataTable, {
        columns: props.columns,
        data: [systemType, normalType],
        rowKey: (row: SysDictType) => row.id,
        rowProps: (row: SysDictType) => ({ onClick: () => emit('row-click', row) }),
      })
    },
  }),
}))
vi.mock('@/components/FormContainer/index.vue', () => ({
  default: defineComponent({
    props: { show: Boolean, title: String },
    setup(props, { slots }) {
      return () => props.show ? h('section', { 'aria-label': props.title }, slots.default?.()) : null
    },
  }),
}))

let app: App<Element> | undefined
let host: HTMLDivElement | undefined

afterEach(() => {
  app?.unmount()
  host?.remove()
})

function mount() {
  host = document.createElement('div')
  document.body.append(host)
  app = createApp(DictPage)
  app.directive('auth', () => undefined)
  app.use(createI18n({ legacy: false, locale: 'zh-CN', messages: { 'zh-CN': zhCN } }))
  app.mount(host)
  return host
}

function rowWithText(root: ParentNode, text: string) {
  return Array.from(root.querySelectorAll('tr')).find((row) => row.textContent?.includes(text))
}

function buttonWithText(root: ParentNode, text: string) {
  return Array.from(root.querySelectorAll('button')).find((button) => button.textContent?.trim() === text)
}

function expectRowProtected(row: HTMLTableRowElement, isProtected: boolean) {
  expect(buttonWithText(row, '删除')?.disabled).toBe(isProtected)
  expect(row.querySelector('[role="checkbox"]')?.hasAttribute('tabindex')).toBe(!isProtected)
  expect(row.querySelector('[role="switch"]')?.hasAttribute('tabindex')).toBe(!isProtected)
}

it('锁定内置类型和字典项的删除、勾选、启停及编码，保留展示字段编辑', async () => {
  const root = mount()
  const typeRow = rowWithText(root, systemType.name)!
  expectRowProtected(typeRow, true)
  expectRowProtected(rowWithText(root, normalType.name)!, false)
  buttonWithText(typeRow, '编辑')!.click()

  const typeCode = await vi.waitFor(() => {
    const input = root.querySelector<HTMLInputElement>('section input[placeholder="类型编码"]')
    expect(input).toBeTruthy()
    return input!
  })
  const typeForm = typeCode.closest('section')!
  expect(typeCode.disabled).toBe(true)
  expect(typeForm.querySelector<HTMLInputElement>('input[placeholder="类型名称"]')?.disabled).toBe(false)
  expect(typeForm.querySelector('[role="switch"]')?.hasAttribute('tabindex')).toBe(false)

  typeRow.click()
  const itemRow = await vi.waitFor(() => {
    const row = rowWithText(root, items[0].label)
    expect(row).toBeTruthy()
    return row!
  })
  expectRowProtected(itemRow, true)
  expectRowProtected(rowWithText(root, items[1].label)!, false)
  buttonWithText(itemRow, '编辑')!.click()

  await vi.waitFor(() => {
    const itemValue = root.querySelector<HTMLInputElement>('section input[placeholder="值"]')
    const itemForm = itemValue?.closest('section')
    expect(itemValue?.disabled).toBe(true)
    expect(itemForm?.querySelector<HTMLInputElement>('input[placeholder="显示文本"]')?.disabled).toBe(false)
    expect(itemForm?.querySelector('[role="switch"]')?.hasAttribute('tabindex')).toBe(false)
  })
})
