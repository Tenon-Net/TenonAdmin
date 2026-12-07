import { afterEach, expect, it, vi } from 'vitest'
import { KeepAlive, createApp, defineComponent, h, nextTick, ref, type App } from 'vue'
import { fileApi } from '@/api'
import ImageUpload from './index.vue'

vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (key: string) => key }) }))
vi.mock('@/utils/error', () => ({ translateError: String }))
vi.mock('@/components/AppIcon.vue', () => ({ default: defineComponent({ render: () => null }) }))
vi.mock('./ImageCropModal.vue', () => ({
  default: defineComponent({
    props: ['show', 'file'],
    emits: ['confirm', 'cancel', 'update:show'],
    setup: (props, { emit }) => () =>
      props.show
        ? h('div', { 'data-testid': 'crop-modal' }, [
            h('button', { onClick: () => emit('confirm', props.file) }, 'crop-confirm'),
          ])
        : null,
  }),
}))

const mockError = vi.fn()
vi.mock('naive-ui', () => {
  const Box = defineComponent({ setup: (_, { slots }) => () => h('div', [slots.default?.(), slots.footer?.()]) })
  const Button = defineComponent({
    props: ['disabled', 'loading'],
    setup: (props, { slots, attrs }) => () =>
      h('button', { ...attrs, disabled: props.disabled || props.loading }, [slots.icon?.(), slots.default?.()]),
  })
  const Avatar = defineComponent({
    props: ['src'],
    setup: (props, { slots }) => () =>
      h('div', { 'data-avatar-src': props.src ?? '' }, [
        slots.default?.(),
        h('div', { 'data-testid': 'avatar-fallback' }, slots.fallback?.()),
      ]),
  })
  const Modal = defineComponent({
    props: ['show', 'title'],
    setup: (props, { slots }) => () =>
      props.show ? h('div', { 'data-testid': 'lightbox', 'data-title': props.title }, slots.default?.()) : null,
  })
  return {
    NAvatar: Avatar,
    NButton: Button,
    NModal: Modal,
    NSpin: Box,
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

function selectFiles(input: HTMLInputElement, files: File[]) {
  Object.defineProperty(input, 'files', { value: files, configurable: true })
  input.dispatchEvent(new Event('change'))
}

it('单图裁剪模式：选图后进入裁剪确认再上传，空 URL 不清空原头像且保留 #fallback', async () => {
  const model = ref<string | null>('/img/existing.png')
  const uploadSpy = vi
    .spyOn(fileApi, 'upload')
    .mockResolvedValueOnce({ viewUrl: '' } as never)
    .mockResolvedValueOnce({
      id: 1,
      fileName: 'cropped.png',
      originalName: 'avatar.png',
      size: 120,
      viewUrl: '/api/v1/sys/file/1/view?sig=abc',
    } as never)

  const Host = defineComponent({
    setup: () => () => h(ImageUpload, {
      value: model.value,
      'onUpdate:value': (v: string | string[] | null) => { model.value = v as string | null },
      shape: 'circle',
      crop: true,
      placeholderText: 'A',
    }),
  })
  const host = document.createElement('div')
  document.body.append(host)
  app = createApp(Host)
  app.mount(host)

  expect(host.querySelector('[data-testid="avatar-fallback"]')?.textContent).toContain('A')

  const input = host.querySelector('input[type="file"]') as HTMLInputElement
  expect(input.tabIndex).toBe(-1)
  expect(input.getAttribute('aria-hidden')).toBe('true')
  selectFiles(input, [new File(['png'], 'avatar.png', { type: 'image/png' })])
  await flush()
  ;(host.querySelector('[data-testid="crop-modal"] button') as HTMLButtonElement).click()
  await flush()
  // 空 viewUrl 不应清掉原有头像
  expect(model.value).toBe('/img/existing.png')

  selectFiles(input, [new File(['png'], 'avatar2.png', { type: 'image/png' })])
  await flush()
  ;(host.querySelector('[data-testid="crop-modal"] button') as HTMLButtonElement).click()
  await flush()

  expect(uploadSpy).toHaveBeenCalledTimes(2)
  expect(model.value).toBe('/api/v1/sys/file/1/view?sig=abc')
})

it('多图模式：部分上传失败保留已成功项，列表缩短时自动钳制灯箱索引', async () => {
  const model = ref<string[]>(['/img/1.png'])
  const customUpload = vi
    .fn<(_f: File) => Promise<string>>()
    .mockResolvedValueOnce('/img/2.png')
    .mockRejectedValueOnce(new Error('network fail'))

  const Host = defineComponent({
    setup: () => () => h(ImageUpload, {
      value: model.value,
      'onUpdate:value': (v: string | string[] | null) => { model.value = (v as string[]) ?? [] },
      multiple: true,
      maxCount: 4,
      maxSizeMb: 1,
      upload: customUpload,
    }),
  })
  const host = document.createElement('div')
  document.body.append(host)
  app = createApp(Host)
  app.mount(host)

  const input = host.querySelector('input[type="file"]') as HTMLInputElement
  selectFiles(input, [
    new File(['2'], '2.png', { type: 'image/png' }),
    new File(['3'], '3.png', { type: 'image/png' }),
  ])
  await flush()
  expect(mockError).toHaveBeenCalledWith('Error: network fail')
  // 第 1 张已成功入列，不因第 2 张失败而丢失
  expect(model.value).toEqual(['/img/1.png', '/img/2.png'])

  // 打开第 2 张灯箱预览，然后缩短列表，灯箱索引应被钳制到 1/1
  const previewBtns = Array.from(host.querySelectorAll('button[aria-label="imageUpload.preview"]'))
  ;(previewBtns[1] as HTMLButtonElement).click()
  await flush()
  expect(host.querySelector('[data-testid="lightbox"]')?.getAttribute('data-title')).toContain('(2/2)')

  model.value = ['/img/1.png']
  await flush()
  expect(host.querySelector('[data-testid="lightbox"] img')?.getAttribute('src')).toBe('/img/1.png')
})

it('KeepAlive 上传中切离标签页，上传落定后自动清空剩余裁剪队列并关闭弹窗', async () => {
  let resolveUpload!: (url: string) => void
  const deferredUpload = vi.fn().mockReturnValue(
    new Promise<string>((resolve) => {
      resolveUpload = resolve
    }),
  )
  const model = ref<string[]>([])
  const showPage = ref(true)

  const InnerPage = defineComponent({
    name: 'InnerUploadPage',
    setup: () => () => h(ImageUpload, {
      value: model.value,
      'onUpdate:value': (v: string | string[] | null) => { model.value = (v as string[]) ?? [] },
      multiple: true,
      crop: true,
      upload: deferredUpload,
    }),
  })

  const host = document.createElement('div')
  document.body.append(host)
  app = createApp(defineComponent({
    setup: () => () => h(KeepAlive, null, {
      default: () => (showPage.value ? h(InnerPage) : null),
    }),
  }))
  app.mount(host)

  const input = host.querySelector('input[type="file"]') as HTMLInputElement
  selectFiles(input, [
    new File(['1'], '1.png', { type: 'image/png' }),
    new File(['2'], '2.png', { type: 'image/png' }),
  ])
  await flush()
  expect(host.querySelector('[data-testid="crop-modal"]')).not.toBeNull()

  // 确认第 1 张开始上传，同时在上传未结束前切换 KeepAlive 标签页
  ;(host.querySelector('[data-testid="crop-modal"] button') as HTMLButtonElement).click()
  await flush()
  showPage.value = false
  await flush()

  // 上传结束后，由于页面已 deactivated，不应把第 2 张裁剪弹窗继续挂在页面上
  resolveUpload('/img/done-1.png')
  await flush()
  expect(document.body.querySelector('[data-testid="crop-modal"]')).toBeNull()
})

it('异步上传期间外部替换 value 后，旧上传结果不得覆写新值', async () => {
  let resolveUpload!: (url: string) => void
  const deferredUpload = vi.fn().mockReturnValue(
    new Promise<string>((resolve) => {
      resolveUpload = resolve
    }),
  )
  const model = ref<string | null>('/img/a.png')
  const onUpdate = vi.fn((v: string | string[] | null) => {
    model.value = v as string | null
  })

  const host = document.createElement('div')
  document.body.append(host)
  app = createApp(defineComponent({
    setup: () => () => h(ImageUpload, {
      value: model.value,
      'onUpdate:value': onUpdate,
      upload: deferredUpload,
    }),
  }))
  app.mount(host)

  const input = host.querySelector('input[type="file"]') as HTMLInputElement
  selectFiles(input, [new File(['a'], 'a.png', { type: 'image/png' })])
  await flush()

  model.value = '/img/b.png'
  await flush()
  onUpdate.mockClear()

  resolveUpload('/img/stale-a.png')
  await flush()

  expect(model.value).toBe('/img/b.png')
  expect(onUpdate).not.toHaveBeenCalled()
})
