import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createApp, defineComponent, h, nextTick, ref, type App } from 'vue'

const messageError = vi.fn()

vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (key: string) => key }) }))
vi.mock('@/utils/error', () => ({ translateError: (e: unknown) => (e instanceof Error ? e.message : String(e)) }))
vi.mock('@/components/AppIcon.vue', () => ({
  default: defineComponent({
    props: ['icon'],
    setup: (props) => () => h('i', { 'data-icon': props.icon }),
  }),
}))
vi.mock('naive-ui', () => ({
  NButton: defineComponent({
    props: ['loading', 'ariaLabel', 'title'],
    setup: (props, { attrs, slots }) => () =>
      h('button', {
        type: 'button',
        'data-loading': String(Boolean(props.loading)),
        'aria-label': (attrs['aria-label'] as string | undefined) ?? props.ariaLabel,
        title: props.title,
        onClick: attrs.onClick as ((e: MouseEvent) => void) | undefined,
      }, [slots.icon?.(), slots.default?.()]),
  }),
  useMessage: () => ({ error: messageError, success: vi.fn() }),
}))

import SensitiveText from './index.vue'

let app: App | undefined
const flush = async () => {
  await Promise.resolve()
  await Promise.resolve()
  await nextTick()
}

function mount(props: Record<string, unknown>) {
  const host = document.createElement('div')
  document.body.append(host)
  app = createApp(defineComponent({ setup: () => () => h(SensitiveText, props) }))
  app.mount(host)
  return host
}

describe('SensitiveText', () => {
  beforeEach(() => {
    messageError.mockReset()
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: { writeText: vi.fn().mockResolvedValue(undefined) },
    })
  })

  afterEach(() => {
    app?.unmount()
    app = undefined
    document.body.replaceChildren()
    vi.useRealTimers()
  })

  it('空值仅渲染占位符，无揭敏按钮', () => {
    const host = mount({ value: null })
    expect(host.textContent).toBe('—')
    expect(host.querySelector('button')).toBeNull()
  })

  it('canReveal=false 时只显示脱敏值且绝不提供复制或揭敏按钮', () => {
    const host = mount({
      value: '138****8000',
      canReveal: false,
      reveal: vi.fn().mockResolvedValue('13800138000'),
    })
    expect(host.textContent).toContain('138****8000')
    expect(host.querySelectorAll('button')).toHaveLength(0)
  })

  it('异步 reveal 揭敏成功后展示明文与复制按钮，并支持手动收起与自动隐藏', async () => {
    vi.useFakeTimers()
    const reveal = vi.fn().mockResolvedValue('13800138000')
    const host = mount({ value: '138****8000', reveal, autoHideMs: 5000 })

    // 初始仅存在揭敏按钮，无复制按钮
    expect(host.querySelectorAll('button')).toHaveLength(1)
    host.querySelector('button[aria-label="common.reveal"]')!.dispatchEvent(new MouseEvent('click', { bubbles: true }))
    await flush()

    expect(reveal).toHaveBeenCalledOnce()
    expect(host.textContent).toContain('13800138000')
    expect(host.querySelector('button[aria-label="common.copy"]')).not.toBeNull()
    expect(host.querySelector('button[aria-label="common.hide"]')).not.toBeNull()

    // 到达 autoHideMs 自动恢复脱敏并隐藏复制按钮
    await vi.advanceTimersByTimeAsync(5000)
    await flush()
    expect(host.textContent).toContain('138****8000')
    expect(host.querySelector('button[aria-label="common.copy"]')).toBeNull()

    // 再次揭敏并手动收起
    host.querySelector('button[aria-label="common.reveal"]')!.dispatchEvent(new MouseEvent('click', { bubbles: true }))
    await flush()
    expect(host.textContent).toContain('13800138000')
    host.querySelector('button[aria-label="common.hide"]')!.dispatchEvent(new MouseEvent('click', { bubbles: true }))
    await flush()
    expect(host.textContent).toContain('138****8000')
  })

  it('异步 reveal 失败时弹错提示并保持脱敏', async () => {
    const reveal = vi.fn().mockRejectedValue(new Error('权限不足'))
    const host = mount({ value: '138****8000', reveal })

    host.querySelector('button[aria-label="common.reveal"]')!.dispatchEvent(new MouseEvent('click', { bubbles: true }))
    await flush()

    expect(messageError).toHaveBeenCalledWith('权限不足')
    expect(host.textContent).toContain('138****8000')
    expect(host.querySelector('button[aria-label="common.copy"]')).toBeNull()
  })

  it('表格行切换使旧的在途揭敏响应失效，避免串行覆盖', async () => {
    let resolveSlow!: (v: string) => void
    const reveal = vi.fn(() => new Promise<string>((resolve) => { resolveSlow = resolve }))
    const val = ref('138****8000')
    const host = document.createElement('div')
    document.body.append(host)
    app = createApp(defineComponent({ setup: () => () => h(SensitiveText, { value: val.value, reveal }) }))
    app.mount(host)

    host.querySelector('button[aria-label="common.reveal"]')!.dispatchEvent(new MouseEvent('click', { bubbles: true }))
    val.value = '139****9999'
    await flush()

    resolveSlow('13800138000')
    await flush()

    expect(host.textContent).toContain('139****9999')
    expect(host.textContent).not.toContain('13800138000')
  })

  it('支持仅传 maskKind 的本地脱敏与明文切换', async () => {
    const host = mount({ value: 'alice@example.com', maskKind: 'email', autoHideMs: 0 })
    expect(host.textContent).toContain('al***@example.com')

    host.querySelector('button[aria-label="common.reveal"]')!.dispatchEvent(new MouseEvent('click', { bubbles: true }))
    await flush()
    expect(host.textContent).toContain('alice@example.com')
  })
})
