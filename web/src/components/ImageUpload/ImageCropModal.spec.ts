import { afterEach, expect, it, vi } from 'vitest'
import { createApp, defineComponent, h, nextTick, type App } from 'vue'
import ImageCropModal from './ImageCropModal.vue'
import * as model from './imageUploadModel'

vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (key: string) => key }) }))
vi.mock('@/components/AppIcon.vue', () => ({ default: defineComponent({ render: () => null }) }))
vi.mock('naive-ui', () => {
  const Modal = defineComponent({
    props: ['show', 'title'],
    setup: (props, { slots }) => () =>
      props.show ? h('div', { 'data-testid': 'crop-modal' }, [slots.default?.(), slots.footer?.()]) : null,
  })
  const Button = defineComponent({
    props: ['disabled', 'loading'],
    setup: (props, { slots, attrs }) => () =>
      h('button', { ...attrs, disabled: props.disabled || props.loading }, [slots.icon?.(), slots.default?.()]),
  })
  const Slider = defineComponent({
    props: ['value', 'disabled'],
    emits: ['update:value'],
    setup: (props, { emit, attrs }) => () =>
      h('input', {
        ...attrs,
        type: 'range',
        value: props.value,
        disabled: props.disabled,
        onInput: (e: Event) => emit('update:value', Number((e.target as HTMLInputElement).value)),
      }),
  })
  const Box = defineComponent({ setup: (_, { slots }) => () => h('div', slots.default?.()) })
  return {
    NModal: Modal,
    NButton: Button,
    NSlider: Slider,
    NSpace: Box,
    useMessage: () => ({ error: vi.fn(), success: vi.fn(), warning: vi.fn() }),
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
  vi.restoreAllMocks()
})

it('挂载真实 ImageCropModal：支持旋转、键盘方向键平移与确认导出 File', async () => {
  vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:mock-url')
  vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => {})
  const croppedResult = new File(['out'], 'avatar-crop.png', { type: 'image/png' })
  const cropSpy = vi.spyOn(model, 'cropImageToFile').mockResolvedValue(croppedResult)
  const onConfirm = vi.fn()

  const host = document.createElement('div')
  document.body.append(host)
  app = createApp(defineComponent({
    setup: () => () =>
      h(ImageCropModal, {
        show: true,
        file: new File(['raw'], 'avatar.png', { type: 'image/png' }),
        aspectRatio: 1,
        onConfirm,
      }),
  }))
  app.mount(host)
  await flush()

  const img = host.querySelector('.crop-source') as HTMLImageElement
  Object.defineProperty(img, 'naturalWidth', { value: 400, configurable: true })
  Object.defineProperty(img, 'naturalHeight', { value: 200, configurable: true })
  img.dispatchEvent(new Event('load'))
  await flush()

  const stage = host.querySelector('.crop-stage') as HTMLElement
  stage.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowRight', bubbles: true }))
  await flush()

  ;(host.querySelector('button[aria-label="imageUpload.rotateRight"]') as HTMLButtonElement).click()
  await flush()

  const confirmBtn = Array.from(host.querySelectorAll('button')).find((b) =>
    b.textContent?.includes('imageUpload.confirmCrop'),
  ) as HTMLButtonElement
  confirmBtn.click()
  await flush()

  expect(cropSpy).toHaveBeenCalledWith(
    img,
    expect.objectContaining({
      rotation: 90,
      offsetY: 0,
    }),
  )
  expect(onConfirm).toHaveBeenCalledWith(croppedResult)
})

it('裁剪弹窗打开期间窗口缩窄会立即重新钳制平移偏移', async () => {
  const prevWidth = window.innerWidth
  Object.defineProperty(window, 'innerWidth', { value: 1280, configurable: true, writable: true })
  vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:mock-url')
  vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => {})
  const croppedResult = new File(['out'], 'resize-crop.png', { type: 'image/png' })
  const cropSpy = vi.spyOn(model, 'cropImageToFile').mockResolvedValue(croppedResult)

  try {
    const host = document.createElement('div')
    document.body.append(host)
    app = createApp(defineComponent({
      setup: () => () =>
        h(ImageCropModal, {
          show: true,
          file: new File(['raw'], 'wide.png', { type: 'image/png' }),
          aspectRatio: 1,
          onConfirm: vi.fn(),
        }),
    }))
    app.mount(host)
    await flush()

    const img = host.querySelector('.crop-source') as HTMLImageElement
    Object.defineProperty(img, 'naturalWidth', { value: 400, configurable: true })
    Object.defineProperty(img, 'naturalHeight', { value: 200, configurable: true })
    img.dispatchEvent(new Event('load'))
    await flush()

    const stage = host.querySelector('.crop-stage') as HTMLElement
    // 宽屏 stageSize=320 / frame=272，maxX=136；右移 10 次至 +100
    for (let i = 0; i < 10; i++) {
      stage.dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowRight', bubbles: true }))
    }
    await flush()

    // 缩窄视口至 288 -> stageSize=200 / frame=152，新 maxX=76
    Object.defineProperty(window, 'innerWidth', { value: 288, configurable: true, writable: true })
    window.dispatchEvent(new Event('resize'))
    await flush()

    const confirmBtn = Array.from(host.querySelectorAll('button')).find((b) =>
      b.textContent?.includes('imageUpload.confirmCrop'),
    ) as HTMLButtonElement
    confirmBtn.click()
    await flush()

    expect(cropSpy).toHaveBeenCalledTimes(1)
    expect(Math.abs(cropSpy.mock.calls[0][1].offsetX)).toBeLessThanOrEqual(76)
  } finally {
    Object.defineProperty(window, 'innerWidth', { value: prevWidth, configurable: true, writable: true })
  }
})
