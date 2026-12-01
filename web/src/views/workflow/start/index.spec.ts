import { afterEach, describe, expect, it, vi } from 'vitest'
import { createApp, defineComponent, h, nextTick, type App } from 'vue'
import { createI18n } from 'vue-i18n'
import zhCN from '@/locales/zh-CN'
import StartPage from './index.vue'

const startable = vi.hoisted(() => vi.fn().mockResolvedValue([]))
const startableDetail = vi.hoisted(() => vi.fn())
const start = vi.hoisted(() => vi.fn().mockResolvedValue({ instanceId: 10 }))
const definitionOptions = vi.hoisted(() => ({ current: [] as Array<{ label: string; value: number | string }> }))
const routeState = vi.hoisted(() => ({ query: {} as { definitionId?: string } }))

vi.mock('@/api', async (importOriginal) => ({
  ...await importOriginal<typeof import('@/api')>(),
  wfInstanceApi: { startable, startableDetail, start },
}))
vi.mock('vue-router', () => ({
  useRoute: () => routeState,
  useRouter: () => ({ push: vi.fn() }),
}))
vi.mock('naive-ui', async (importOriginal) => ({
  ...await importOriginal<typeof import('naive-ui')>(),
  useMessage: () => ({ error: vi.fn(), success: vi.fn() }),
  NSelect: defineComponent({
    props: { options: Array },
    emits: ['update:value'],
    setup: (props, { emit }) => () => {
      definitionOptions.current = (props.options ?? []) as Array<{ label: string; value: number | string }>
      return h('div', [
        h('button', { 'data-testid': 'definition-1', onClick: () => emit('update:value', 1) }, 'one'),
        h('button', { 'data-testid': 'definition-2', onClick: () => emit('update:value', 2) }, 'two'),
        h('button', {
          'data-testid': 'definition-large',
          onClick: () => emit('update:value', '9007199254740993'),
        }, 'large'),
      ])
    },
  }),
}))
vi.mock('@/components/AppIcon.vue', () => ({ default: defineComponent({ render: () => h('span') }) }))
vi.mock('@/components/UserSelect/index.vue', () => ({ default: defineComponent({ render: () => h('span') }) }))
vi.mock('../components/WfFormMount.vue', () => ({
  default: defineComponent({
    props: { formComponent: String },
    setup: (props) => () => h('div', { 'data-testid': 'form-component' }, props.formComponent),
  }),
}))

let app: App<Element> | undefined
afterEach(() => {
  app?.unmount()
  app = undefined
  startableDetail.mockReset()
  start.mockClear()
  definitionOptions.current = []
  routeState.query = {}
  document.body.replaceChildren()
})

describe('workflow start definition loading', () => {
  it('keeps the latest definition when an older request finishes last', async () => {
    let resolveFirst!: (value: object) => void
    let resolveSecond!: (value: object) => void
    startableDetail.mockImplementation((id: number) => new Promise((resolve) => {
      if (id === 1) resolveFirst = resolve
      else resolveSecond = resolve
    }))
    const host = document.createElement('div')
    document.body.append(host)
    app = createApp(StartPage)
    app.use(createI18n({ legacy: false, locale: 'zh-CN', messages: { 'zh-CN': zhCN } }))
    app.mount(host)

    host.querySelector<HTMLButtonElement>('[data-testid="definition-1"]')!.click()
    await nextTick()
    host.querySelector<HTMLButtonElement>('[data-testid="definition-2"]')!.click()
    await nextTick()
    resolveSecond({ formComponent: 'form-b', model: null })
    await nextTick()
    resolveFirst({ formComponent: 'form-a', model: null })
    await nextTick()

    expect(host.querySelector('[data-testid="form-component"]')?.textContent).toBe('form-b')
  })

  it('renders the may-block notice as a resolved alert', async () => {
    const warnings: string[] = []
    startableDetail.mockResolvedValue({ mayBlockWithoutApprover: true, model: null, formComponent: null })
    const host = document.createElement('div')
    document.body.append(host)
    app = createApp(StartPage)
    app.config.warnHandler = (msg) => warnings.push(msg)
    app.use(createI18n({ legacy: false, locale: 'zh-CN', messages: { 'zh-CN': zhCN } }))
    app.mount(host)

    host.querySelector<HTMLButtonElement>('[data-testid="definition-1"]')!.click()
    await vi.waitFor(() => {
      expect(host.querySelector('.n-alert')?.textContent).toContain('如果某个节点找不到审批人')
    })
    expect(warnings.join('\n')).not.toContain('n-alert')
  })

  it('保留超过安全整数范围的流程定义字符串 Id', async () => {
    const id = '9007199254740993'
    startable.mockResolvedValueOnce([{ id, name: '大 Id 流程' }])
    const host = document.createElement('div')
    document.body.append(host)
    app = createApp(StartPage)
    app.use(createI18n({ legacy: false, locale: 'zh-CN', messages: { 'zh-CN': zhCN } }))
    app.mount(host)

    await vi.waitFor(() => {
      expect(definitionOptions.current).toContainEqual(expect.objectContaining({ value: id }))
    })
  })

  it('URL 中的安全定义 Id 恢复为 number 并匹配下拉选项', async () => {
    routeState.query = { definitionId: '42' }
    startable.mockResolvedValueOnce([{ id: 42, name: '安全 Id 流程' }])
    startableDetail.mockResolvedValueOnce({ model: null, formComponent: null })
    const host = document.createElement('div')
    document.body.append(host)
    app = createApp(StartPage)
    app.use(createI18n({ legacy: false, locale: 'zh-CN', messages: { 'zh-CN': zhCN } }))
    app.mount(host)

    await vi.waitFor(() => expect(startableDetail).toHaveBeenCalledWith(42))
  })

  it.each([
    ['number', 'definition-1', 1],
    ['string', 'definition-large', '9007199254740993'],
  ])('选择 %s 类型的流程定义 Id 后可以提交发起', async (_type, testId, definitionId) => {
    startableDetail.mockResolvedValueOnce({ model: null, formComponent: null })
    const host = document.createElement('div')
    document.body.append(host)
    app = createApp(StartPage)
    app.use(createI18n({ legacy: false, locale: 'zh-CN', messages: { 'zh-CN': zhCN } }))
    app.mount(host)

    host.querySelector<HTMLButtonElement>(`[data-testid="${testId}"]`)!.click()
    await vi.waitFor(() => expect(startableDetail).toHaveBeenCalledWith(definitionId))
    const submitButton = Array.from(host.querySelectorAll<HTMLButtonElement>('button'))
      .find((button) => button.textContent?.includes('提交发起'))
    expect(submitButton).toBeDefined()
    await vi.waitFor(() => expect(submitButton!.disabled).toBe(false))
    submitButton!.click()

    await vi.waitFor(() => {
      expect(start).toHaveBeenCalledWith(expect.objectContaining({ definitionId }))
    })
  })
})
