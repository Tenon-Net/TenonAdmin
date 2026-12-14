import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { App as AntdApp } from 'antd'
import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import type { ProColumns } from '@ant-design/pro-components'
import type { ReactNode } from 'react'
import '@/locales'
import type { SysJobLog } from '@/types/api'

const logPage = vi.hoisted(() => vi.fn())
const captured = vi.hoisted(() => ({
  query: 'jobId=9007199254740993',
  columns: [] as ProColumns<SysJobLog>[],
  fetcher: null as null | ((params: Record<string, unknown>) => Promise<unknown>),
  rows: [] as SysJobLog[],
}))

vi.mock('react-router-dom', () => ({
  useSearchParams: () => [new URLSearchParams(captured.query)],
}))
vi.mock('@/api', () => ({
  jobApi: {
    logPage,
    page: vi.fn(),
    killLog: vi.fn(),
    clearLogs: vi.fn(),
  },
}))
vi.mock('@/stores/auth', () => ({ useHasPerm: () => () => false }))
vi.mock('@/hooks/useConfirm', () => ({ useConfirm: () => ({ confirm: vi.fn() }) }))
vi.mock('@/components/Can', () => ({ Can: () => null }))
vi.mock('@/components/DataTable', () => ({
  DataTable: (props: {
    columns: ProColumns<SysJobLog>[]
    fetcher: (params: Record<string, unknown>) => Promise<unknown>
  }) => {
    captured.columns = props.columns
    captured.fetcher = props.fetcher
    const action = props.columns.find((column) => column.key === 'op')
    return action && captured.rows.map((row, index) => (
      <section key={row.id} aria-label={row.jobName}>
        {action.render?.(null, row, index, undefined, { ...action, type: 'table' }) as ReactNode}
      </section>
    ))
  },
}))

import JobLogPage from './index'

beforeEach(() => {
  captured.query = 'jobId=9007199254740993'
  captured.columns = []
  captured.fetcher = null
  captured.rows = []
  logPage.mockResolvedValue({ items: [], total: 0 })
})

afterEach(() => {
  cleanup()
  vi.clearAllMocks()
})

describe('JobLogPage large ids', () => {
  it.each([
    ['jobId=7', 7],
    ['jobId=abc', undefined],
    ['jobId=0', undefined],
    ['', undefined],
  ])('任务查询串 %s 保持安全编号回显与非法值过滤', async (query, expected) => {
    captured.query = query
    render(<AntdApp><JobLogPage /></AntdApp>)
    const initialJobId = captured.columns.find((column) => column.dataIndex === 'jobId')?.initialValue
    await captured.fetcher?.({ page: 1, pageSize: 20, jobId: initialJobId })
    expect(logPage).toHaveBeenCalledWith(expect.objectContaining({ jobId: expected }))
  })

  it('从查询串筛选任务时不把十进制字符串 Id 转成 number', async () => {
    render(<AntdApp><JobLogPage /></AntdApp>)

    const initialJobId = captured.columns.find((column) => column.dataIndex === 'jobId')?.initialValue
    await captured.fetcher?.({ page: 1, pageSize: 20, jobId: initialJobId })

    expect(logPage).toHaveBeenCalledWith(expect.objectContaining({ jobId: '9007199254740993' }))
  })
})

describe('任务日志详情', () => {
  it.each(['成功', '失败'])('旧请求最后%s时保留当前任务的重试记录', async (outcome) => {
    function log(id: number, jobName: string, nodeName: string, fireInstanceId = id, retryIndex = 0): SysJobLog {
      return {
        id, jobId: id, jobName, nodeName, fireInstanceId, retryIndex, fireMode: 1, runStatus: 2,
        scheduledTime: '', startTime: '', endTime: '2026-10-01T00:00:00', elapsedMs: 1, killRequested: false,
      }
    }

    const first = log(1, '任务甲', '甲的节点')
    const second = log(2, '任务乙', '乙的节点')
    const firstRetry = log(3, '任务甲', '甲的重试节点', 1, 1)
    const secondRetry = log(4, '任务乙', '乙的重试节点', 2, 1)
    const requestA = Promise.withResolvers<{ items: SysJobLog[] }>()
    const requestB = Promise.withResolvers<{ items: SysJobLog[] }>()
    captured.rows = [first, second]
    logPage.mockReturnValueOnce(requestA.promise).mockReturnValueOnce(requestB.promise)
    render(<AntdApp><JobLogPage /></AntdApp>)

    fireEvent.click(within(screen.getByRole('region', { name: '任务甲' })).getByRole('button'))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: /close|关闭/i }))
    fireEvent.click(within(screen.getByRole('region', { name: '任务乙' })).getByRole('button'))
    expect(logPage.mock.calls).toEqual([
      [{ page: 1, pageSize: 100, fireInstanceId: first.fireInstanceId }],
      [{ page: 1, pageSize: 100, fireInstanceId: second.fireInstanceId }],
    ])

    await act(async () => requestB.resolve({ items: [secondRetry, second] }))
    await act(async () => {
      if (outcome === '成功') requestA.resolve({ items: [firstRetry] })
      else requestA.reject(new Error('旧请求失败'))
    })

    const detail = within(screen.getByRole('dialog'))
    expect(detail.getByRole('cell', { name: '乙的重试节点' })).toBeTruthy()
    expect(detail.queryByRole('cell', { name: /甲的.*节点/ })).toBeNull()
  })
})
