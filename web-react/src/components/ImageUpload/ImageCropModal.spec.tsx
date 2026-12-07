import { afterEach, describe, expect, it, vi } from 'vitest'
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { App as AntdApp } from 'antd'
import '@/locales'
import { ImageCropModal } from './ImageCropModal'
import * as model from './imageUploadModel'

vi.mock('@/components/AppIcon', () => ({ AppIcon: () => null }))

afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
})

describe('ImageCropModal', () => {
  it('非正方形原图水平平移后旋转 90 度：按新 baseScale 钳制偏移、支持键盘微调与原生 wheel 防滚动', async () => {
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:mock-crop')
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => {})
    const cropped = new File(['ok'], 'rect-crop.png', { type: 'image/png' })
    const cropSpy = vi.spyOn(model, 'cropImageToFile').mockResolvedValue(cropped)
    const onConfirm = vi.fn()

    render(
      <AntdApp>
        <ImageCropModal
          open
          file={new File(['raw'], 'rect.png', { type: 'image/png' })}
          aspectRatio={1}
          onConfirm={onConfirm}
          onCancel={() => {}}
        />
      </AntdApp>,
    )

    const img = document.querySelector('.tenon-crop__source') as HTMLImageElement
    Object.defineProperty(img, 'naturalWidth', { value: 400, configurable: true })
    Object.defineProperty(img, 'naturalHeight', { value: 200, configurable: true })
    fireEvent.load(img)

    const stage = screen.getByRole('application')
    // Ant Design Slider 手柄应关联“缩放”标签，具备可访问名称
    expect(screen.getByRole('slider', { name: '缩放' })).toBeTruthy()
    // 0 度时横向多余像素很多，多次右移使 offsetX > 0；随后旋转 90 度时，等效宽高变成 200x400，横向余量应收缩回 0
    for (let i = 0; i < 6; i++) {
      fireEvent.keyDown(stage, { key: 'ArrowRight' })
    }

    const wheelEvent = new WheelEvent('wheel', { deltaY: -100, cancelable: true })
    stage.dispatchEvent(wheelEvent)
    expect(wheelEvent.defaultPrevented).toBe(true)

    fireEvent.click(screen.getByRole('button', { name: '向右旋转' }))
    fireEvent.click(screen.getByRole('button', { name: /确认裁剪/ }))

    await waitFor(() => expect(cropSpy).toHaveBeenCalledTimes(1))
    const callParams = cropSpy.mock.calls[0][1]
    expect(callParams.rotation).toBe(90)
    // zoom=1.1, frame≈272 => 90度后横向渲染宽仅 272 * 1.1 = 299.2, maxX ≈ 13.6，旧逻辑会误放行到 ~60px
    expect(Math.abs(callParams.offsetX)).toBeLessThanOrEqual(20)
    expect(onConfirm).toHaveBeenCalledWith(cropped)
  })

  it('裁剪弹窗打开期间窗口缩窄会立即重新钳制平移偏移', async () => {
    const prevWidth = window.innerWidth
    Object.defineProperty(window, 'innerWidth', { value: 1280, configurable: true, writable: true })
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:mock-crop')
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => {})
    const cropped = new File(['ok'], 'resize-crop.png', { type: 'image/png' })
    const cropSpy = vi.spyOn(model, 'cropImageToFile').mockResolvedValue(cropped)

    try {
      render(
        <AntdApp>
          <ImageCropModal
            open
            file={new File(['raw'], 'wide.png', { type: 'image/png' })}
            aspectRatio={1}
            onConfirm={vi.fn()}
            onCancel={() => {}}
          />
        </AntdApp>,
      )

      const img = document.querySelector('.tenon-crop__source') as HTMLImageElement
      Object.defineProperty(img, 'naturalWidth', { value: 400, configurable: true })
      Object.defineProperty(img, 'naturalHeight', { value: 200, configurable: true })
      fireEvent.load(img)

      const stage = screen.getByRole('application')
      // 宽屏 stageSize=320 / frame=272，maxX=136；右移 10 次至 +100
      for (let i = 0; i < 10; i++) {
        fireEvent.keyDown(stage, { key: 'ArrowRight' })
      }

      // 缩窄视口至 288 -> stageSize=200 / frame=152，新 maxX=76
      Object.defineProperty(window, 'innerWidth', { value: 288, configurable: true, writable: true })
      fireEvent(window, new Event('resize'))

      fireEvent.click(screen.getByRole('button', { name: /确认裁剪/ }))
      await waitFor(() => expect(cropSpy).toHaveBeenCalledTimes(1))
      expect(Math.abs(cropSpy.mock.calls[0][1].offsetX)).toBeLessThanOrEqual(76)
    } finally {
      Object.defineProperty(window, 'innerWidth', { value: prevWidth, configurable: true, writable: true })
    }
  })

  it('onConfirm 上传失败时不误报图片裁剪失败并恢复确认按钮状态', async () => {
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:mock-crop')
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => {})
    const cropped = new File(['ok'], 'crop-ok.png', { type: 'image/png' })
    vi.spyOn(model, 'cropImageToFile').mockResolvedValue(cropped)
    const onConfirm = vi.fn().mockRejectedValue(new Error('upload down'))

    render(
      <AntdApp>
        <ImageCropModal
          open
          file={new File(['raw'], 'ok.png', { type: 'image/png' })}
          aspectRatio={1}
          onConfirm={onConfirm}
          onCancel={() => {}}
        />
      </AntdApp>,
    )

    const img = document.querySelector('.tenon-crop__source') as HTMLImageElement
    Object.defineProperty(img, 'naturalWidth', { value: 200, configurable: true })
    Object.defineProperty(img, 'naturalHeight', { value: 200, configurable: true })
    fireEvent.load(img)

    const confirmBtn = screen.getByRole('button', { name: /确认裁剪/ })
    fireEvent.click(confirmBtn)

    await waitFor(() => expect(onConfirm).toHaveBeenCalledWith(cropped))
    await waitFor(() => expect((confirmBtn as HTMLButtonElement).disabled).toBe(false))
    expect(screen.queryByText('图片裁剪失败')).toBeNull()
  })
})
