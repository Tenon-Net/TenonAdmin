import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createApp, defineComponent, h, nextTick, type App } from 'vue'
import { createI18n } from 'vue-i18n'
import zhCN from '@/locales/zh-CN'

const push = vi.hoisted(() => vi.fn())
const warning = vi.hoisted(() => vi.fn())
const get = vi.hoisted(() => vi.fn())
const forceTransfer = vi.hoisted(() => vi.fn())
const forceReturn = vi.hoisted(() => vi.fn())
const terminate = vi.hoisted(() => vi.fn())
const skip = vi.hoisted(() => vi.fn())
const fixture = vi.hoisted(() => ({
  instanceId: '9007199254740993' as string | number,
  userId: '9007199254740999' as string | number,
  returnedToStarter: false,
}))

vi.mock('vue-router', () => ({ useRouter: () => ({ push }) }))
vi.mock('@/stores/auth', () => ({ useAuthStore: () => ({ hasPerm: () => true }) }))
vi.mock('@/components/AppIcon.vue', () => ({ default: { render: () => null } }))
vi.mock('@/api', async (importOriginal) => ({
  ...await importOriginal<typeof import('@/api')>(),
  wfInstanceApi: { monitor: vi.fn(), get, forceTransfer, forceReturn, terminate, skip },
  wfMobileShareApi: { page: vi.fn().mockResolvedValue({ items: [], total: 0 }), revoke: vi.fn() },
  wfOutboxApi: { page: vi.fn().mockResolvedValue({ items: [], total: 0 }), replay: vi.fn() },
}))
vi.mock('naive-ui', async (importOriginal) => {
  const actual = await importOriginal<typeof import('naive-ui')>()
  return {
    ...actual,
    useMessage: () => ({ error: vi.fn(), success: vi.fn(), warning }),
    NInput: defineComponent({
      props: { value: String },
      emits: ['update:value'],
      setup(props, { emit }) {
        return () => h('textarea', {
          'data-testid': 'reason',
          value: props.value ?? '',
          onInput: (event: Event) => emit('update:value', (event.target as HTMLTextAreaElement).value),
        })
      },
    }),
  }
})
vi.mock('tenon-naive-pro-table', () => ({
  ProTable: defineComponent({
    name: 'ProTable',
    props: { columns: { type: Array, required: true } },
    emits: ['row-click'],
    setup(props, { emit }) {
      return () => {
        const columns = props.columns as Array<{ key?: string; render?: (row: { id: string | number; status: number; returnedToStarter?: boolean }) => unknown }>
        const row = { id: fixture.instanceId, status: 1, returnedToStarter: fixture.returnedToStarter }
        const rendered = columns.find((column) => column.key === 'op')?.render?.(row)
        const buttons = Array.isArray(rendered) ? rendered : rendered == null ? [] : [rendered]
        return h('div', [
          h('button', { onClick: () => emit('row-click', row) }, 'row-click'),
          ...buttons,
        ])
      }
    },
  }),
}))
vi.mock('@/components/UserSelect/index.vue', () => ({
  default: defineComponent({
    name: 'UserSelect',
    emits: ['update:value'],
    setup(_, { emit }) {
      return () => h('button', { type: 'button', onClick: () => emit('update:value', fixture.userId) }, 'pick-user')
    },
  }),
}))

import MonitorPage from './index.vue'

const snowflake = '9007199254740993'
const targetUser = '9007199254740999'

let app: App<Element> | undefined
let host: HTMLDivElement | undefined

beforeEach(() => {
  vi.clearAllMocks()
  fixture.instanceId = snowflake
  fixture.userId = targetUser
  fixture.returnedToStarter = false
  get.mockResolvedValue({
    currentTasks: [{ nodeId: 'approval', nodeName: '审批' }],
    visitedNodeIds: ['start', 'approval'],
    model: { version: 1, root: { id: 'start', type: 'start', name: '', next: { id: 'approval', type: 'approval', name: '审批', next: null } } },
  })
  forceTransfer.mockResolvedValue({})
  forceReturn.mockResolvedValue({})
  terminate.mockResolvedValue({})
  skip.mockResolvedValue({})
})

afterEach(() => {
  app?.unmount()
  app = undefined
  host?.remove()
  host = undefined
})

function mount() {
  host = document.createElement('div')
  document.body.append(host)
  app = createApp(MonitorPage)
  app.use(createI18n({ legacy: false, locale: 'zh-CN', messages: { 'zh-CN': zhCN } }))
  app.mount(host)
}

function clickButton(label: string) {
  const button = [...document.querySelectorAll('button')].find((item) => item.textContent?.includes(label))
  if (!button) throw new Error(`missing button ${label}`)
  button.click()
}

async function clickAdminAction(label: string) {
  clickButton('更多')
  await nextTick()
  const option = [...document.querySelectorAll<HTMLElement>('.n-dropdown-option-body')].find(
    (item) => item.textContent?.trim() === label,
  )
  if (!option) throw new Error(`missing dropdown option ${label}`)
  option.click()
  await nextTick()
}

async function fillReason(text: string) {
  await nextTick()
  const input = document.querySelector<HTMLTextAreaElement>('[data-testid="reason"]')
  if (!input) throw new Error('missing reason')
  input.value = text
  input.dispatchEvent(new Event('input'))
  await nextTick()
}

describe('workflow monitor large ids', () => {
  it('keeps the instance id in the detail url', async () => {
    mount()
    clickButton('查看')
    expect(push).toHaveBeenCalledWith(`/workflow/instance/${snowflake}/detail`)
    clickButton('row-click')
    expect(push).toHaveBeenLastCalledWith(`/workflow/instance/${snowflake}/detail`)
  })

  it('sends the original instance id and target user id on force transfer', async () => {
    mount()
    await clickAdminAction('强制转办')
    await Promise.resolve()
    expect(get).toHaveBeenCalledWith(snowflake)
    clickButton('pick-user')
    await fillReason('转给财务')
    clickButton('确定')
    await nextTick()
    await Promise.resolve()
    expect(forceTransfer).toHaveBeenCalledWith({
      instanceId: snowflake,
      toUserId: targetUser,
      reason: '转给财务',
      nodeId: 'approval',
      requestId: expect.any(String),
    })
  })

  it('sends the original instance id on terminate and skip', async () => {
    mount()
    await clickAdminAction('终止')
    await fillReason('结束')
    clickButton('确定')
    await nextTick()
    await Promise.resolve()
    expect(terminate).toHaveBeenCalledWith({
      instanceId: snowflake,
      reason: '结束',
      requestId: expect.any(String),
    })
    expect(get).not.toHaveBeenCalled()

    terminate.mockClear()
    await clickAdminAction('跳过节点')
    await Promise.resolve()
    expect(get).toHaveBeenCalledWith(snowflake)
    await fillReason('跳过')
    clickButton('确定')
    await nextTick()
    await Promise.resolve()
    expect(skip).toHaveBeenCalledWith({
      instanceId: snowflake,
      reason: '跳过',
      nodeId: 'approval',
      requestId: expect.any(String),
    })
  })

  it('keeps safe integer ids as numbers', async () => {
    fixture.instanceId = 42
    fixture.userId = 7
    mount()
    await clickAdminAction('强制转办')
    await Promise.resolve()
    expect(get).toHaveBeenCalledWith(42)
    clickButton('pick-user')
    await fillReason('转办')
    clickButton('确定')
    await nextTick()
    await Promise.resolve()
    expect(forceTransfer).toHaveBeenCalledWith({
      instanceId: 42,
      toUserId: 7,
      reason: '转办',
      nodeId: 'approval',
      requestId: expect.any(String),
    })
  })

  it('does not submit an unsafe number id', async () => {
    fixture.instanceId = Number.MAX_SAFE_INTEGER + 2
    mount()
    await clickAdminAction('终止')
    await fillReason('不能交')
    clickButton('确定')
    await nextTick()
    expect(terminate).not.toHaveBeenCalled()
    expect(warning).toHaveBeenCalled()
  })

  it('sends the original instance id on force return with default target', async () => {
    mount()
    await clickAdminAction('强制退回')
    await Promise.resolve()
    expect(get).toHaveBeenCalledWith(snowflake)
    await fillReason('需补充材料')
    clickButton('确定')
    await nextTick()
    await Promise.resolve()
    expect(forceReturn).toHaveBeenCalledWith({
      instanceId: snowflake,
      reason: '需补充材料',
      targetNodeId: null,
      requestId: expect.any(String),
    })
  })

  it('hides transfer, skip and force return when row is returnedToStarter', async () => {
    fixture.returnedToStarter = true
    mount()
    clickButton('更多')
    await nextTick()
    const labels = [...document.querySelectorAll<HTMLElement>('.n-dropdown-option-body')].map((item) => item.textContent?.trim())
    expect(labels).toEqual(['终止'])
  })

  it('disables confirm and shows empty hint when transfer has no available nodes', async () => {
    get.mockResolvedValueOnce({ currentTasks: [], blockedNodeIds: [] })
    mount()
    await clickAdminAction('强制转办')
    await Promise.resolve()
    await nextTick()
    expect(document.body.textContent).toContain('当前无可干预节点')
    const confirm = [...document.querySelectorAll('button')].find((item) => item.textContent?.includes('确定'))
    expect(confirm?.disabled).toBe(true)
  })
})
