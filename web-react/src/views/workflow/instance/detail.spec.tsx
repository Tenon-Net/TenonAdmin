import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { App as AntdApp } from 'antd'
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import '@/locales'
import { ApiError } from '@/api'
import { createApprovalNode, createDefaultModel } from '@/workflow/model'
import type { WfId } from '@/workflow/id'
import type { WfHistoryItem, WfInstanceDetail } from '@/types/workflow'

let currentRouteId = '5'
const permState = vi.hoisted(() => ({ allowAll: true }))

vi.mock('@/components/AppIcon', () => ({ AppIcon: () => null }))
vi.mock('@/components/UserSelect', () => ({
  UserSelect: ({ mode, onChange }: { mode?: string; onChange?: (value: WfId | WfId[]) => void }) => (
    <button type="button" onClick={() => onChange?.(mode === 'multiple' ? [321] : 321)}>choose-users</button>
  ),
}))
vi.mock('@/api', async () => {
  class FakeApiError extends Error {
    code: number
    constructor(code: number) {
      super(`api-${code}`)
      this.code = code
    }
  }
  return {
    ApiError: FakeApiError,
    userApi: { page: vi.fn().mockResolvedValue({ items: [], total: 0 }) },
    wfInstanceApi: {
      get: vi.fn(),
      history: vi.fn().mockResolvedValue([]),
      cancel: vi.fn().mockResolvedValue({}),
      resubmit: vi.fn().mockResolvedValue({}),
      forceTransfer: vi.fn().mockResolvedValue({}),
      forceReturn: vi.fn().mockResolvedValue({}),
      terminate: vi.fn().mockResolvedValue({}),
      skip: vi.fn().mockResolvedValue({}),
    },
    wfTaskApi: {
      approve: vi.fn().mockResolvedValue({}),
      reject: vi.fn().mockResolvedValue({}),
      transfer: vi.fn().mockResolvedValue({}),
      return: vi.fn().mockResolvedValue({}),
      delegate: vi.fn().mockResolvedValue({}),
      addSign: vi.fn().mockResolvedValue({}),
      removeSign: vi.fn().mockResolvedValue({}),
      takeBack: vi.fn().mockResolvedValue({}),
      urge: vi.fn().mockResolvedValue(true),
    },
    wfMobileShareApi: {
      getPreference: vi.fn().mockResolvedValue({ hostEnabled: false, userEnabled: false }),
      send: vi.fn().mockResolvedValue({ sentCount: 1, maskedRecipients: ['b***@example.test'] }),
    },
  }
})
vi.mock('react-router-dom', () => ({
  useNavigate: () => vi.fn(),
  useLocation: () => ({ pathname: `/workflow/instance/${currentRouteId}/detail`, search: '' }),
  useParams: () => ({ id: currentRouteId }),
}))
vi.mock('@/stores/tabs', () => ({
  useTabsStore: (selector: (s: { removeTab: () => null; setTitle: () => void }) => unknown) =>
    selector({ removeTab: () => null, setTitle: () => undefined }),
}))
vi.mock('@/stores/user', () => ({
  useUserStore: (selector: (s: { userInfo: { userId: number } }) => unknown) => selector({ userInfo: { userId: 100 } }),
}))
vi.mock('@/stores/auth', () => ({ useHasPerm: () => () => permState.allowAll }))
// 真 useConfirm 的 run 会吞异常并 toast;这里保留「执行 + 成败布尔」语义,不弹框。
vi.mock('@/hooks/useConfirm', () => ({
  useConfirm: () => ({
    run: async (action: () => Promise<unknown>) => {
      try {
        await action()
        return true
      } catch {
        return false
      }
    },
  }),
}))

import { wfInstanceApi, wfMobileShareApi, wfTaskApi } from '@/api'
import WfInstanceDetailPage from './detail'

const model = (() => {
  const built = createDefaultModel()
  built.root.next = createApprovalNode({ id: 'ap1', name: '经理审批' })
  return built
})()

function pendingTask(taskId: WfId, nodeName: string, nodeId = 'ap1') {
  return { taskId, nodeId, nodeName, instanceId: 5, definitionId: 9, definitionName: '请假' }
}

function detailOf(over: Partial<WfInstanceDetail> = {}): WfInstanceDetail {
  return {
    id: 5,
    definitionId: 9,
    definitionName: '请假',
    version: 1,
    status: 1,
    starterUserId: 100,
    createTime: '2026-01-01T00:00:00Z',
    visitedNodeIds: ['start'],
    currentNodeIds: ['ap1'],
    currentTasks: [],
    hisTasks: [],
    parallelForks: [],
    model,
    ...over,
  } as WfInstanceDetail
}

function mount(detail: WfInstanceDetail, loadedHistory: WfHistoryItem[] = []) {
  vi.mocked(wfInstanceApi.get).mockResolvedValue(detail)
  vi.mocked(wfInstanceApi.history).mockResolvedValue(loadedHistory)
  render(<AntdApp><WfInstanceDetailPage /></AntdApp>)
}

const okButton = () => screen.getByRole('button', { name: /确\s*定/ })

/** antd 的 confirmLoading 会吞掉点击,重试前先等确定钮退出 loading。 */
const waitOkIdle = () => waitFor(() => expect(okButton().className).not.toContain('ant-btn-loading'))

beforeEach(() => {
  currentRouteId = '5'
  permState.allowAll = true
  vi.clearAllMocks()
})
afterEach(cleanup)

describe('WfInstanceDetailPage 动词', () => {
  it.each(['all', 'seq'] as const)('历史模式未知时不采用节点配置 %s，仍显示参与人与动作', async (configuredMode) => {
    const historicalModel = createDefaultModel()
    historicalModel.root.next = createApprovalNode({ id: 'ap1', name: '经理审批' })
    historicalModel.root.next.props!.mode = configuredMode
    mount(detailOf({
      model: { version: historicalModel.version, root: historicalModel.root },
      status: 2,
      currentNodeIds: [],
      visitedNodeIds: ['start', 'ap1'],
      pastTasks: [{
        taskId: 80, tokenId: 10, nodeVisitId: 100, nodeId: 'ap1',
        approvalMode: null,
        participants: [{ actorId: 1, userId: 101, displayName: '张三', status: 2, sort: 0 }],
      }],
      hisTasks: [{
        id: 9, taskId: 80, tokenId: 10, nodeVisitId: 100, nodeId: 'ap1',
        userId: 101, operatorName: '张三', action: 1, comment: '兜底办理完成',
      }],
    }))

    await waitFor(() => expect(document.querySelector('[data-wf-node-id="ap1"]')).toBeTruthy())
    fireEvent.click(document.querySelector<HTMLElement>('[data-wf-node-id="ap1"]')!)
    await waitFor(() => expect(document.querySelector('[data-wf-approval-detail="ap1"]')).toBeTruthy())
    fireEvent.click(screen.getByText('历史轮次（1）'))
    fireEvent.click(await screen.findByText('第 1 轮'))
    const modal = document.querySelector<HTMLElement>('[data-wf-approval-detail="ap1"]')!
    await waitFor(() => expect(modal.querySelector('.wf-approval-person')).toBeTruthy())
    expect(modal.querySelector('.wf-approval-person')?.textContent).toContain('张三')
    expect(modal.querySelector('.wf-approval-person')?.textContent).toContain('同意')
    expect(modal.textContent).toContain('兜底办理完成')
    expect(modal.textContent).not.toContain('审批方式')
  })

  it('节点卡展示当前人员，明细将当前轮与历史轮分开', async () => {
    mount(detailOf({
      currentTasks: [{
        taskId: 90,
        tokenId: 10,
        nodeVisitId: 101,
        nodeId: 'ap1',
        nodeName: '经理审批',
        approvalMode: 'seq',
        participants: [
          { actorId: 1, userId: 101, displayName: '李四', status: 1, sort: 1, activatedTime: '2026-01-01T01:00:00Z' },
          { actorId: 2, userId: 102, displayName: '王五', status: 0, sort: 2 },
        ],
      }],
      pastTasks: [{
        taskId: 80,
        tokenId: 10,
        nodeVisitId: 100,
        nodeId: 'ap1',
        nodeName: '经理审批',
        approvalMode: 'any',
        participants: [
          { actorId: 3, userId: 103, displayName: '张三', status: 2, sort: 1 },
          { actorId: 4, userId: 104, displayName: '赵六', status: 3, sort: 2 },
        ],
      }],
      hisTasks: [{
        id: 9,
        taskId: 80,
        tokenId: 10,
        nodeVisitId: 100,
        nodeId: 'ap1',
        nodeName: '经理审批',
        userId: 103,
        operatorName: '张三',
        isAutomatic: true,
        action: 1,
        comment: '同意办理',
        createTime: '2025-12-31T10:00:00Z',
      }],
    }))

    const summary = await screen.findByText('当前待审批')
    const summaryBox = summary.closest('[data-wf-current-approvals]')
    expect(summaryBox?.textContent).toContain('李四')
    expect(summaryBox?.textContent).not.toContain('王五')

    const card = document.querySelector<HTMLElement>('[data-wf-node-id="ap1"][data-wf-runtime-progress="true"]')!
    expect(card.textContent).toContain('待审批')
    expect(card.textContent).toContain('等待轮到')
    fireEvent.click(card)

    await waitFor(() => expect(document.querySelector('[data-wf-approval-detail="ap1"]')).toBeTruthy())
    const modal = document.querySelector<HTMLElement>('[data-wf-approval-detail="ap1"]')!
    expect(modal.textContent).toContain('当前轮次')
    expect(modal.textContent).toContain('李四')
    expect(modal.textContent).toContain('王五')
    expect(modal.textContent).toContain('历史轮次（1）')
    expect(modal.textContent).not.toContain('Task #90')

    fireEvent.click(screen.getByText('历史轮次（1）'))
    fireEvent.click(await screen.findByText('第 1 轮'))
    await waitFor(() => expect(modal.textContent).toContain('张三'))
    expect(modal.textContent).toContain('赵六')
    expect(modal.textContent).toContain('系统自动处理')
    expect(screen.getAllByText('无需处理').length).toBeGreaterThan(0)
  })

  it.each([
    [3, '转办'],
    [6, '委托'],
  ] as const)('当前轮详情将原办理人显示为实际动作 %s', async (action, label) => {
    mount(detailOf({
      visitedNodeIds: ['start', 'ap1'],
      currentTasks: [{
        taskId: 91,
        tokenId: 10,
        nodeVisitId: 102,
        nodeId: 'ap1',
        nodeName: '经理审批',
        approvalMode: 'any',
        participants: [
          { actorId: 1, userId: 101, displayName: '张三', status: 3, sort: 0 },
          { actorId: 2, userId: 102, displayName: '李四', status: 1, sort: 1 },
        ],
      }],
      hisTasks: [{
        id: 10,
        taskId: 91,
        tokenId: 10,
        nodeVisitId: 102,
        nodeId: 'ap1',
        nodeName: '经理审批',
        userId: 101,
        operatorName: '张三',
        action,
        createTime: '2026-01-01T01:00:00Z',
      }],
    }))

    await waitFor(() => expect(document.querySelector('[data-wf-node-id="ap1"]')).toBeTruthy())
    const card = document.querySelector<HTMLElement>('[data-wf-node-id="ap1"]')!
    fireEvent.click(card)
    await waitFor(() => expect(document.querySelector('[data-wf-approval-detail="ap1"]')).toBeTruthy())

    const people = [...document.querySelectorAll<HTMLElement>('.wf-approval-person')]
    const original = people.find((row) => row.textContent?.includes('张三'))
    const pending = people.find((row) => row.textContent?.includes('李四'))
    expect(original?.textContent).toContain(label)
    expect(original?.textContent).not.toContain('无需处理')
    expect(pending?.textContent).toContain('待审批')
  })

  it('多条待办未选目标时不借用 currentNodeIds[0] 的自定义按钮文案', async () => {
    const dual = createDefaultModel()
    const armA = createApprovalNode({
      id: 'ap-a',
      name: 'A 臂',
      props: { buttonLabels: { approve: 'A臂专属同意' } },
    })
    const armB = createApprovalNode({ id: 'ap-b', name: 'B 臂' })
    dual.root.next = armA
    armA.next = armB
    mount(detailOf({
      // 前端树模型含 props:null 等联合型,OpenAPI 生成的详情 model 更宽;测试只需要结构语义。
      model: dual as WfInstanceDetail['model'],
      currentNodeIds: ['ap-a', 'ap-b'],
      myPendingTasks: [pendingTask(77, 'A 臂', 'ap-a'), pendingTask(78, 'B 臂', 'ap-b')],
    }))

    // 未选目标:工具栏必须是通用「同意」,不能串成 A 臂的自定义文案。
    expect(await screen.findByRole('button', { name: /^同\s*意$/ })).toBeTruthy()
    expect(screen.queryByRole('button', { name: 'A臂专属同意' })).toBeNull()
  })

  it('单条待办自动锁定目标 task,同意带上 taskId 与请求键', async () => {
    mount(detailOf({ myPendingTasks: [pendingTask(77, '经理审批')] }))

    fireEvent.click(await screen.findByRole('button', { name: /同\s*意/ }))
    fireEvent.click(okButton())

    await waitFor(() => expect(wfTaskApi.approve).toHaveBeenCalled())
    const body = vi.mocked(wfTaskApi.approve).mock.calls[0]![0]
    expect(body).toMatchObject({ taskId: 77, comment: null, toUserId: 0, targetNodeId: null })
    expect(typeof body.requestId).toBe('string')
  })

  it('办理提交中禁用取消,完成后才关闭', async () => {
    let release!: () => void
    vi.mocked(wfTaskApi.approve).mockImplementationOnce(() => new Promise((resolve) => {
      release = () => resolve({ instanceId: 5, instanceStatus: 1 })
    }))
    mount(detailOf({ myPendingTasks: [pendingTask(77, '经理审批')] }))

    fireEvent.click(await screen.findByRole('button', { name: /同\s*意/ }))
    fireEvent.click(okButton())
    const cancel = screen.getByRole('button', { name: /取\s*消/ }) as HTMLButtonElement
    await waitFor(() => expect(cancel.disabled).toBe(true))
    fireEvent.click(cancel)
    expect(screen.getByPlaceholderText('填写意见（可选，最多 1000 字）')).toBeTruthy()

    release()
    await waitFor(() => expect(wfTaskApi.approve).toHaveBeenCalledTimes(1))
    await waitFor(() => expect(vi.mocked(wfInstanceApi.get).mock.calls.length).toBeGreaterThan(1))
  })

  it('19 位 taskId 提交时保持十进制字符串', async () => {
    const taskId = '9223372036854775807'
    mount(detailOf({ myPendingTasks: [pendingTask(taskId, '经理审批')] }))

    fireEvent.click(await screen.findByRole('button', { name: /同\s*意/ }))
    fireEvent.click(okButton())

    await waitFor(() => expect(wfTaskApi.approve).toHaveBeenCalled())
    expect(vi.mocked(wfTaskApi.approve).mock.calls[0]![0].taskId).toBe(taskId)
  })

  it('多条待办不替用户挑目标:未选就提交被挡住,不发请求', async () => {
    mount(detailOf({ myPendingTasks: [pendingTask(77, 'A 臂审批'), pendingTask(78, 'B 臂审批')] }))

    fireEvent.click(await screen.findByRole('button', { name: /同\s*意/ }))
    expect(screen.getAllByText('选择目标任务').length).toBeGreaterThan(0)
    fireEvent.click(okButton())

    await waitFor(() => expect(screen.getByText('请选择一个目标任务')).toBeTruthy())
    expect(wfTaskApi.approve).not.toHaveBeenCalled()
  })

  it('多条待办显式选择后把动作提交到目标 task', async () => {
    mount(detailOf({ myPendingTasks: [pendingTask(77, 'A 臂审批'), pendingTask(78, 'B 臂审批')] }))

    fireEvent.click(await screen.findByRole('button', { name: /同\s*意/ }))
    fireEvent.mouseDown(document.querySelector('.ant-modal .ant-select-content')!)
    fireEvent.click(await screen.findByTitle('B 臂审批'))
    fireEvent.click(okButton())

    await waitFor(() => expect(wfTaskApi.approve).toHaveBeenCalled())
    expect(vi.mocked(wfTaskApi.approve).mock.calls[0]![0]).toMatchObject({ taskId: 78 })
  })

  it('禁用的动作从详情页和更多菜单移除，仍可执行其他审批操作', async () => {
    mount(detailOf({
      myPendingTasks: [pendingTask(77, '经理审批')],
      model: { ...detailOf().model, allowTransfer: false, allowDelegate: false, allowReturn: false, allowCancel: false },
    }))
    await screen.findByRole('button', { name: /同\s*意/ })
    expect(screen.queryByRole('button', { name: /退\s*回/ })).toBeNull()
    expect(screen.queryByRole('button', { name: /撤\s*销/ })).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: /更\s*多/ }))
    await screen.findByRole('menuitem', { name: /加\s*签/ })
    expect(screen.queryByRole('menuitem', { name: /转\s*办/ })).toBeNull()
    expect(screen.queryByRole('menuitem', { name: /委\s*托/ })).toBeNull()
  })

  it('退回后关闭直接重提时不显示重提按钮', async () => {
    mount(detailOf({ model: { ...detailOf().model, allowDirectResubmit: false } }), [{ eventType: 14, sequence: 4 }])
    await screen.findByRole('button', { name: /撤\s*销/ })
    expect(screen.queryByRole('button', { name: /重新提交/ })).toBeNull()
  })

  it('转办未选人时被挡住,不发请求', async () => {
    mount(detailOf({ myPendingTasks: [pendingTask(77, '经理审批')] }))

    fireEvent.click(await screen.findByRole('button', { name: /更\s*多/ }))
    fireEvent.click(await screen.findByRole('menuitem', { name: /转\s*办/ }))
    fireEvent.click(okButton())

    await waitFor(() => expect(screen.getByText('请选择转办对象')).toBeTruthy())
    expect(wfTaskApi.transfer).not.toHaveBeenCalled()
  })

  it('网络失败复用同一请求键重试,业务失败后换新键', async () => {
    mount(detailOf({ myPendingTasks: [pendingTask(77, '经理审批')] }))
    await screen.findByRole('button', { name: /同\s*意/ })

    // 第一次:网络层没拿到确定结果 → 保留同键
    vi.mocked(wfTaskApi.approve).mockRejectedValueOnce(new TypeError('Failed to fetch'))
    fireEvent.click(screen.getByRole('button', { name: /同\s*意/ }))
    fireEvent.click(okButton())
    await waitFor(() => expect(wfTaskApi.approve).toHaveBeenCalledTimes(1))
    await waitOkIdle()
    const first = vi.mocked(wfTaskApi.approve).mock.calls[0]![0].requestId

    // 第二次:同一个弹窗内重试,键必须一样(服务端回执才能兜住"其实已经成功了")
    vi.mocked(wfTaskApi.approve).mockRejectedValueOnce(new ApiError(48001, 'busy'))
    fireEvent.click(okButton())
    await waitFor(() => expect(wfTaskApi.approve).toHaveBeenCalledTimes(2))
    await waitOkIdle()
    expect(vi.mocked(wfTaskApi.approve).mock.calls[1]![0].requestId).toBe(first)

    // 第三次:上一轮已是业务失败(结算完成)→ 换新键
    fireEvent.click(okButton())
    await waitFor(() => expect(wfTaskApi.approve).toHaveBeenCalledTimes(3))
    expect(vi.mocked(wfTaskApi.approve).mock.calls[2]![0].requestId).not.toBe(first)
  }, 10_000)

  it('网络失败后编辑载荷会为下一次请求换键', async () => {
    mount(detailOf({ myPendingTasks: [pendingTask(77, '经理审批')] }))
    vi.mocked(wfTaskApi.approve).mockRejectedValueOnce(new TypeError('Failed to fetch'))

    fireEvent.click(await screen.findByRole('button', { name: /同\s*意/ }))
    fireEvent.click(okButton())
    await waitFor(() => expect(wfTaskApi.approve).toHaveBeenCalledTimes(1))
    await waitOkIdle()
    const first = vi.mocked(wfTaskApi.approve).mock.calls[0]![0].requestId

    fireEvent.change(screen.getByPlaceholderText('填写意见（可选，最多 1000 字）'), { target: { value: '修改后的意见' } })
    fireEvent.click(okButton())
    await waitFor(() => expect(wfTaskApi.approve).toHaveBeenCalledTimes(2))
    expect(vi.mocked(wfTaskApi.approve).mock.calls[1]![0].requestId).not.toBe(first)
  })

  it('网络失败后修改业务表单会为新变量换请求键', async () => {
    const withForm = createDefaultModel()
    withForm.formSchema = {
      version: 1,
      fields: [{ key: 'amount', label: '金额', type: 'money', required: true }],
    }
    withForm.root.next = createApprovalNode({
      id: 'ap1',
      name: '经理审批',
      props: { formPerms: [{ field: 'amount', access: 'editable' }] },
    })
    mount(detailOf({
      model: withForm as WfInstanceDetail['model'],
      variablesJson: '{"amount":8000}',
      myPendingTasks: [pendingTask(77, '经理审批')],
      currentTasks: [{ taskId: 77, tokenId: 1, nodeId: 'ap1', nodeName: '经理审批' }],
    }))
    vi.mocked(wfTaskApi.approve).mockRejectedValueOnce(new TypeError('Failed to fetch'))

    fireEvent.click(await screen.findByRole('button', { name: /同\s*意/ }))
    fireEvent.click(okButton())
    await waitFor(() => expect(wfTaskApi.approve).toHaveBeenCalledTimes(1))
    await waitOkIdle()
    const first = vi.mocked(wfTaskApi.approve).mock.calls[0]![0].requestId

    fireEvent.change(screen.getByLabelText('金额'), { target: { value: '9000' } })
    await waitFor(() => expect((screen.getByLabelText('金额') as HTMLInputElement).value).toBe('9000.00'))
    fireEvent.click(okButton())

    await waitFor(() => expect(wfTaskApi.approve).toHaveBeenCalledTimes(2))
    expect(vi.mocked(wfTaskApi.approve).mock.calls[1]![0]).toMatchObject({ variablesJson: '{"amount":9000}' })
    expect(vi.mocked(wfTaskApi.approve).mock.calls[1]![0].requestId).not.toBe(first)
  })

  it('切换实例会隐藏旧操作，旧请求完成后不覆盖新详情或关闭新动作', async () => {
    let releaseOld!: () => void
    let releaseNewDetail!: () => void
    const oldDetail = detailOf({ id: 5, definitionName: '旧流程', myPendingTasks: [pendingTask(77, '旧审批')] })
    const newDetail = detailOf({
      id: 6,
      definitionName: '新流程',
      myPendingTasks: [pendingTask(88, '新审批')],
      currentTasks: [{ taskId: 88, tokenId: 2, nodeId: 'ap1', nodeName: '新审批' }],
    })
    vi.mocked(wfInstanceApi.get).mockImplementation((instanceId) => {
      if (String(instanceId) === '5') return Promise.resolve(oldDetail)
      return new Promise((resolve) => { releaseNewDetail = () => resolve(newDetail) })
    })
    vi.mocked(wfInstanceApi.history).mockResolvedValue([])
    vi.mocked(wfTaskApi.approve).mockImplementationOnce(() => new Promise((resolve) => {
      releaseOld = () => resolve({ instanceId: 5, instanceStatus: 1 })
    }))

    const view = render(<AntdApp><WfInstanceDetailPage /></AntdApp>)
    fireEvent.click(await screen.findByRole('button', { name: /同\s*意/ }))
    fireEvent.click(okButton())
    await waitFor(() => expect(wfTaskApi.approve).toHaveBeenCalledTimes(1))

    currentRouteId = '6'
    view.rerender(<AntdApp><WfInstanceDetailPage /></AntdApp>)
    await waitFor(() => expect(screen.queryByRole('button', { name: /同\s*意/ })).toBeNull())
    expect(screen.queryByText('旧流程')).toBeNull()

    await act(async () => { releaseNewDetail() })
    expect(await screen.findByText('新流程')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: /同\s*意/ }))
    expect(screen.getByPlaceholderText('填写意见（可选，最多 1000 字）')).toBeTruthy()

    await act(async () => { releaseOld() })
    await waitFor(() => expect(screen.getByPlaceholderText('填写意见（可选，最多 1000 字）')).toBeTruthy())
    expect(screen.getByText('新流程')).toBeTruthy()

    fireEvent.click(okButton())
    await waitFor(() => expect(wfTaskApi.approve).toHaveBeenCalledTimes(2))
    expect(vi.mocked(wfTaskApi.approve).mock.calls[1]![0].taskId).toBe(88)
  })

  it('拿回只在服务端给出 myTakeBackTaskId 时出现,并打在那条 task 上', async () => {
    mount(detailOf({ myTakeBackTaskId: 88 }))

    fireEvent.click(await screen.findByRole('button', { name: /拿\s*回/ }))
    fireEvent.click(okButton())

    await waitFor(() => expect(wfTaskApi.takeBack).toHaveBeenCalled())
    expect(vi.mocked(wfTaskApi.takeBack).mock.calls[0]![0]).toMatchObject({ taskId: 88 })
  })

  it('没有 myTakeBackTaskId 时不给拿回入口', async () => {
    mount(detailOf({}))
    await screen.findByRole('button', { name: /撤\s*销/ })
    expect(screen.queryByRole('button', { name: /拿\s*回/ })).toBeNull()
    expect(screen.queryByRole('button', { name: /重新提交/ })).toBeNull()
  })

  it('已有同意记录后不再给撤销入口,催办仍在', async () => {
    mount(detailOf({
      hisTasks: [{ id: 1, nodeId: 'ap1', action: 1, userId: 100, createTime: '2026-01-01T01:00:00Z' }],
      currentTasks: [{ taskId: 90, tokenId: 1, nodeId: 'ap1', nodeName: '经理审批' }],
    }))

    await screen.findByRole('button', { name: /催\s*办/ })
    expect(screen.queryByRole('button', { name: /撤\s*销/ })).toBeNull()
  })

  it('催办不生成请求键(不进 receipt),只带 taskId', async () => {
    mount(detailOf({ currentTasks: [{ taskId: 90, tokenId: 1, nodeId: 'ap1', nodeName: '经理审批' }] }))

    fireEvent.click(await screen.findByRole('button', { name: /催\s*办/ }))
    fireEvent.click(okButton())

    await waitFor(() => expect(wfTaskApi.urge).toHaveBeenCalled())
    expect(vi.mocked(wfTaskApi.urge).mock.calls[0]![0]).toEqual({ taskId: 90 })
  })

  it('当前任务与催办目标均隐藏底层技术编号，同名节点按办理人或序号区分', async () => {
    mount(detailOf({
      currentTasks: [
        {
          taskId: '9000000000000000001',
          tokenId: '9000000000000000002',
          nodeVisitId: '9000000000000000003',
          nodeId: 'ap1',
          nodeName: '经理审批',
          approvalMode: 'any',
          participants: [{ actorId: 1, userId: 101, displayName: '张三', status: 1, sort: 0 }],
        },
        {
          taskId: '9000000000000000004',
          tokenId: '9000000000000000005',
          nodeVisitId: '9000000000000000006',
          nodeId: 'ap2',
          nodeName: '财务审批',
          approvalMode: 'any',
          participants: [],
        },
        {
          taskId: '9000000000000000007',
          tokenId: '9000000000000000008',
          nodeVisitId: '9000000000000000009',
          nodeId: 'ap2',
          nodeName: '财务审批',
          approvalMode: 'any',
          participants: [],
        },
      ],
    }))

    expect(await screen.findByText('当前待审批')).toBeTruthy()
    expect(screen.queryByText(/NodeVisit #/)).toBeNull()
    expect(screen.queryByText(/Token #/)).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: /催\s*办/ }))
    fireEvent.mouseDown(document.querySelector('.ant-modal .ant-select-content')!)
    expect(await screen.findByTitle('财务审批 (2)')).toBeTruthy()
    expect(screen.getAllByTitle('经理审批：张三').length).toBeGreaterThanOrEqual(1)
    expect(screen.queryByTitle(/NodeVisit #|Token #|9000000000000000006/)).toBeNull()
  })

  it('退回事件是最新生命周期且无活动并行分叉时显示重提', async () => {
    mount(detailOf({ variablesJson: '{"days":3}' }), [
      { id: 1, eventType: 12, sequence: 3 },
      { id: 2, eventType: 14, sequence: 4 },
    ] as WfHistoryItem[])

    fireEvent.click(await screen.findByRole('button', { name: /重新提交/ }))
    fireEvent.click(okButton())

    await waitFor(() => expect(wfInstanceApi.resubmit).toHaveBeenCalled())
    expect(vi.mocked(wfInstanceApi.resubmit).mock.calls[0]![0]).toMatchObject({
      instanceId: '5',
      variablesJson: '{"days":3}',
    })
  })

  it('最近一次生命周期是已重提时不再显示重提', async () => {
    mount(detailOf(), [
      { id: 1, eventType: 14, sequence: 4 },
      { id: 2, eventType: 12, sequence: 5 },
    ] as WfHistoryItem[])
    await screen.findByRole('button', { name: /撤\s*销/ })
    expect(screen.queryByRole('button', { name: /重新提交/ })).toBeNull()
  })

  it('重提表单忽略历史 hidden/readonly 权限并提交发起人自选人员', async () => {
    const withForm = createDefaultModel()
    withForm.formSchema = {
      version: 1,
      fields: [{ key: 'title', label: '标题', type: 'text', required: true }],
    }
    withForm.root.next = createApprovalNode({
      id: 'ap1',
      name: '经理审批',
      props: {
        assignee: { provider: 'selfSelect' },
        formPerms: [{ field: 'title', access: 'hidden' }],
      },
    })
    mount(detailOf({
      model: withForm as WfInstanceDetail['model'],
      variablesJson: '{"title":"原值"}',
      visitedNodeIds: ['start', 'ap1'],
      hisTasks: [{ id: 9, nodeId: 'ap1', action: 2, userId: 100 }],
    }), [{ id: 2, eventType: 14, sequence: 4 }] as WfHistoryItem[])

    fireEvent.click(await screen.findByRole('button', { name: /重新提交/ }))
    const titleInputs = await screen.findAllByLabelText('标题')
    expect(titleInputs).toHaveLength(1)
    expect(titleInputs[0]).toHaveProperty('disabled', false)
    fireEvent.change(titleInputs[0]!, { target: { value: '重提值' } })
    fireEvent.click(screen.getByRole('button', { name: 'choose-users' }))
    fireEvent.click(okButton())

    await waitFor(() => expect(wfInstanceApi.resubmit).toHaveBeenCalled())
    expect(vi.mocked(wfInstanceApi.resubmit).mock.calls[0]![0]).toMatchObject({
      instanceId: '5',
      variablesJson: '{"title":"重提值"}',
      selectedUserIdsByNode: { ap1: [321] },
    })
  })

  it('活动中的并行分叉阻止重提', async () => {
    mount(detailOf({
      parallelForks: [{ forkId: 1, nodeId: 'pa1', status: 1, arms: [] }],
    }), [{ id: 2, eventType: 14, sequence: 4 }] as WfHistoryItem[])
    await screen.findByRole('button', { name: /撤\s*销/ })
    expect(screen.queryByRole('button', { name: /重新提交/ })).toBeNull()
  })

  it('审批人详情默认只读,节点授予 editable 的字段才可改', async () => {
    const withForm = createDefaultModel()
    withForm.formSchema = {
      version: 1,
      fields: [
        { key: 'amount', label: '金额', type: 'money', required: true },
        { key: 'reason', label: '事由', type: 'textarea', required: true },
      ],
    }
    withForm.root.next = createApprovalNode({
      id: 'ap1',
      name: '经理审批',
      props: { formPerms: [{ field: 'amount', access: 'editable' }] },
    })
    mount(detailOf({
      model: withForm as WfInstanceDetail['model'],
      variablesJson: JSON.stringify({ amount: 8000, reason: '差旅' }),
      myPendingTasks: [pendingTask(70, '经理审批')],
      currentTasks: [{ taskId: 70, tokenId: 1, nodeId: 'ap1', nodeName: '经理审批' }],
    }))

    expect(await screen.findByLabelText('金额')).toHaveProperty('disabled', false)
    expect(screen.getByLabelText('事由')).toHaveProperty('disabled', true)
  })

  it('阻断实例没有待办时仍回放金额和事由', async () => {
    const withForm = createDefaultModel()
    withForm.formSchema = {
      version: 1,
      fields: [
        { key: 'amount', label: '金额', type: 'money', required: true },
        { key: 'reason', label: '事由', type: 'textarea', required: true },
      ],
    }
    withForm.root.next = createApprovalNode({
      id: 'leader',
      name: '直属主管V2',
      props: {
        assignee: { provider: 'leader' },
        formPerms: [
          { field: 'amount', access: 'hidden' },
          { field: 'reason', access: 'hidden' },
        ],
      },
    })
    mount(detailOf({
      model: withForm as WfInstanceDetail['model'],
      starterUserId: 100,
      variablesJson: JSON.stringify({ amount: 8000, reason: '差旅' }),
      currentNodeIds: ['leader'],
      visitedNodeIds: ['start', 'leader'],
      blockedNodeIds: ['leader'],
      currentTasks: [],
      myPendingTasks: [],
      hisTasks: [{ id: 1, nodeId: 'leader', action: 11, userId: 0, isAutomatic: true }],
    }))

    const amount = await screen.findByLabelText('金额')
    expect((amount as HTMLInputElement).value).toMatch(/^8000(\.00)?$/)
    expect(screen.getByLabelText('事由')).toHaveProperty('value', '差旅')
  })

  it('回放非空并行分叉与各臂当前节点、状态和原因', async () => {
    mount(detailOf({
      model: {
        version: 1,
        root: {
          id: 'start',
          type: 'start',
          name: '开始',
          next: {
            id: 'pa1',
            type: 'parallel',
            name: '并行会签',
            parallelArms: [
              { id: 'finance', name: '模型财务', next: null },
              { id: 'legal', name: '法务审批', next: null },
              { id: 'ops', name: '', next: null },
            ],
            next: null,
          },
        },
      },
      parallelForks: [{
        forkId: 10,
        nodeId: 'pa1',
        nodeName: '并行会签',
        pendingArmCount: 1,
        status: 1,
        arms: [
          { forkId: 10, armId: 'finance', armName: '财务会签', childTokenId: 21, status: 1, currentNodeId: 'ap-fin', currentNodeName: '财务审批' },
          { forkId: 10, armId: 'legal', childTokenId: 22, status: 3, reason: '条件不满足' },
          { forkId: 10, armId: 'ops', childTokenId: 23, status: 2 },
        ],
      }],
    }))

    const heading = await screen.findByText('并行分支')
    const card = within(heading.closest('.ant-card') as HTMLElement)
    expect(card.getByText('并行会签')).toBeTruthy()
    expect(card.getByText('财务审批')).toBeTruthy()
    expect(card.queryByText(/#21/)).toBeNull()
    expect(card.getByText('条件不满足')).toBeTruthy()
    expect(card.getByText('财务会签')).toBeTruthy()
    expect(card.queryByText('finance')).toBeNull()
    expect(card.queryByText('模型财务')).toBeNull()
    expect(card.getByText('法务审批')).toBeTruthy()
    expect(card.queryByText('legal')).toBeNull()
    expect(card.getByText('ops')).toBeTruthy()
  })

  it('退回等待重提态下非发起人管理员仅可见终止，并展示强制退回原因提示', async () => {
    mount(
      detailOf({
        starterUserId: 999,
        returnedToStarter: true,
        currentTasks: [],
        blockedNodeIds: [],
        hisTasks: [{ id: 2, nodeId: 'ap1', action: 15, userId: 100, comment: '管理员强制退回修改' }],
      }),
      [
        { id: 10, eventType: 14, sequence: 3, payloadJson: JSON.stringify({ targetNodeId: 'start', comment: '管理员强制退回修改' }) },
      ] as WfHistoryItem[],
    )

    expect(await screen.findByText('退回原因')).toBeTruthy()
    expect((await screen.findAllByText('管理员强制退回修改')).length).toBeGreaterThanOrEqual(1)
    fireEvent.click(screen.getByRole('button', { name: '运维干预' }))
    const items = await screen.findAllByRole('menuitem')
    expect(items.map((item) => item.textContent?.trim())).toEqual(['终止'])
  })

  it('运行中实例管理员运维干预包含强制退回', async () => {
    mount(detailOf({
      starterUserId: 999,
      returnedToStarter: false,
      currentTasks: [{ taskId: 90, tokenId: 1, nodeId: 'ap1', nodeName: '经理审批' }],
    }))

    fireEvent.click(await screen.findByRole('button', { name: '运维干预' }))
    const items = await screen.findAllByRole('menuitem')
    expect(items.map((item) => item.textContent?.trim())).toEqual(['强制转办', '跳过节点', '强制退回', '终止'])
  })

  it('开启手机免登审批后发起人可手动发送手机审批链接', async () => {
    vi.mocked(wfMobileShareApi.getPreference).mockResolvedValueOnce({ hostEnabled: true, userEnabled: false })
    vi.mocked(wfMobileShareApi.send).mockResolvedValueOnce({ sentCount: 1, maskedRecipients: ['b***@example.test'] })
    mount(detailOf({
      starterUserId: 100,
      returnedToStarter: false,
      currentTasks: [{ taskId: 90, tokenId: 1, nodeId: 'ap1', nodeName: '经理审批' }],
      model: {
        version: 1,
        root: { id: 'start', type: 'start', name: '发起', next: { id: 'ap1', type: 'approval', name: '经理审批', props: {}, next: null } },
      },
    }))

    fireEvent.click(await screen.findByRole('button', { name: '发送手机审批' }))
    await waitFor(() => expect(wfMobileShareApi.send).toHaveBeenCalledWith({ instanceId: '5' }))
  })

  it('节点审批详情弹窗隐藏技术信息与底层引擎编号', async () => {
    mount(detailOf({
      currentTasks: [{
        taskId: '884722876444672',
        tokenId: '884716991287296',
        nodeVisitId: '884722876399617',
        nodeId: 'ap1',
        nodeName: '经理审批',
        approvalMode: 'any',
        participants: [{ actorId: 1, userId: 101, displayName: '张三', status: 1, sort: 0 }],
      }],
    }))

    await waitFor(() => expect(document.querySelector('[data-wf-node-id="ap1"]')).toBeTruthy())
    fireEvent.click(document.querySelector<HTMLElement>('[data-wf-node-id="ap1"]')!)
    const modal = await waitFor(() => {
      const el = document.querySelector('[data-wf-approval-detail="ap1"]')
      expect(el).toBeTruthy()
      return el!
    })
    expect(modal.textContent).not.toContain('技术信息')
    expect(modal.textContent).not.toContain('Task #')
    expect(modal.textContent).not.toContain('Token #')
    expect(modal.textContent).not.toContain('NodeVisit #')
    expect(modal.textContent).not.toContain('884722876444672')
  })

  it('普通用户隐藏运维事件流，有监控权限的管理员可见友好事件名且不暴露底层编号', async () => {
    const historyRows = [
      { id: 1, sequence: 1, eventType: 1, nodeId: 'start', tokenId: '884716991287296', nodeVisitId: '884722876399617' },
      { id: 2, sequence: 2, eventType: 24, nodeId: 'ap1', tokenId: '884716991287296', nodeVisitId: '884722876399618' },
    ] as WfHistoryItem[]

    permState.allowAll = false
    mount(detailOf(), historyRows)
    await screen.findByText('请假')
    expect(screen.queryByText('事件流（运维）')).toBeNull()
    cleanup()

    permState.allowAll = true
    mount(detailOf(), historyRows)
    const header = await screen.findByText('事件流（运维）')
    fireEvent.click(header)
    expect(await screen.findByText('手机免登审批')).toBeTruthy()
    expect(screen.queryByText(/Token #|NodeVisit #|884716991287296/)).toBeNull()
  })
})
