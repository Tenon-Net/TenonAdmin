import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createApp, defineComponent, h, nextTick, type App } from 'vue'

const messageError = vi.fn()
const messageSuccess = vi.fn()

vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (key: string) => key }) }))
vi.mock('@/components/AppIcon.vue', () => ({
  default: defineComponent({
    props: ['icon'],
    setup: (props) => () => h('i', { 'data-icon': props.icon }),
  }),
}))
vi.mock('naive-ui', () => ({
  NButton: defineComponent({
    props: ['ariaLabel', 'title'],
    setup: (props, { attrs, slots }) => () =>
      h('button', {
        type: 'button',
        'aria-label': (attrs['aria-label'] as string | undefined) ?? props.ariaLabel,
        title: props.title,
        onClick: attrs.onClick as ((e: MouseEvent) => void) | undefined,
      }, [slots.icon?.(), slots.default?.()]),
  }),
  useMessage: () => ({ error: messageError, success: messageSuccess }),
}))

import CopyText from './index.vue'

let app: App | undefined
const flush = async () => {
  await Promise.resolve()
  await nextTick()
}

function mount(props: Record<string, unknown>) {
  const host = document.createElement('div')
  document.body.append(host)
  app = createApp(defineComponent({ setup: () => () => h(CopyText, props) }))
  app.mount(host)
  return host
}

describe('CopyText', () => {
  beforeEach(() => {
    messageError.mockReset()
    messageSuccess.mockReset()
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

  it('空值只显示占位符且不渲染复制按钮', () => {
    const host = mount({ value: null, placeholder: '—' })
    expect(host.textContent).toBe('—')
    expect(host.querySelector('button')).toBeNull()
  })

  it('支持 copyValue 独立覆盖并在 1.5s 后恢复图标状态', async () => {
    vi.useFakeTimers()
    const onCopied = vi.fn()
    const host = mount({ value: 'alice', copyValue: 'alice@example.com', onCopied, showMessage: true })
    expect(host.textContent).toContain('alice')

    host.querySelector('button')!.click()
    await flush()

    expect(navigator.clipboard.writeText).toHaveBeenCalledWith('alice@example.com')
    expect(onCopied).toHaveBeenCalledWith('alice@example.com')
    expect(messageSuccess).toHaveBeenCalledWith('common.copied')
    expect(host.querySelector('i')!.getAttribute('data-icon')).toBe('ph:check')

    await vi.advanceTimersByTimeAsync(1500)
    await flush()
    expect(host.querySelector('i')!.getAttribute('data-icon')).toBe('ph:copy')
  })

  it('clipboard 与 execCommand 均失败时提示失败并触发 error 事件', async () => {
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: { writeText: vi.fn().mockRejectedValue(new Error('denied')) },
    })
    Object.defineProperty(document, 'execCommand', {
      configurable: true,
      value: vi.fn(() => false),
    })
    const onError = vi.fn()
    const host = mount({ value: 'secret', onError })

    host.querySelector('button')!.click()
    await flush()

    expect(onError).toHaveBeenCalledOnce()
    expect(messageError).toHaveBeenCalledWith('common.copyFailed')
  })
})
