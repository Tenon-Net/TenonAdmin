import { afterEach, expect, it, vi } from 'vitest'
import { createApp, defineComponent, h, nextTick, ref, type App } from 'vue'
import { fileApi } from '@/api'
import RichTextEditor from './index.vue'
import RichTextView from './RichTextView.vue'

vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (key: string) => key }) }))
vi.mock('@/utils/error', () => ({ translateError: String }))
vi.mock('@/components/AppIcon.vue', () => ({ default: defineComponent({ render: () => null }) }))

const mockError = vi.fn()
vi.mock('naive-ui', () => {
  const Box = defineComponent({ setup: (_, { slots }) => () => h('div', [slots.trigger?.(), slots.default?.()]) })
  const Button = defineComponent({
    props: ['disabled', 'loading'],
    setup: (props, { slots, attrs }) => () =>
      h('button', { ...attrs, disabled: props.disabled || props.loading }, [slots.icon?.(), slots.default?.()]),
  })
  const Input = defineComponent({
    props: ['value', 'placeholder'],
    emits: ['update:value'],
    setup: (props, { emit, attrs }) => () =>
      h('input', {
        ...attrs,
        value: props.value,
        placeholder: props.placeholder,
        onInput: (e: Event) => emit('update:value', (e.target as HTMLInputElement).value),
      }),
  })
  const Popover = defineComponent({
    props: ['show'],
    emits: ['update:show'],
    setup: (_, { slots }) => () => h('div', { 'data-testid': 'link-popover' }, [slots.trigger?.(), slots.default?.()]),
  })
  const Tooltip = defineComponent({
    setup: (_, { slots }) => () => h('span', [slots.trigger?.()]),
  })
  return {
    NButton: Button,
    NInput: Input,
    NPopover: Popover,
    NSpin: Box,
    NTooltip: Tooltip,
    useMessage: () => ({ success: vi.fn(), error: mockError, warning: vi.fn() }),
  }
})

let app: App | undefined
const flush = async () => {
  await Promise.resolve()
  await nextTick()
  await Promise.resolve()
  await nextTick()
}

afterEach(() => {
  app?.unmount()
  document.body.replaceChildren()
  mockError.mockReset()
  vi.restoreAllMocks()
})

it('挂载 TipTap、切换只读不误触发更新、支持空选区插入可见链接及工具栏上传签名直链图片', async () => {
  const model = ref('<p>初始段落</p>')
  const disabled = ref(false)
  const updateCount = vi.fn()
  const uploadSpy = vi.spyOn(fileApi, 'upload').mockResolvedValue({
    id: 9,
    fileName: 'pic.png',
    originalName: 'pic.png',
    size: 512,
    viewUrl: '/api/v1/sys/file/9/view?sig=ok',
  } as never)

  const Host = defineComponent({
    setup: () => () => h(RichTextEditor, {
      value: model.value,
      disabled: disabled.value,
      'onUpdate:value': (v: string | null) => {
        updateCount()
        model.value = v ?? ''
      },
      maxLength: 500,
    }),
  })
  const host = document.createElement('div')
  document.body.append(host)
  app = createApp(Host)
  app.mount(host)
  await flush()

  expect(host.querySelector('.tiptap')?.textContent).toContain('初始段落')
  expect(updateCount).not.toHaveBeenCalled()

  // 切换 disabled 不应误触发 update:value
  disabled.value = true
  await flush()
  disabled.value = false
  await flush()
  expect(updateCount).not.toHaveBeenCalled()

  // 外部 value 更新
  model.value = '<p>更新后内容</p>'
  await flush()
  expect(host.querySelector('.tiptap')?.textContent).toContain('更新后内容')

  // 空选区插入安全链接应插入可见链接文字
  const linkInput = host.querySelector('[data-testid="link-popover"] input') as HTMLInputElement
  linkInput.value = 'https://tenon.dev'
  linkInput.dispatchEvent(new Event('input'))
  await flush()
  const confirmBtn = Array.from(host.querySelectorAll('[data-testid="link-popover"] button'))
    .find((b) => b.textContent?.includes('common.confirm')) as HTMLButtonElement
  confirmBtn.click()
  await flush()
  expect(model.value).toContain('https://tenon.dev')

  // 工具栏上传图片
  const input = host.querySelector('input[type="file"]') as HTMLInputElement
  expect(input.tabIndex).toBe(-1)
  expect(input.getAttribute('aria-hidden')).toBe('true')
  const imgFile = new File(['png'], 'pic.png', { type: 'image/png' })
  Object.defineProperty(input, 'files', { value: [imgFile], configurable: true })
  input.dispatchEvent(new Event('change'))
  await flush()

  expect(uploadSpy).toHaveBeenCalledWith(imgFile)
  expect(model.value).toContain('/api/v1/sys/file/9/view?sig=ok')
})

it('非安全链接被拦截，RichTextView 仅输出消毒后 HTML', async () => {
  const host = document.createElement('div')
  document.body.append(host)
  app = createApp(defineComponent({
    setup: () => () => h('div', [
      h(RichTextEditor, { value: '<p>正文</p>' }),
      h(RichTextView, { value: '<p>安全文本</p><script>window.__xss=1</script><a href="javascript:alert(1)">x</a>' }),
    ]),
  }))
  app.mount(host)
  await flush()

  const linkInput = host.querySelector('[data-testid="link-popover"] input') as HTMLInputElement
  linkInput.value = 'javascript:alert(1)'
  linkInput.dispatchEvent(new Event('input'))
  await flush()

  const confirmBtn = Array.from(host.querySelectorAll('[data-testid="link-popover"] button'))
    .find((b) => b.textContent?.includes('common.confirm')) as HTMLButtonElement
  confirmBtn.click()
  await flush()
  expect(mockError).toHaveBeenCalledWith('richText.linkInvalid')

  const prose = host.querySelector('.tenon-rte-prose')!
  expect(prose.innerHTML).toContain('安全文本')
  expect(prose.innerHTML).not.toContain('<script')
  expect(prose.innerHTML).not.toContain('javascript:')
})

it('异步上传图片期间切为 disabled，完成后不应插入图片或触发 update:value', async () => {
  let resolveUpload!: (res: never) => void
  vi.spyOn(fileApi, 'upload').mockReturnValue(
    new Promise((resolve) => {
      resolveUpload = resolve as (res: never) => void
    }) as never,
  )

  const disabled = ref(false)
  const onUpdate = vi.fn()
  const host = document.createElement('div')
  document.body.append(host)
  app = createApp(defineComponent({
    setup: () => () => h(RichTextEditor, {
      value: '<p>锁定前</p>',
      disabled: disabled.value,
      'onUpdate:value': onUpdate,
    }),
  }))
  app.mount(host)
  await flush()

  const input = host.querySelector('input[type="file"]') as HTMLInputElement
  const imgFile = new File(['png'], 'late.png', { type: 'image/png' })
  Object.defineProperty(input, 'files', { value: [imgFile], configurable: true })
  input.dispatchEvent(new Event('change'))
  await flush()

  disabled.value = true
  await flush()

  resolveUpload({ viewUrl: '/api/v1/sys/file/77/view?sig=late' } as never)
  await flush()

  expect(host.querySelector('.tiptap img')).toBeNull()
  expect(onUpdate).not.toHaveBeenCalled()
})

it('非 1 起始有序列表在编辑器与 RichTextView 往返序列化时保留 start 编号', async () => {
  const model = ref('<ol start="3"><li><p>第三项</p></li></ol>')
  const host = document.createElement('div')
  document.body.append(host)
  app = createApp(defineComponent({
    setup: () => () => h('div', [
      h(RichTextEditor, {
        value: model.value,
        'onUpdate:value': (v: string | null) => { model.value = v ?? '' },
      }),
      h(RichTextView, { value: model.value }),
    ]),
  }))
  app.mount(host)
  await flush()

  expect(host.querySelector('.tiptap ol')?.getAttribute('start')).toBe('3')
  expect(host.querySelector('.tenon-rte-prose ol')?.getAttribute('start')).toBe('3')

  const linkInput = host.querySelector('[data-testid="link-popover"] input') as HTMLInputElement
  linkInput.value = 'https://tenon.dev'
  linkInput.dispatchEvent(new Event('input'))
  await flush()
  const confirmBtn = Array.from(host.querySelectorAll('[data-testid="link-popover"] button'))
    .find((b) => b.textContent?.includes('common.confirm')) as HTMLButtonElement
  confirmBtn.click()
  await flush()

  expect(model.value).toContain('<ol start="3">')
  expect(host.querySelector('.tenon-rte-prose ol')?.getAttribute('start')).toBe('3')
})

it('支持超限外部受控值回填与运行期动态修改 maxLength 实时生效', async () => {
  const model = ref('<p>initial over limit</p>')
  const maxLength = ref<number | undefined>(5)
  const onUpdate = vi.fn((v: string | null) => {
    model.value = v ?? ''
  })

  const host = document.createElement('div')
  document.body.append(host)
  app = createApp(defineComponent({
    setup: () => () => h(RichTextEditor, {
      value: model.value,
      maxLength: maxLength.value,
      'onUpdate:value': onUpdate,
    }),
  }))
  app.mount(host)
  await flush()

  // 初始超限内容完整保留，不自动截断
  expect(host.querySelector('.tiptap')?.textContent).toBe('initial over limit')

  // 外部受控值从短内容切为超限内容时正常回填，不遗留旧内容
  model.value = '<p>old</p>'
  await flush()
  expect(host.querySelector('.tiptap')?.textContent).toBe('old')

  model.value = '<p>existing longer content</p>'
  await flush()
  expect(host.querySelector('.tiptap')?.textContent).toBe('existing longer content')
  expect(onUpdate).not.toHaveBeenCalled()

  // 回到短内容后，当前 limit=5 会拦截超长插入
  model.value = '<p>a</p>'
  await flush()
  const triggerInsertLink = async (url: string) => {
    const linkInput = host.querySelector('[data-testid="link-popover"] input') as HTMLInputElement
    linkInput.value = url
    linkInput.dispatchEvent(new Event('input'))
    await flush()
    const confirmBtn = Array.from(host.querySelectorAll('[data-testid="link-popover"] button'))
      .find((b) => b.textContent?.includes('common.confirm')) as HTMLButtonElement
    confirmBtn.click()
    await flush()
  }

  await triggerInsertLink('https://tenon.dev')
  expect(host.querySelector('.tiptap')?.textContent).toBe('a')

  // 调大 maxLength 到 30 后立即允许插入
  maxLength.value = 30
  await flush()
  await triggerInsertLink('https://tenon.dev')
  expect(host.querySelector('.tiptap')?.textContent).toContain('https://tenon.dev')

  // 从无链接的 6 字符内容将 maxLength 调小到 5：既有内容保留，但继续插入被阻止
  model.value = '<p>123456</p>'
  await flush()
  maxLength.value = 5
  await flush()
  await triggerInsertLink('https://x.co')
  expect(host.querySelector('.tiptap')?.textContent).toBe('123456')

  // 移除 maxLength 限制后恢复可继续插入
  maxLength.value = undefined
  await flush()
  await triggerInsertLink('https://x.co')
  expect(host.querySelector('.tiptap')?.textContent).toContain('https://x.co')
})

it('外部受控值替换后重置撤销历史，按 Undo 不会恢复旧记录内容', async () => {
  const model = ref('<p>记录A</p>')
  const onUpdate = vi.fn((v: string | null) => {
    model.value = v ?? ''
  })

  const host = document.createElement('div')
  document.body.append(host)
  app = createApp(defineComponent({
    setup: () => () => h(RichTextEditor, {
      value: model.value,
      'onUpdate:value': onUpdate,
    }),
  }))
  app.mount(host)
  await flush()

  const insertLink = async (url: string) => {
    const linkInput = host.querySelector('[data-testid="link-popover"] input') as HTMLInputElement
    linkInput.value = url
    linkInput.dispatchEvent(new Event('input'))
    await flush()
    const confirmBtn = Array.from(host.querySelectorAll('[data-testid="link-popover"] button'))
      .find((b) => b.textContent?.includes('common.confirm')) as HTMLButtonElement
    confirmBtn.click()
    await flush()
  }

  const undoBtn = () => host.querySelector('button[aria-label="richText.undo"]') as HTMLButtonElement

  expect(undoBtn().disabled).toBe(true)
  await insertLink('https://record-a.dev')
  expect(undoBtn().disabled).toBe(false)

  // 切换到记录 B，重置撤销栈且不能回退到记录 A
  model.value = '<p>记录B</p>'
  await flush()
  onUpdate.mockClear()

  expect(host.querySelector('.tiptap')?.textContent).toBe('记录B')
  expect(undoBtn().disabled).toBe(true)
  undoBtn().click()
  await flush()
  expect(host.querySelector('.tiptap')?.textContent).toBe('记录B')
  expect(onUpdate).not.toHaveBeenCalled()

  // 在记录 B 上继续编辑并撤销，仅撤销本次编辑回记录 B
  await insertLink('https://record-b.dev')
  expect(host.querySelector('.tiptap')?.textContent).toContain('https://record-b.dev')
  expect(undoBtn().disabled).toBe(false)
  undoBtn().click()
  await flush()
  expect(host.querySelector('.tiptap')?.textContent).toBe('记录B')
  expect(undoBtn().disabled).toBe(true)
})

it('异步上传图片期间外部内容替换后，旧请求完成不应写入新内容或触发事件', async () => {
  let resolveUpload!: (res: never) => void
  vi.spyOn(fileApi, 'upload').mockReturnValue(
    new Promise((resolve) => {
      resolveUpload = resolve as (res: never) => void
    }) as never,
  )

  const model = ref('<p>记录A</p>')
  const onUpdate = vi.fn((v: string | null) => {
    model.value = v ?? ''
  })
  const onImageUploaded = vi.fn()

  const host = document.createElement('div')
  document.body.append(host)
  app = createApp(defineComponent({
    setup: () => () => h(RichTextEditor, {
      value: model.value,
      'onUpdate:value': onUpdate,
      onImageUploaded,
    }),
  }))
  app.mount(host)
  await flush()

  const input = host.querySelector('input[type="file"]') as HTMLInputElement
  const imgFile = new File(['png'], 'stale.png', { type: 'image/png' })
  Object.defineProperty(input, 'files', { value: [imgFile], configurable: true })
  input.dispatchEvent(new Event('change'))
  await flush()

  // 上传在途时外部切换为记录 B
  model.value = '<p>记录B</p>'
  await flush()
  onUpdate.mockClear()

  resolveUpload({ id: 88, viewUrl: '/api/v1/sys/file/88/view?sig=stale' } as never)
  await flush()

  expect(host.querySelector('.tiptap img')).toBeNull()
  expect(host.querySelector('.tiptap')?.textContent).toBe('记录B')
  expect(onUpdate).not.toHaveBeenCalled()
  expect(onImageUploaded).not.toHaveBeenCalled()
})
