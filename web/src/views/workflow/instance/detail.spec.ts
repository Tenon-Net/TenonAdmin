import { afterEach, describe, expect, it, vi } from 'vitest'
import { createApp, defineComponent, h, nextTick, type App } from 'vue'
import { createI18n } from 'vue-i18n'
import zhCN from '@/locales/zh-CN'
import Detail from './detail.vue'

const {
  getInstance,
  getHistory,
  takeBack,
  approve,
  runConfirm,
  authState,
  routeState,
  routerPush,
  routerResolve,
  removeTab,
  mobileGetPref,
  mobileSend,
} = vi.hoisted(() => ({
  getInstance: vi.fn(),
  getHistory: vi.fn(),
  takeBack: vi.fn(),
  approve: vi.fn(),
  runConfirm: vi.fn(),
  authState: { allowAll: false },
  routeState: {
    params: {} as Record<string, unknown>,
    path: '/workflow/instance/1/detail',
    query: {} as Record<string, unknown>,
  },
  routerPush: vi.fn(),
  routerResolve: vi.fn(),
  removeTab: vi.fn(),
  mobileGetPref: vi.fn().mockResolvedValue({ hostEnabled: false, userEnabled: false }),
  mobileSend: vi.fn().mockResolvedValue({ sentCount: 1, maskedRecipients: ['b***@example.test'] }),
}))

vi.mock('naive-ui', async (importOriginal) => ({
  ...await importOriginal<typeof import('naive-ui')>(),
  useMessage: () => ({ error: vi.fn(), warning: vi.fn(), success: vi.fn() }),
}))
vi.mock('vue-router', () => ({
  useRoute: () => routeState,
  useRouter: () => ({ push: routerPush, resolve: routerResolve }),
}))
vi.mock('@/api', async (importOriginal) => ({
  ...await importOriginal<typeof import('@/api')>(),
  wfInstanceApi: { get: getInstance, history: getHistory },
  wfTaskApi: { takeBack, approve },
  wfMobileShareApi: { getPreference: mobileGetPref, send: mobileSend },
}))
vi.mock('@/composables/useConfirm', () => ({ useConfirm: () => ({ run: runConfirm }) }))
vi.mock('@/composables/useTabTitle', () => ({ useTabTitle: () => vi.fn() }))
vi.mock('@/stores/tabs', () => ({ useTabsStore: () => ({ removeTab }) }))
vi.mock('@/stores/user', () => ({ useUserStore: () => ({ userInfo: { userId: 1 } }) }))
vi.mock('@/stores/auth', () => ({ useAuthStore: () => ({ hasPerm: () => authState.allowAll }) }))
vi.mock('@/components/DetailPage/index.vue', () => ({
  default: defineComponent({
    emits: ['back'],
    setup: (_, { emit, slots }) => () => h('div', [
      h('button', {
        type: 'button',
        'data-testid': 'detail-back',
        'aria-label': '返回',
        onClick: () => emit('back'),
      }),
      slots.actions?.(),
      slots.default?.(),
    ]),
  }),
}))
vi.mock('@/components/UserSelect/index.vue', () => ({ default: { render: () => null } }))
vi.mock('../definition/components/WfNodeTree.vue', () => ({ default: { render: () => null } }))
vi.mock('../components/WfFormMount.vue', () => ({
  default: defineComponent({
    props: {
      formSchema: Object,
      variablesJson: String,
      permissions: Array,
    },
    setup: (props) => () => {
      const schema = props.formSchema as { fields?: Array<{ key: string; label: string }> } | undefined
      const values = JSON.parse(props.variablesJson ?? '{}') as Record<string, unknown>
      const permissions = props.permissions as Array<{ field: string; access: string }> | undefined
      return h('div', schema?.fields
        ?.filter((field) => permissions?.find((permission) => permission.field === field.key)?.access !== 'hidden')
        .map((field) => `${field.label}${String(values[field.key] ?? '')}`))
    },
  }),
}))
let app: App<Element> | undefined

afterEach(() => {
  authState.allowAll = false
  routeState.params = {}
  routeState.path = '/workflow/instance/1/detail'
  routeState.query = {}
  routerPush.mockReset()
  routerResolve.mockReset()
  removeTab.mockReset()
  app?.unmount()
  app = undefined
  document.body.replaceChildren()
})

async function mountDetail(detail: Record<string, unknown>, history: unknown[] = [], id: number | string = 1) {
  getInstance.mockResolvedValueOnce(detail)
  getHistory.mockResolvedValueOnce(history)
  const host = document.createElement('div')
  document.body.append(host)
  app = createApp(Detail, { id })
  app.use(createI18n({ legacy: false, locale: 'zh-CN', messages: { 'zh-CN': zhCN } }))
  app.mount(host)
  await nextTick()
  await nextTick()
  return host
}

function defaultResolveRoute(to: string) {
  const path = to.split(/[?#]/, 1)[0] || ''
  const knownRoutes: Record<string, { name: string }> = {
    '/login': { name: 'login' },
    '/initialization-error': { name: 'initialization-error' },
    '/workflow/todo': { name: 'workflow-todo' },
    '/workflow/done': { name: 'workflow-done' },
    '/workbench': { name: 'workbench' },
    '/mixing/sops': { name: 'mixing-sops' },
    '/workflow/instance/1/detail': { name: 'detail-workflow-instance' },
  }
  const hit = knownRoutes[path]
  if (hit) return { path, name: hit.name, matched: [{ name: 'layout' }, { name: hit.name }] }
  return { path, name: 'not-found', matched: [{ name: 'layout' }, { name: 'not-found' }] }
}

async function mountRouteDetail(options: {
  id?: string
  path?: string
  from?: unknown
} = {}) {
  const id = options.id ?? '1'
  routeState.params = { id }
  routeState.path = options.path ?? `/workflow/instance/${id}/detail`
  routeState.query = options.from === undefined ? {} : { from: options.from }
  routerResolve.mockImplementation((to: string) => defaultResolveRoute(to))
  getInstance.mockResolvedValueOnce({ id, definitionName: '审批单', status: 1, hisTasks: [] })
  getHistory.mockResolvedValueOnce([])
  const host = document.createElement('div')
  document.body.append(host)
  app = createApp(Detail)
  app.use(createI18n({ legacy: false, locale: 'zh-CN', messages: { 'zh-CN': zhCN } }))
  app.mount(host)
  await nextTick()
  await nextTick()
  return host
}

async function clickBack(host: ParentNode) {
  const backButton = host.querySelector<HTMLButtonElement>('[data-testid="detail-back"]')
  expect(backButton).toBeTruthy()
  backButton!.dispatchEvent(new MouseEvent('click', { bubbles: true }))
  await Promise.resolve()
  await nextTick()
}

describe('workflow instance detail variables', () => {
  it.each([true, false])('按模型显示退回、转办、委托和撤销，缺省允许 (%s)', async (enabled) => {
    const host = await mountDetail({
      id: 1, status: 1, starterUserId: 1, myPendingTasks: [{ taskId: 2, nodeId: 'review' }],
      model: enabled ? {} : { allowReturn: false, allowTransfer: false, allowDelegate: false, allowCancel: false },
    })
    const labels = Array.from(host.querySelectorAll('button'), button => button.textContent?.trim())
    expect(labels).toContain('同意')
    for (const label of ['退回', '更多', '撤销']) expect(labels.includes(label)).toBe(enabled)
  })

  it.each([true, false])('退回后重提按钮遵循模型策略 (%s)', async (enabled) => {
    const host = await mountDetail({
      id: 1, status: 1, starterUserId: 1, model: { allowDirectResubmit: enabled },
    }, [{ eventType: 14, sequence: 4 }])
    const labels = Array.from(host.querySelectorAll('button'), button => button.textContent?.trim())
    expect(labels.includes('重新提交')).toBe(enabled)
  })

  it('用原始十进制字符串 Id 加载详情和历史', async () => {
    const id = '9007199254740993'
    await mountDetail({ id, definitionName: '大 Id 流程', status: 1, hisTasks: [] }, [], id)

    expect(getInstance).toHaveBeenCalledWith(id)
    expect(getHistory).toHaveBeenCalledWith(id)
  })

  it('lets the built-in form exclusively display variables while preserving consumer summaries', async () => {
    const base = {
      id: 1,
      definitionId: 1,
      definitionName: '请假',
      status: 1,
      variablesJson: JSON.stringify({ public: '公开', secret: '隐藏内容' }),
      hisTasks: [],
    }

    let host = await mountDetail({
      ...base,
      model: {
        version: 1,
        formSchema: { version: 1, fields: [{ key: 'public', label: '公开字段', type: 'text' }] },
        root: { id: 'start', type: 'start', name: '开始', next: null },
      },
    })
    expect(host.textContent).toContain('公开字段')
    expect(host.textContent).not.toContain('隐藏内容')

    app?.unmount()
    app = undefined
    host.remove()
    host = await mountDetail({ ...base, formComponent: 'biz/leave/form' })
    expect(host.textContent).toContain('隐藏内容')
  })

  it('applies current approval permissions without a pending task', async () => {
    const host = await mountDetail({
      id: 1,
      definitionId: 1,
      definitionName: '请假',
      status: 1,
      variablesJson: JSON.stringify({ public: '公开内容', secret: 'secret' }),
      currentNodeIds: ['approval'],
      hisTasks: [],
      model: {
        version: 1,
        formSchema: {
          version: 1,
          fields: [
            { key: 'public', label: '公开字段', type: 'text' },
            { key: 'secret', label: '敏感字段', type: 'text' },
          ],
        },
        root: {
          id: 'approval',
          type: 'approval',
          name: '审批',
          props: { formPerms: [{ field: 'secret', access: 'hidden' }] },
          next: null,
        },
      },
    })

    expect(host.textContent).toContain('公开内容')
    expect(host.textContent).not.toContain('secret')
  })

  it('keeps hidden fields out of terminal replay', async () => {
    const host = await mountDetail({
      id: 1,
      definitionId: 1,
      definitionName: '请假',
      status: 2,
      variablesJson: JSON.stringify({ public: '公开内容', secret: 'secret' }),
      currentNodeIds: [],
      visitedNodeIds: ['approval'],
      hisTasks: [],
      model: {
        version: 1,
        formSchema: {
          version: 1,
          fields: [
            { key: 'public', label: '公开字段', type: 'text' },
            { key: 'secret', label: '敏感字段', type: 'text' },
          ],
        },
        root: {
          id: 'start',
          type: 'start',
          name: '开始',
          next: {
            id: 'approval',
            type: 'approval',
            name: '审批',
            props: { formPerms: [{ field: 'secret', access: 'hidden' }] },
            next: null,
          },
        },
      },
    })

    expect(host.textContent).toContain('公开内容')
    expect(host.textContent).not.toContain('secret')
  })

  it('applies the current user history node permissions without a pending task', async () => {
    const host = await mountDetail({
      id: 1,
      definitionId: 1,
      definitionName: '历史审批',
      status: 2,
      variablesJson: JSON.stringify({ public: '公开内容', secret: 'secret' }),
      currentNodeIds: [],
      visitedNodeIds: [],
      hisTasks: [{ userId: 1, nodeId: 'historical-approval', action: 1 }],
      model: {
        version: 1,
        formSchema: {
          version: 1,
          fields: [
            { key: 'public', label: '公开字段', type: 'text' },
            { key: 'secret', label: '敏感字段', type: 'text' },
          ],
        },
        root: {
          id: 'start',
          type: 'start',
          name: '开始',
          next: {
            id: 'historical-approval',
            type: 'approval',
            name: '历史审批',
            props: { formPerms: [{ field: 'secret', access: 'hidden' }] },
            next: null,
          },
        },
      },
    })

    expect(host.textContent).toContain('公开内容')
    expect(host.textContent).not.toContain('secret')
  })

  it('keeps submitted form values when the only current node is blocked and hides them', async () => {
    const host = await mountDetail({
      id: 1,
      definitionId: 1,
      definitionName: '报销',
      status: 1,
      starterUserId: 1,
      variablesJson: JSON.stringify({ amount: 8000, reason: '差旅' }),
      currentNodeIds: ['leader'],
      visitedNodeIds: ['start', 'leader'],
      blockedNodeIds: ['leader'],
      hisTasks: [{ userId: 0, nodeId: 'leader', action: 11 }],
      model: {
        version: 1,
        formSchema: {
          version: 1,
          fields: [
            { key: 'amount', label: '金额', type: 'money', required: true },
            { key: 'reason', label: '事由', type: 'textarea', required: true },
          ],
        },
        root: {
          id: 'start',
          type: 'start',
          name: '发起',
          next: {
            id: 'leader',
            type: 'approval',
            name: '直属主管V2',
            props: {
              formPerms: [
                { field: 'amount', access: 'hidden' },
                { field: 'reason', access: 'hidden' },
              ],
            },
            next: null,
          },
        },
      },
    })

    expect(host.textContent).toContain('金额8000')
    expect(host.textContent).toContain('事由差旅')
  })

  it('keeps observer form values when only one current node hides the field', async () => {
    const host = await mountDetail({
      id: 1,
      definitionId: 1,
      definitionName: '报销',
      status: 1,
      variablesJson: JSON.stringify({ amount: 8000, reason: '差旅' }),
      currentNodeIds: ['finance', 'hr'],
      visitedNodeIds: ['finance', 'hr'],
      hisTasks: [],
      model: {
        version: 1,
        formSchema: {
          version: 1,
          fields: [
            { key: 'amount', label: '金额', type: 'money', required: true },
            { key: 'reason', label: '事由', type: 'textarea', required: true },
          ],
        },
        root: {
          id: 'finance',
          type: 'approval',
          name: '财务',
          props: { formPerms: [{ field: 'amount', access: 'readonly' }, { field: 'reason', access: 'readonly' }] },
          next: {
            id: 'hr',
            type: 'approval',
            name: '人事',
            props: { formPerms: [{ field: 'amount', access: 'hidden' }, { field: 'reason', access: 'hidden' }] },
            next: null,
          },
        },
      },
    })

    expect(host.textContent).toContain('金额8000')
    expect(host.textContent).toContain('事由差旅')
  })

  it('replays parallel arm state and ordered event identity', async () => {
    const host = await mountDetail({
      id: 1,
      definitionName: '并行审批',
      status: 1,
      currentNodeIds: ['approval-a'],
      currentTasks: [{ taskId: 201, tokenId: 11, nodeVisitId: 101, nodeId: 'approval-a', nodeName: '臂 A' }],
      parallelForks: [{
        forkId: 7,
        parentTokenId: 10,
        parentNodeVisitId: 100,
        nodeId: 'parallel',
        nodeName: '并行会签',
        parentTokenStatus: 4,
        pendingArmCount: 1,
        status: 1,
        arms: [
          {
            forkId: 7,
            armId: 'arm-a',
            armName: '财务会签',
            parentTokenId: 10,
            childTokenId: 11,
            status: 1,
            currentNodeId: 'approval-a',
            currentNodeName: '臂 A',
            childTokenStatus: 1,
          },
          {
            forkId: 7,
            armId: 'arm-b',
            parentTokenId: 10,
            childTokenId: 12,
            status: 2,
            childTokenStatus: 2,
            reason: 'completed',
          },
          {
            forkId: 7,
            armId: 'arm-c',
            parentTokenId: 10,
            childTokenId: 13,
            status: 2,
            childTokenStatus: 2,
          },
        ],
      }],
      model: {
        version: 1,
        root: {
          id: 'start',
          type: 'start',
          name: '开始',
          next: {
            id: 'parallel',
            type: 'parallel',
            name: '并行会签',
            parallelArms: [
              { id: 'arm-a', name: '模型旧名', next: null },
              { id: 'arm-b', name: '法务会签', next: null },
              { id: 'arm-c', name: '', next: null },
            ],
            next: null,
          },
        },
      },
      hisTasks: [],
    })

    expect(host.textContent).toContain('并行分支')
    expect(host.textContent).toContain('并行会签')
    expect(host.textContent).toContain('财务会签')
    expect(host.textContent).not.toContain('arm-a')
    expect(host.textContent).not.toContain('模型旧名')
    expect(host.textContent).toContain('法务会签')
    expect(host.textContent).not.toContain('arm-b')
    expect(host.textContent).toContain('arm-c')
    expect(host.textContent).toContain('臂 A')
    expect(host.textContent).toContain('等待汇合')
    expect(host.textContent).not.toContain('Token #11')
  })

  it('sends take-back to a concrete current task instead of the legacy first-task field', async () => {
    runConfirm.mockImplementation(async (action: () => Promise<unknown>) => {
      await action()
      return true
    })
    takeBack.mockResolvedValueOnce({})
    const host = await mountDetail({
      id: 1,
      definitionName: '并行拿回',
      status: 1,
      currentTaskId: 999,
      currentTasks: [
        { taskId: 201, tokenId: 11, nodeId: 'approval-a', nodeName: '臂 A' },
        { taskId: 202, tokenId: 12, nodeId: 'approval-b', nodeName: '臂 B' },
      ],
      myTakeBackTaskId: 201,
      hisTasks: [{ id: 1, userId: 1, action: 1, nodeId: 'before', nodeName: '前置', createTime: '' }],
    })

    const button = Array.from(host.querySelectorAll('button'))
      .find((item) => item.textContent?.includes('拿回'))
    expect(button).toBeTruthy()
    button?.dispatchEvent(new MouseEvent('click', { bubbles: true }))
    await nextTick()
    const confirm = Array.from(document.body.querySelectorAll('button'))
      .find((item) => item.textContent?.trim() === '确定')
    confirm?.dispatchEvent(new MouseEvent('click', { bubbles: true }))
    await nextTick()
    await nextTick()

    expect(takeBack).toHaveBeenCalledWith(expect.objectContaining({ taskId: 201 }))
    expect(takeBack).not.toHaveBeenCalledWith(expect.objectContaining({ taskId: 999 }))
  })

  it('shows the latest return reason, target and current node', async () => {
    const host = await mountDetail({
      id: 1,
      definitionName: '请假',
      status: 1,
      currentTasks: [{ taskId: 9, tokenId: 1, nodeId: 'approval', nodeName: '主管' }],
      hisTasks: [
        { id: 1, action: 1, comment: '同意了', nodeName: '初审', createTime: '2026-09-01T00:00:00', userId: 2 },
        { id: 2, action: 4, comment: '材料不全', nodeName: '主管', createTime: '2026-09-02T00:00:00', userId: 3 },
      ],
      model: { version: 1, root: { id: 'start', type: 'start', name: '发起人', next: null } },
    }, [
      { id: 8, eventType: 14, payloadJson: JSON.stringify({ targetNodeId: 'start', comment: '材料不全' }) },
    ])

    expect(host.textContent).toContain('退回原因')
    expect(host.textContent).toContain('材料不全')
    expect(host.textContent).toContain('退回到 发起人')
    expect(host.textContent).toContain('当前节点')
    expect(host.textContent).toContain('主管')
    expect(host.textContent).toContain('审批意见')
    expect(host.textContent).toContain('同意了')
  })

  it('labels automatic approval history as system handling', async () => {
    const host = await mountDetail({
      id: 1,
      definitionName: '自动审批',
      status: 2,
      hisTasks: [{
        id: 1,
        taskId: 9,
        nodeId: 'approval',
        nodeName: '主管审批',
        userId: 2,
        operatorName: '张三',
        isAutomatic: true,
        action: 1,
        createTime: '2026-09-02T00:00:00',
      }],
    })

    expect(host.textContent).toContain('系统自动处理（代张三）')
    expect(host.textContent).toContain('同意')
  })

  it('shows a retryable error when loading fails and does not pretend the detail exists', async () => {
    getInstance.mockRejectedValueOnce(new Error('boom'))
    getHistory.mockResolvedValueOnce([])
    const host = document.createElement('div')
    document.body.append(host)
    app = createApp(Detail, { id: 1 })
    app.use(createI18n({ legacy: false, locale: 'zh-CN', messages: { 'zh-CN': zhCN } }))
    app.mount(host)
    await nextTick()
    await nextTick()

    expect(host.textContent).toContain('审批详情加载失败')
    expect(host.textContent).not.toContain('基本信息')

    getInstance.mockResolvedValueOnce({ id: 1, definitionName: '请假', status: 1, hisTasks: [] })
    getHistory.mockResolvedValueOnce([])
    clickText(host, '重试')
    await expect.poll(() => host.textContent).toContain('请假')
  })

  it('keeps the comment when submit fails and ignores a second click until the first settles', async () => {
    let release: (value: boolean) => void = () => {}
    approve.mockImplementation(() => new Promise(() => {}))
    runConfirm.mockImplementation((action: () => Promise<unknown>) => {
      void action()
      return new Promise<boolean>((resolve) => { release = resolve })
    })
    const host = await mountDetail({
      id: 1,
      definitionName: '请假',
      status: 1,
      hisTasks: [],
      myPendingTasks: [{ taskId: 5, instanceId: 1, nodeId: 'approval', nodeName: '主管' }],
    })
    clickText(host, '同意')
    await nextTick()
    const textarea = document.body.querySelector('textarea')
    expect(textarea).toBeTruthy()
    setNativeValue(textarea!, '请补充附件')
    await nextTick()

    const confirm = buttonByText(document.body, '确定')
    confirm.dispatchEvent(new MouseEvent('click', { bubbles: true }))
    confirm.dispatchEvent(new MouseEvent('click', { bubbles: true }))
    await nextTick()
    expect(approve).toHaveBeenCalledTimes(1)
    expect(approve).toHaveBeenCalledWith(expect.objectContaining({ comment: '请补充附件', taskId: 5 }))
    expect(document.body.querySelector('textarea')?.value).toBe('请补充附件')

    getInstance.mockClear()
    release(false)
    await nextTick()
    await nextTick()
    expect(document.body.querySelector('textarea')?.value).toBe('请补充附件')
    expect(getInstance).not.toHaveBeenCalled()
  })

  it('退回等待重提态下非发起人管理员仅可见终止，并展示强制退回原因提示', async () => {
    authState.allowAll = true
    const host = await mountDetail(
      {
        id: 1,
        definitionName: '请假',
        status: 1,
        starterUserId: 99,
        returnedToStarter: true,
        currentTasks: [],
        blockedNodeIds: [],
        hisTasks: [{ id: 2, nodeId: 'ap1', action: 15, userId: 1, comment: '管理员强制退回修改' }],
        model: { version: 1, root: { id: 'start', type: 'start', name: '发起', next: { id: 'ap1', type: 'approval', name: '初审', next: null } } },
      },
      [
        { id: 10, eventType: 14, sequence: 3, payloadJson: JSON.stringify({ targetNodeId: 'start', comment: '管理员强制退回修改' }) },
      ],
    )
    expect(host.textContent).toContain('管理员强制退回修改')
    clickText(host, '运维干预')
    await nextTick()
    const options = [...document.querySelectorAll<HTMLElement>('.n-dropdown-option-body')].map((item) => item.textContent?.trim())
    expect(options).toEqual(['终止'])
  })

  it('运行中实例管理员运维干预包含强制退回', async () => {
    authState.allowAll = true
    const host = await mountDetail({
      id: 1,
      definitionName: '请假',
      status: 1,
      starterUserId: 99,
      returnedToStarter: false,
      currentTasks: [{ taskId: 5, tokenId: 1, nodeId: 'ap1', nodeName: '初审' }],
      hisTasks: [],
    })
    clickText(host, '运维干预')
    await nextTick()
    const options = [...document.querySelectorAll<HTMLElement>('.n-dropdown-option-body')].map((item) => item.textContent?.trim())
    expect(options).toEqual(['强制转办', '跳过节点', '强制退回', '终止'])
  })

  it('开启手机免登审批后发起人可手动发送手机审批链接', async () => {
    mobileGetPref.mockResolvedValueOnce({ hostEnabled: true, userEnabled: false })
    mobileSend.mockResolvedValueOnce({ sentCount: 1, maskedRecipients: ['b***@example.test'] })
    const host = await mountDetail({
      id: 1,
      definitionName: '报销',
      status: 1,
      starterUserId: 1,
      currentTasks: [{ taskId: 5, tokenId: 1, nodeId: 'ap1', nodeName: '审批' }],
      hisTasks: [],
      model: {
        version: 1,
        root: { id: 'start', type: 'start', name: '发起', next: { id: 'ap1', type: 'approval', name: '审批', props: {}, next: null } },
      },
    })
    await nextTick()
    clickText(host, '发送手机审批')
    await nextTick()
    expect(mobileSend).toHaveBeenCalledWith({ instanceId: 1 })
  })

  it('普通用户隐藏运维事件流，有监控权限的管理员可见友好事件名且不暴露底层编号', async () => {
    const historyRows = [
      { id: 1, sequence: 1, eventType: 1, nodeId: 'start', tokenId: '884716991287296', nodeVisitId: '884722876399617' },
      { id: 2, sequence: 2, eventType: 24, nodeId: 'ap1', tokenId: '884716991287296', nodeVisitId: '884722876399618' },
    ]
    const detailData = {
      id: 1,
      definitionName: '报销',
      status: 1,
      starterUserId: 1,
      currentTasks: [{ taskId: 5, tokenId: 1, nodeId: 'ap1', nodeName: '审批' }],
      hisTasks: [],
      model: {
        version: 1,
        root: { id: 'start', type: 'start', name: '发起', next: { id: 'ap1', type: 'approval', name: '审批', props: {}, next: null } },
      },
    }

    authState.allowAll = false
    const normalHost = await mountDetail(detailData, historyRows)
    expect(normalHost.textContent).not.toContain('事件流（运维）')
    app?.unmount()
    app = undefined
    document.body.replaceChildren()

    authState.allowAll = true
    const adminHost = await mountDetail(detailData, historyRows)
    expect(adminHost.textContent).toContain('事件流（运维）')
    expect(adminHost.textContent).toContain('手机免登审批')
    expect(adminHost.textContent).not.toContain('Token #')
    expect(adminHost.textContent).not.toContain('NodeVisit #')
    expect(adminHost.textContent).not.toContain('884716991287296')
  })
})

describe('workflow instance detail route-mode back navigation', () => {
  it('导航完成后关闭原详情标签，而不是已被路由更新的目标路径', async () => {
    routerPush.mockImplementation(async (target: string) => {
      // 模拟 Vue Router 在 push Promise resolve 之前更新响应式 route.path
      routeState.path = target.split(/[?#]/, 1)[0] || target
      return undefined
    })
    const host = await mountRouteDetail({ from: '/workflow/done' })

    await clickBack(host)

    expect(routerPush).toHaveBeenCalledWith('/workflow/done')
    expect(routeState.path).toBe('/workflow/done')
    expect(removeTab).toHaveBeenCalledTimes(1)
    expect(removeTab).toHaveBeenCalledWith('/workflow/instance/1/detail')
  })

  it('router.push 返回导航失败时不关闭当前详情标签', async () => {
    routerPush.mockResolvedValueOnce({ type: 4, from: '/workflow/instance/1/detail', to: '/workflow/todo' })
    const host = await mountRouteDetail({ from: '/workflow/done' })

    await clickBack(host)

    expect(routerPush).toHaveBeenCalledWith('/workflow/done')
    expect(removeTab).not.toHaveBeenCalled()
  })

  it.each([
    '/workbench',
    '/mixing/sops?sopCode=SOP-1',
    '/workflow/done?status=1',
  ])('保留合法站内业务来源路径并返回 (%s)', async (from) => {
    routerPush.mockImplementation(async (target: string) => {
      routeState.path = target.split(/[?#]/, 1)[0] || target
      return undefined
    })
    const host = await mountRouteDetail({ from })

    await clickBack(host)

    expect(routerPush).toHaveBeenCalledWith(from)
    expect(removeTab).toHaveBeenCalledWith('/workflow/instance/1/detail')
  })

  it.each([
    'https://evil.com/phish',
    'http://evil.com',
    '//evil.com/workbench',
    '/a\\b',
    '/workbench\n/evil',
    '/workbench\r\n/evil',
    '/workbench\u0000/evil',
    '/workbench\u007f/evil',
    'workbench',
    '/non-existent-route',
    '/login',
    '/login?redirect=/workbench',
    '/initialization-error',
    '/workflow/instance/1/detail',
    '/workflow/instance/1/detail?from=/workbench',
  ])('非法、受限、不存在或指向自身的来源路径回退到 /workflow/todo (%s)', async (from) => {
    routerPush.mockImplementation(async (target: string) => {
      routeState.path = target.split(/[?#]/, 1)[0] || target
      return undefined
    })
    const host = await mountRouteDetail({ from })

    await clickBack(host)

    expect(routerPush).toHaveBeenCalledWith('/workflow/todo')
    expect(removeTab).toHaveBeenCalledWith('/workflow/instance/1/detail')
  })

  it('路由解析无任何匹配记录（matched 为空）时回退到 /workflow/todo', async () => {
    routerPush.mockImplementation(async (target: string) => {
      routeState.path = target.split(/[?#]/, 1)[0] || target
      return undefined
    })
    const host = await mountRouteDetail({ from: '/unmatched-dynamic-page' })
    routerResolve.mockReturnValueOnce({ path: '/unmatched-dynamic-page', name: undefined, matched: [] })

    await clickBack(host)

    expect(routerPush).toHaveBeenCalledWith('/workflow/todo')
    expect(removeTab).toHaveBeenCalledWith('/workflow/instance/1/detail')
  })
})

function buttonByText(root: ParentNode, text: string) {
  const button = Array.from(root.querySelectorAll('button')).find((item) => item.textContent?.trim() === text)
  expect(button).toBeTruthy()
  return button!
}

function clickText(root: ParentNode, text: string) {
  buttonByText(root, text).dispatchEvent(new MouseEvent('click', { bubbles: true }))
}

function setNativeValue(el: HTMLTextAreaElement, value: string) {
  const proto = Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value')
  proto?.set?.call(el, value)
  el.dispatchEvent(new Event('input', { bubbles: true }))
}
