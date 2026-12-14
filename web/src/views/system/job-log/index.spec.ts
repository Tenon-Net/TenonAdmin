import { afterEach, describe, expect, it, vi } from 'vitest'
import { createApp, defineComponent, h, nextTick, type App, type PropType, type VNodeChild } from 'vue'
import { createI18n } from 'vue-i18n'
import zhCN from '@/locales/zh-CN'
import { JobFireMode, JobRunStatus, type SysJobLog } from '@/types/api'
import JobLogPage from './index.vue'

const logPage = vi.hoisted(() => vi.fn())

function log(id: number, jobName: string, fireInstanceId = id, retryIndex = 0): SysJobLog {
  return {
    id, jobId: id, jobName, fireInstanceId, retryIndex,
    fireMode: JobFireMode.Manual, runStatus: JobRunStatus.Success,
    scheduledTime: '', startTime: '', endTime: '2026-10-01T00:00:00',
    elapsedMs: 1, nodeName: jobName, killRequested: false,
  }
}

const first = log(1, '任务甲')
const second = log(2, '任务乙')
const firstRetry = log(3, '甲的重试', 1, 1)
const secondRetry = log(4, '乙的重试', 2, 1)

vi.mock('@/api', () => ({
  ApiError: class ApiError extends Error {},
  jobApi: { logPage, page: vi.fn().mockResolvedValue({ items: [] }) },
}))
vi.mock('@/composables/useConfirm', () => ({ useConfirm: () => ({ confirm: vi.fn() }) }))
vi.mock('@/stores/auth', () => ({ useAuthStore: () => ({ hasPerm: () => false }) }))
vi.mock('vue-router', () => ({ useRoute: () => ({ path: '/system/job-log', query: {} }) }))
vi.mock('@/components/AppIcon.vue', () => ({ default: defineComponent(() => () => null) }))
vi.mock('@/components/FormContainer/index.vue', () => ({ default: defineComponent(() => () => null) }))
vi.mock('tenon-naive-pro-table', () => ({
  ProTable: defineComponent({
    props: { columns: { type: Array as PropType<Array<{ key: string; render?: (row: SysJobLog) => VNodeChild }>>, required: true } },
    setup(props, { expose }) {
      expose({ params: {} })
      return () => h('div', [first, second].map((row) =>
        h('section', { 'aria-label': row.jobName }, [props.columns.find((column) => column.key === 'op')?.render?.(row)]),
      ))
    },
  }),
}))
vi.mock('naive-ui', async (importOriginal) => ({
  ...await importOriginal<typeof import('naive-ui')>(),
  useMessage: () => ({ error: vi.fn(), success: vi.fn() }),
  NDrawer: defineComponent({
    props: { show: Boolean },
    emits: ['update:show'],
    setup(props, { emit, slots }) {
      return () => props.show
        ? h('section', { role: 'dialog' }, [
            h('button', { onClick: () => emit('update:show', false) }, '关闭'),
            slots.default?.(),
          ])
        : null
    },
  }),
  NDrawerContent: defineComponent((_, { slots }) => () => slots.default?.()),
  NDataTable: defineComponent({
    props: { data: Array as PropType<SysJobLog[]>, loading: Boolean },
    setup(props) {
      return () => h('ul', { 'aria-label': '尝试记录', 'aria-busy': String(props.loading) },
        props.data?.map((row) => h('li', row.nodeName)),
      )
    },
  }),
}))

let app: App | undefined
let host: HTMLDivElement | undefined

afterEach(() => {
  app?.unmount()
  host?.remove()
  logPage.mockReset()
})

async function openSecondWhileFirstPending() {
  const requestA = Promise.withResolvers<{ items: SysJobLog[] }>()
  const requestB = Promise.withResolvers<{ items: SysJobLog[] }>()
  logPage.mockReturnValueOnce(requestA.promise).mockReturnValueOnce(requestB.promise)
  host = document.createElement('div')
  document.body.append(host)
  app = createApp(JobLogPage)
  app.directive('auth', () => undefined)
  app.use(createI18n({ legacy: false, locale: 'zh-CN', messages: { 'zh-CN': zhCN } }))
  app.mount(host)

  host.querySelector<HTMLButtonElement>('[aria-label="任务甲"] button')!.click()
  await nextTick()
  host.querySelector<HTMLButtonElement>('[role="dialog"] button')!.click()
  await nextTick()
  expect(host.querySelector('[role="dialog"]')).toBeNull()
  host.querySelector<HTMLButtonElement>('[aria-label="任务乙"] button')!.click()
  await nextTick()

  expect(logPage.mock.calls).toEqual([
    [{ page: 1, pageSize: 100, fireInstanceId: first.fireInstanceId }],
    [{ page: 1, pageSize: 100, fireInstanceId: second.fireInstanceId }],
  ])
  const attempts = host.querySelector('[aria-label="尝试记录"]')!
  return { attempts, requestA, requestB }
}

describe('任务日志详情', () => {
  it('旧请求最后成功时，详情仍显示新任务的尝试', async () => {
    const { attempts, requestA, requestB } = await openSecondWhileFirstPending()
    requestB.resolve({ items: [secondRetry, second] })
    await requestB.promise
    await nextTick()
    requestA.resolve({ items: [firstRetry] })
    await requestA.promise
    await nextTick()

    expect([...attempts.children].map((item) => item.textContent)).toEqual(['任务乙', '乙的重试'])
    expect(attempts.getAttribute('aria-busy')).toBe('false')
  })

  it('旧请求失败时正在加载的新任务继续等待', async () => {
    const { attempts, requestA, requestB } = await openSecondWhileFirstPending()
    requestA.reject(new Error('旧请求失败'))
    await requestA.promise.catch(() => undefined)
    await nextTick()

    expect(attempts.textContent).toBe('')
    expect(attempts.getAttribute('aria-busy')).toBe('true')

    requestB.resolve({ items: [secondRetry] })
    await requestB.promise
    await nextTick()
    expect(attempts.textContent).toBe('乙的重试')
    expect(attempts.getAttribute('aria-busy')).toBe('false')
  })
})
