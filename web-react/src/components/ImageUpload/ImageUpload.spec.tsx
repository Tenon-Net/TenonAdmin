import { afterEach, describe, expect, it, vi } from 'vitest'
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { App as AntdApp } from 'antd'
import '@/locales'
import { fileApi } from '@/api'
import { CachedPageActiveProvider } from '@/layouts/CachedPageActive'
import { ImageUpload } from './ImageUpload'

vi.mock('@/components/AppIcon', () => ({ AppIcon: () => null }))
vi.mock('./ImageCropModal', () => ({
  ImageCropModal: ({ open, file, onConfirm }: { open: boolean; file: File | null; onConfirm: (f: File) => void }) =>
    open ? (
      <div data-testid="crop-modal">
        <button type="button" onClick={() => file && onConfirm(file)}>crop-confirm</button>
      </div>
    ) : null,
}))

afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
})

describe('ImageUpload', () => {
  it('单图裁剪模式：空 viewUrl 不清空原头像且 Avatar 始终保留兜底文本', async () => {
    const onChange = vi.fn()
    const uploadSpy = vi
      .spyOn(fileApi, 'upload')
      .mockResolvedValueOnce({ viewUrl: '' } as never)
      .mockResolvedValueOnce({
        id: 2,
        fileName: 'cropped.png',
        originalName: 'avatar.png',
        size: 200,
        viewUrl: '/api/v1/sys/file/2/view?sig=xyz',
      } as never)

    const { container } = render(
      <AntdApp>
        <ImageUpload value="/img/existing.png" onChange={onChange} shape="circle" crop placeholderText="Z" />
      </AntdApp>,
    )

    const input = container.querySelector('input[type="file"]') as HTMLInputElement
    expect(input.tabIndex).toBe(-1)
    expect(input.getAttribute('aria-hidden')).toBe('true')
    fireEvent.change(input, { target: { files: [new File(['png'], 'avatar.png', { type: 'image/png' })] } })
    expect(await screen.findByTestId('crop-modal')).toBeTruthy()
    fireEvent.click(screen.getByText('crop-confirm'))
    await waitFor(() => expect(uploadSpy).toHaveBeenCalledTimes(1))
    expect(onChange).not.toHaveBeenCalled()

    fireEvent.change(input, { target: { files: [new File(['png'], 'avatar2.png', { type: 'image/png' })] } })
    expect(await screen.findByTestId('crop-modal')).toBeTruthy()
    fireEvent.click(screen.getByText('crop-confirm'))
    await waitFor(() => expect(uploadSpy).toHaveBeenCalledTimes(2))
    expect(onChange).toHaveBeenCalledWith('/api/v1/sys/file/2/view?sig=xyz')
  })

  it('多图部分失败保留已成功项，切离 KeepAlive 页面自动关闭灯箱预览', async () => {
    let latest: string | string[] | null = ['/img/1.png']
    const customUpload = vi
      .fn<(_f: File) => Promise<string>>()
      .mockResolvedValueOnce('/img/2.png')
      .mockRejectedValueOnce(new Error('network fail'))

    const { container, rerender } = render(
      <CachedPageActiveProvider active>
        <AntdApp>
          <ImageUpload
            value={latest}
            onChange={(v) => {
              latest = v
            }}
            multiple
            maxCount={4}
            maxSizeMb={1}
            upload={customUpload}
          />
        </AntdApp>
      </CachedPageActiveProvider>,
    )

    const input = container.querySelector('input[type="file"]') as HTMLInputElement
    expect(input.tabIndex).toBe(-1)
    expect(input.getAttribute('aria-hidden')).toBe('true')
    fireEvent.change(input, {
      target: {
        files: [
          new File(['2'], '2.png', { type: 'image/png' }),
          new File(['3'], '3.png', { type: 'image/png' }),
        ],
      },
    })
    await waitFor(() => expect(screen.getByText('network fail')).toBeTruthy())
    expect(latest).toEqual(['/img/1.png', '/img/2.png'])

    rerender(
      <CachedPageActiveProvider active>
        <AntdApp>
          <ImageUpload
            value={latest}
            onChange={(v) => {
              latest = v
            }}
            multiple
            maxCount={4}
            maxSizeMb={1}
            upload={customUpload}
          />
        </AntdApp>
      </CachedPageActiveProvider>,
    )

    const removeListenerSpy = vi.spyOn(window, 'removeEventListener')
    const previews = container.querySelectorAll('button[aria-label="预览"]')
    fireEvent.click(previews[1] as HTMLButtonElement)
    await waitFor(() => expect(screen.getByText('预览 (2/2)')).toBeTruthy())

    rerender(
      <CachedPageActiveProvider active={false}>
        <AntdApp>
          <ImageUpload
            value={latest}
            onChange={(v) => {
              latest = v
            }}
            multiple
            maxCount={4}
            maxSizeMb={1}
            upload={customUpload}
          />
        </AntdApp>
      </CachedPageActiveProvider>,
    )
    // happy-dom 不触发 Antd Modal 退场 transitionend，这里直接验证 previewOpen 已置 false 并注销全局键盘监听
    await waitFor(() =>
      expect(removeListenerSpy).toHaveBeenCalledWith('keydown', expect.any(Function)),
    )
    fireEvent.keyDown(window, { key: 'ArrowLeft' })
    expect(screen.queryByText('预览 (1/2)')).toBeNull()
  })

  it('异步上传期间外部替换 value 后，旧上传结果不得覆写新值', async () => {
    let resolveUpload!: (url: string) => void
    const deferredUpload = vi.fn().mockReturnValue(
      new Promise<string>((resolve) => {
        resolveUpload = resolve
      }),
    )
    const onChange = vi.fn()

    const { container, rerender } = render(
      <CachedPageActiveProvider active>
        <AntdApp>
          <ImageUpload value="/img/a.png" onChange={onChange} upload={deferredUpload} />
        </AntdApp>
      </CachedPageActiveProvider>,
    )

    const input = container.querySelector('input[type="file"]') as HTMLInputElement
    fireEvent.change(input, { target: { files: [new File(['a'], 'a.png', { type: 'image/png' })] } })

    rerender(
      <CachedPageActiveProvider active>
        <AntdApp>
          <ImageUpload value="/img/b.png" onChange={onChange} upload={deferredUpload} />
        </AntdApp>
      </CachedPageActiveProvider>,
    )
    onChange.mockClear()

    resolveUpload('/img/stale-a.png')
    await waitFor(() => expect(container.querySelector('img')?.getAttribute('src')).toBe('/img/b.png'))
    expect(onChange).not.toHaveBeenCalled()
  })
})
