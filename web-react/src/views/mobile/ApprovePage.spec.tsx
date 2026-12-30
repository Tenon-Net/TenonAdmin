import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { App as AntdApp } from 'antd'
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import '@/locales'
import { ApiError } from '@/api'

const mockState = vi.hoisted(() => ({
  params: { token: 'tok-abcdefghijklmnopqrstuvwxyz' as string | undefined },
  search: '',
  hash: '',
  envelope: vi.fn(),
  unlock: vi.fn(),
  decide: vi.fn(),
}))

vi.mock('react-router-dom', () => ({
  useParams: () => mockState.params,
  useLocation: () => ({ search: mockState.search, hash: mockState.hash }),
}))

vi.mock('@/api/workflow', () => ({
  wfMobilePublicApi: {
    envelope: mockState.envelope,
    unlock: mockState.unlock,
    decide: mockState.decide,
  },
}))

import MobileApprovePage from './ApprovePage'

beforeEach(() => {
  vi.clearAllMocks()
  sessionStorage.clear()
  mockState.params = { token: 'tok-abcdefghijklmnopqrstuvwxyz' }
  mockState.search = ''
  mockState.hash = ''
  window.history.replaceState(null, '', '/m/approve/tok-abcdefghijklmnopqrstuvwxyz')
})

afterEach(cleanup)

function renderPage() {
  return render(<AntdApp><MobileApprovePage /></AntdApp>)
}

describe('MobileApprovePage', () => {
  it('提取 #t= fragment 令牌并清理地址栏后加载信封', async () => {
    mockState.params = { token: undefined }
    mockState.search = ''
    mockState.hash = '#t=frag-abcdefghijklmnopqrstuvwxyz'
    window.history.replaceState(null, '', '/m/approve#t=frag-abcdefghijklmnopqrstuvwxyz')
    const replaceSpy = vi.spyOn(window.history, 'replaceState')
    mockState.envelope.mockResolvedValueOnce({
      state: 'locked',
      definitionName: '差旅报销',
      nodeName: '总经理审批',
      maskedAssigneeName: '王*',
      attemptsLeft: 5,
      expiresAtUtc: '2026-12-26T00:00:00Z',
    })

    renderPage()
    expect(await screen.findByText('输入 4 位提取码')).toBeTruthy()
    expect(replaceSpy).toHaveBeenCalledWith(null, '', '/m/approve')
    expect(mockState.envelope).toHaveBeenCalledWith('frag-abcdefghijklmnopqrstuvwxyz', null)
    replaceSpy.mockRestore()
  })

  it('兼容提取历史路径令牌后立即清理地址栏并展示脱敏信封', async () => {
    const replaceSpy = vi.spyOn(window.history, 'replaceState')
    mockState.envelope.mockResolvedValueOnce({
      state: 'locked',
      definitionName: '差旅报销',
      nodeName: '总经理审批',
      maskedAssigneeName: '王*',
      attemptsLeft: 5,
      expiresAtUtc: '2026-12-26T00:00:00Z',
    })

    renderPage()
    expect(await screen.findByText('输入 4 位提取码')).toBeTruthy()
    expect(replaceSpy).toHaveBeenCalledWith(null, '', '/m/approve')
    expect(mockState.envelope).toHaveBeenCalledWith('tok-abcdefghijklmnopqrstuvwxyz', null)
    expect(screen.getByText(/差旅报销/)).toBeTruthy()
    expect(screen.getByText(/王\*/)).toBeTruthy()
    replaceSpy.mockRestore()
  })

  it('支持粘贴 4 位提取码自动解锁并展示待办与桌面必填提示', async () => {
    mockState.envelope.mockResolvedValueOnce({
      state: 'locked',
      definitionName: '预算申请',
      nodeName: '财务终审',
      maskedAssigneeName: '李*',
      attemptsLeft: 5,
    })
    mockState.unlock.mockResolvedValueOnce({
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

    renderPage()
    const firstInput = await screen.findByLabelText('输入 4 位提取码 1')
    fireEvent.paste(firstInput, { clipboardData: { getData: () => '提取码：0427' } })

    expect(await screen.findByText('¥8,800.00')).toBeTruthy()
    expect(mockState.unlock).toHaveBeenCalledWith('tok-abcdefghijklmnopqrstuvwxyz', '0427')
    expect(screen.getByText(/请前往电脑端办理/)).toBeTruthy()
    const approveBtn = screen.getByRole('button', { name: /同\s*意/ })
    expect(approveBtn).toHaveProperty('disabled', true)
  })

  it('同意后切换为只读回执并携带稳定 requestId', async () => {
    sessionStorage.setItem('tenon_wf_mobile_token', 'tok-abcdefghijklmnopqrstuvwxyz')
    sessionStorage.setItem('tenon_wf_mobile_ticket:tok-abcdefgh', 'ticket-ok')
    mockState.params = { token: undefined }
    mockState.envelope.mockResolvedValueOnce({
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
    mockState.decide.mockResolvedValueOnce({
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

    renderPage()
    fireEvent.click(await screen.findByRole('button', { name: /同\s*意/ }))
    fireEvent.click(await screen.findByRole('button', { name: '确认同意' }))

    await waitFor(() => expect(screen.getByText('您已完成本次审批')).toBeTruthy())
    expect(mockState.decide).toHaveBeenCalledWith(
      'tok-abcdefghijklmnopqrstuvwxyz',
      'ticket-ok',
      expect.objectContaining({ action: 'approve', requestId: expect.stringMatching(/^mob-/) }),
    )
  })

  it('输错提取码展示剩余次数，超限 48060 切换锁定状态', async () => {
    mockState.envelope.mockResolvedValueOnce({
      state: 'locked',
      definitionName: '报销',
      nodeName: '审批',
      maskedAssigneeName: '赵*',
      attemptsLeft: 2,
    })
    mockState.unlock.mockRejectedValueOnce(new ApiError(48061, undefined, { attemptsLeft: 1 }))
    mockState.unlock.mockRejectedValueOnce(new ApiError(48060))

    renderPage()
    const firstInput = await screen.findByLabelText('输入 4 位提取码 1')
    fireEvent.paste(firstInput, { clipboardData: { getData: () => '1111' } })
    expect(await screen.findByText(/剩余尝试 1 次/)).toBeTruthy()

    fireEvent.paste(firstInput, { clipboardData: { getData: () => '2222' } })
    expect(await screen.findByText(/提取码错误次数过多，链接已锁定/)).toBeTruthy()
  })
})
