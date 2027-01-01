import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createApp, h, nextTick, type App } from 'vue'
import { createPinia } from 'pinia'
import { createI18n } from 'vue-i18n'
import { NMessageProvider } from 'naive-ui'
import zhCN from '@/locales/zh-CN'
import { ApiError } from '@/api'
import ApprovePage from './approve.vue'

const { envelopeMock, unlockMock, decideMock } = vi.hoisted(() => ({
  envelopeMock: vi.fn(),
  unlockMock: vi.fn(),
  decideMock: vi.fn(),
}))

const routeState = vi.hoisted(() => ({
  params: { token: 'tok-abcdefghijklmnopqrstuvwxyz' } as Record<string, string>,
  query: {} as Record<string, string>,
  hash: '',
}))

vi.mock('vue-router', () => ({
  useRoute: () => routeState,
}))

vi.mock('@/api/workflow', () => ({
  wfMobilePublicApi: {
    envelope: envelopeMock,
    unlock: unlockMock,
    decide: decideMock,
  },
}))

let app: App<Element> | undefined
let host: HTMLDivElement | undefined

async function flush() {
  for (let i = 0; i < 6; i += 1) {
    await Promise.resolve()
    await nextTick()
  }
}

async function mountPage() {
  host = document.createElement('div')
  document.body.append(host)
  app = createApp({
    render: () => h(NMessageProvider, null, { default: () => h(ApprovePage) }),
  })
  app.use(createPinia())
  app.use(createI18n({ legacy: false, locale: 'zh-CN', messages: { 'zh-CN': zhCN } }))
  app.mount(host)
  await flush()
  return host
}

beforeEach(() => {
  vi.clearAllMocks()
  sessionStorage.clear()
  routeState.params = { token: 'tok-abcdefghijklmnopqrstuvwxyz' }
  routeState.query = {}
  routeState.hash = ''
  window.history.replaceState(null, '', '/m/approve/tok-abcdefghijklmnopqrstuvwxyz')
})

afterEach(() => {
  app?.unmount()
  app = undefined
  host?.remove()
  host = undefined
})

describe('mobile approve page', () => {
  it('提取 #t= fragment 令牌并清理地址栏后加载信封', async () => {
    routeState.params = {}
    routeState.query = {}
    routeState.hash = '#t=frag-abcdefghijklmnopqrstuvwxyz'
    window.history.replaceState(null, '', '/m/approve#t=frag-abcdefghijklmnopqrstuvwxyz')
    const replaceSpy = vi.spyOn(window.history, 'replaceState')
    envelopeMock.mockResolvedValueOnce({
      state: 'locked',
      definitionName: '差旅报销',
      nodeName: '总经理审批',
      maskedAssigneeName: '王*',
      attemptsLeft: 5,
      expiresAtUtc: '2026-12-26T00:00:00Z',
    })

    const el = await mountPage()
    expect(replaceSpy).toHaveBeenCalledWith(null, '', '/m/approve')
    expect(envelopeMock).toHaveBeenCalledWith('frag-abcdefghijklmnopqrstuvwxyz', null)
    expect(el.textContent).toContain('输入 4 位提取码')
    replaceSpy.mockRestore()
  })

  it('兼容提取历史路径令牌后立即清理地址栏并展示脱敏信封', async () => {
    const replaceSpy = vi.spyOn(window.history, 'replaceState')
    envelopeMock.mockResolvedValueOnce({
      state: 'locked',
      definitionName: '差旅报销',
      nodeName: '总经理审批',
      maskedAssigneeName: '王*',
      attemptsLeft: 5,
      expiresAtUtc: '2026-12-26T00:00:00Z',
    })

    const el = await mountPage()
    expect(replaceSpy).toHaveBeenCalledWith(null, '', '/m/approve')
    expect(envelopeMock).toHaveBeenCalledWith('tok-abcdefghijklmnopqrstuvwxyz', null)
    expect(el.textContent).toContain('输入 4 位提取码')
    expect(el.textContent).toContain('差旅报销')
    expect(el.textContent).toContain('王*')
    replaceSpy.mockRestore()
  })

  it('支持粘贴 4 位提取码自动解锁并展示待办与桌面必填提示', async () => {
    envelopeMock.mockResolvedValueOnce({
      state: 'locked',
      definitionName: '预算申请',
      nodeName: '财务终审',
      maskedAssigneeName: '李*',
      attemptsLeft: 5,
    })
    unlockMock.mockResolvedValueOnce({
      unlockTicket: 'ticket-123',
      unlockExpiresAtUtc: '2026-12-25T02:00:00Z',
      envelope: {
        state: 'pending',
        definitionName: '预算申请',
        nodeName: '财务终审',
        pending: {
          instanceId: '9007199254740993',
          taskId: '9007199254740994',
          definitionName: '预算申请',
          businessKey: 'BUD-01',
          nodeName: '财务终审',
          starterName: '张三',
          summaryFields: [{ key: 'amount', label: '金额', value: '¥8,800.00', kind: 'money' }],
          attachments: [],
          requiresDesktopForm: true,
          canApprove: true,
          canReject: true,
          canReturn: false,
        },
      },
    })

    const el = await mountPage()
    const firstInput = el.querySelector<HTMLInputElement>('.wf-mob-code-box')!
    const pasteEvent = new Event('paste', { bubbles: true, cancelable: true }) as ClipboardEvent
    Object.defineProperty(pasteEvent, 'clipboardData', { value: { getData: () => '提取码：0427' } })
    firstInput.dispatchEvent(pasteEvent)
    await flush()

    expect(unlockMock).toHaveBeenCalledWith('tok-abcdefghijklmnopqrstuvwxyz', '0427')
    expect(el.textContent).toContain('¥8,800.00')
    expect(el.textContent).toContain('请前往电脑端办理')
    const approveBtn = [...el.querySelectorAll('button')].find((btn) => btn.textContent?.includes('同意'))!
    expect(approveBtn.disabled).toBe(true)
  })

  it('同意后切换为只读回执并携带稳定 requestId', async () => {
    sessionStorage.setItem('tenon_wf_mobile_token', 'tok-abcdefghijklmnopqrstuvwxyz')
    sessionStorage.setItem('tenon_wf_mobile_ticket:tok-abcdefgh', 'ticket-ok')
    routeState.params = {}
    envelopeMock.mockResolvedValueOnce({
      state: 'pending',
      definitionName: '请假',
      nodeName: '主管审批',
      pending: {
        instanceId: 10,
        taskId: 20,
        definitionName: '请假',
        businessKey: 'LV-1',
        nodeName: '主管审批',
        summaryFields: [{ key: 'days', label: '天数', value: '2', kind: 'number' }],
        attachments: [],
        requiresDesktopForm: false,
        canApprove: true,
        canReject: true,
        canReturn: false,
      },
    })
    decideMock.mockResolvedValueOnce({
      state: 'receipt',
      definitionName: '请假',
      nodeName: '主管审批',
      receipt: {
        outcome: 'actedByMe',
        myAction: 1,
        actedAt: '2026-12-25T01:00:00Z',
        myComment: '同意',
      },
    })

    const el = await mountPage()
    const approveBtn = [...el.querySelectorAll('button')].find((btn) => btn.textContent?.trim() === '同意')!
    approveBtn.click()
    await flush()

    const confirmBtn = [...document.querySelectorAll('button')].find((btn) => btn.textContent?.trim() === '确认同意')!
    confirmBtn.click()
    await flush()

    expect(decideMock).toHaveBeenCalledTimes(1)
    expect(decideMock.mock.calls[0]![0]).toBe('tok-abcdefghijklmnopqrstuvwxyz')
    expect(decideMock.mock.calls[0]![1]).toBe('ticket-ok')
    expect(decideMock.mock.calls[0]![2]).toMatchObject({ action: 'approve', requestId: expect.stringMatching(/^mob-/) })
    expect(el.textContent).toContain('您已完成本次审批')
  })

  it('输错提取码展示剩余次数，超限 48060 切换锁定状态', async () => {
    envelopeMock.mockResolvedValueOnce({
      state: 'locked',
      definitionName: '报销',
      nodeName: '审批',
      maskedAssigneeName: '赵*',
      attemptsLeft: 2,
    })
    unlockMock.mockRejectedValueOnce(new ApiError(48061, undefined, { attemptsLeft: 1 }))
    unlockMock.mockRejectedValueOnce(new ApiError(48060))

    const el = await mountPage()
    const paste = (code: string) => {
      const box = el.querySelector<HTMLInputElement>('.wf-mob-code-box')!
      const ev = new Event('paste', { bubbles: true, cancelable: true }) as ClipboardEvent
      Object.defineProperty(ev, 'clipboardData', { value: { getData: () => code } })
      box.dispatchEvent(ev)
    }

    paste('1111')
    await flush()
    expect(el.textContent).toContain('剩余尝试 1 次')

    paste('2222')
    await flush()
    expect(el.textContent).toContain('提取码错误次数过多，链接已锁定')
  })
})
