import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { App as AntdApp } from 'antd'
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import type { ReactNode } from 'react'
import '@/locales'
import type { WfInstanceListItem } from '@/types/workflow'

const navigate = vi.hoisted(() => vi.fn())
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

vi.mock('react-router-dom', () => ({ useNavigate: () => navigate }))
vi.mock('@/stores/auth', () => ({ useHasPerm: () => () => true }))
vi.mock('@/components/AppIcon', () => ({ AppIcon: () => null }))
vi.mock('@/components/Can', () => ({ Can: ({ children }: { children: ReactNode }) => <>{children}</> }))
vi.mock('@/api', async (importOriginal) => ({
  ...await importOriginal<typeof import('@/api')>(),
  wfInstanceApi: { monitor: vi.fn(), get, forceTransfer, forceReturn, terminate, skip },
  wfMobileShareApi: { page: vi.fn().mockResolvedValue({ items: [], total: 0 }), revoke: vi.fn() },
  wfOutboxApi: { page: vi.fn().mockResolvedValue({ items: [], total: 0 }), replay: vi.fn() },
}))
vi.mock('@/components/DataTable', () => ({
  DataTable: ({
    columns,
    onRowClick,
  }: {
    columns: Array<{ key?: string; render?: (dom: ReactNode, row: WfInstanceListItem) => ReactNode }>
    onRowClick?: (row: WfInstanceListItem) => void
  }) => {
    const row = {
      id: fixture.instanceId,
      status: 1,
      definitionName: '请假',
      returnedToStarter: fixture.returnedToStarter,
    } as WfInstanceListItem
    const op = columns.find((column) => column.key === 'op')
    return (
      <div>
        <button type="button" onClick={() => onRowClick?.(row)}>row-click</button>
        {op?.render?.('', row)}
      </div>
    )
  },
}))
vi.mock('@/components/UserSelect', () => ({
  UserSelect: ({ onChange, placeholder }: { onChange?: (value: string | number) => void; placeholder?: string }) => (
    <button type="button" aria-label={placeholder} onClick={() => onChange?.(fixture.userId)}>pick-user</button>
  ),
}))

import MonitorPage from './index'

const snowflake = '9007199254740993'
const targetUser = '9007199254740999'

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

afterEach(cleanup)

function renderPage() {
  return render(<AntdApp><MonitorPage /></AntdApp>)
}

async function fillReason(text: string) {
  const input = document.querySelector('textarea')
  if (!input) throw new Error('missing reason')
  fireEvent.change(input, { target: { value: text } })
}

async function clickAdminAction(name: string) {
  fireEvent.click(screen.getByRole('button', { name: /更\s*多/ }))
  fireEvent.click(await screen.findByRole('menuitem', { name }))
}

describe('workflow monitor large ids', () => {
  it('keeps the instance id in the detail url', () => {
    renderPage()
    fireEvent.click(screen.getByRole('button', { name: '查看' }))
    expect(navigate).toHaveBeenCalledWith(`/workflow/instance/${snowflake}/detail`)
    fireEvent.click(screen.getByRole('button', { name: 'row-click' }))
    expect(navigate).toHaveBeenLastCalledWith(`/workflow/instance/${snowflake}/detail`)
  })

  it('sends the original instance id and target user id on force transfer', async () => {
    renderPage()
    await clickAdminAction('强制转办')
    await waitFor(() => expect(get).toHaveBeenCalledWith(snowflake))
    fireEvent.click(screen.getByRole('button', { name: '转给' }))
    await fillReason('转给财务')
    fireEvent.click(screen.getByRole('button', { name: '确 定' }))
    await waitFor(() => expect(forceTransfer).toHaveBeenCalledWith({
      instanceId: snowflake,
      toUserId: targetUser,
      reason: '转给财务',
      nodeId: 'approval',
      requestId: expect.any(String),
    }))
  })

  it('sends the original instance id on terminate', async () => {
    renderPage()
    await clickAdminAction('终止')
    await fillReason('结束')
    fireEvent.click(screen.getByRole('button', { name: '确 定' }))
    await waitFor(() => expect(terminate).toHaveBeenCalledWith({
      instanceId: snowflake,
      reason: '结束',
      requestId: expect.any(String),
    }))
    expect(get).not.toHaveBeenCalled()
  })

  it('sends the original instance id on skip', async () => {
    renderPage()
    await clickAdminAction('跳过节点')
    await waitFor(() => expect(get).toHaveBeenCalledWith(snowflake))
    await waitFor(() => expect(screen.getByRole('button', { name: '确 定' })).toBeTruthy())
    await fillReason('跳过')
    fireEvent.click(screen.getByRole('button', { name: '确 定' }))
    await waitFor(() => expect(skip).toHaveBeenCalledWith({
      instanceId: snowflake,
      reason: '跳过',
      nodeId: 'approval',
      requestId: expect.any(String),
    }))
  })

  it('keeps safe integer ids as numbers', async () => {
    fixture.instanceId = 42
    fixture.userId = 7
    renderPage()
    await clickAdminAction('强制转办')
    await waitFor(() => expect(get).toHaveBeenCalledWith(42))
    fireEvent.click(screen.getByRole('button', { name: '转给' }))
    await fillReason('转办')
    fireEvent.click(screen.getByRole('button', { name: '确 定' }))
    await waitFor(() => expect(forceTransfer).toHaveBeenCalledWith({
      instanceId: 42,
      toUserId: 7,
      reason: '转办',
      nodeId: 'approval',
      requestId: expect.any(String),
    }))
  })

  it('does not submit an unsafe number id', async () => {
    fixture.instanceId = Number.MAX_SAFE_INTEGER + 2
    renderPage()
    await clickAdminAction('终止')
    await fillReason('不能交')
    fireEvent.click(screen.getByRole('button', { name: '确 定' }))
    await waitFor(() => expect(document.body.textContent).toContain('编号已丢失精度，未提交'))
    expect(terminate).not.toHaveBeenCalled()
  })

  it('sends the original instance id on force return with default target', async () => {
    renderPage()
    await clickAdminAction('强制退回')
    await waitFor(() => expect(get).toHaveBeenCalledWith(snowflake))
    await fillReason('需补充材料')
    fireEvent.click(screen.getByRole('button', { name: '确 定' }))
    await waitFor(() => expect(forceReturn).toHaveBeenCalledWith({
      instanceId: snowflake,
      reason: '需补充材料',
      targetNodeId: null,
      requestId: expect.any(String),
    }))
  })

  it('hides transfer, skip and force return when row is returnedToStarter', async () => {
    fixture.returnedToStarter = true
    renderPage()
    fireEvent.click(screen.getByRole('button', { name: /更\s*多/ }))
    const items = await screen.findAllByRole('menuitem')
    expect(items.map((item) => item.textContent?.trim())).toEqual(['终止'])
  })

  it('disables confirm and shows empty hint when transfer has no available nodes', async () => {
    get.mockResolvedValueOnce({ currentTasks: [], blockedNodeIds: [] })
    renderPage()
    await clickAdminAction('强制转办')
    expect(await screen.findByText('当前无可干预节点')).toBeTruthy()
    expect((screen.getByRole('button', { name: '确 定' }) as HTMLButtonElement).disabled).toBe(true)
  })
})
