import { afterEach, describe, expect, it, vi } from 'vitest'
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { App as AntdApp } from 'antd'
import '@/locales'
import { fileApi } from '@/api'
import { CachedPageActiveProvider } from '@/layouts/CachedPageActive'
import { RichTextEditor } from './RichTextEditor'
import { RichTextView } from './RichTextView'

vi.mock('@/components/AppIcon', () => ({ AppIcon: () => null }))

afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
})

describe('RichTextEditor / RichTextView', () => {
  it('挂载 TipTap、切换只读不误触发 onChange、支持空选区插入可见链接与上传签名直链图片', async () => {
    const onChange = vi.fn()
    const uploadSpy = vi.spyOn(fileApi, 'upload').mockResolvedValue({
      id: 9,
      fileName: 'pic.png',
      originalName: 'pic.png',
      size: 512,
      viewUrl: '/api/v1/sys/file/9/view?sig=ok',
    } as never)

    const { container, rerender } = render(
      <CachedPageActiveProvider active>
        <AntdApp>
          <RichTextEditor value="<p>初始段落</p>" onChange={onChange} maxLength={500} />
        </AntdApp>
      </CachedPageActiveProvider>,
    )

    await waitFor(() => expect(container.querySelector('.tiptap')?.textContent).toContain('初始段落'))
    expect(onChange).not.toHaveBeenCalled()

    rerender(
      <CachedPageActiveProvider active>
        <AntdApp>
          <RichTextEditor value="<p>初始段落</p>" disabled onChange={onChange} maxLength={500} />
        </AntdApp>
      </CachedPageActiveProvider>,
    )
    expect(onChange).not.toHaveBeenCalled()

    rerender(
      <CachedPageActiveProvider active>
        <AntdApp>
          <RichTextEditor value="<p>更新后内容</p>" onChange={onChange} maxLength={500} />
        </AntdApp>
      </CachedPageActiveProvider>,
    )
    await waitFor(() => expect(container.querySelector('.tiptap')?.textContent).toContain('更新后内容'))

    fireEvent.click(screen.getByLabelText('插入链接'))
    const urlInput = await screen.findByPlaceholderText(/https:\/\//)
    fireEvent.change(urlInput, { target: { value: 'https://tenon.dev' } })
    fireEvent.click(screen.getByRole('button', { name: /确\s*定/ }))
    await waitFor(() => expect(onChange).toHaveBeenCalledWith(expect.stringContaining('https://tenon.dev')))

    const input = container.querySelector('input[type="file"]') as HTMLInputElement
    expect(input.tabIndex).toBe(-1)
    expect(input.getAttribute('aria-hidden')).toBe('true')
    const imgFile = new File(['png'], 'pic.png', { type: 'image/png' })
    fireEvent.change(input, { target: { files: [imgFile] } })

    await waitFor(() => expect(uploadSpy).toHaveBeenCalledWith(imgFile))
    await waitFor(() => expect(onChange).toHaveBeenCalledWith(expect.stringContaining('/api/v1/sys/file/9/view?sig=ok')))
  })

  it('拦截不安全链接并在 RichTextView 消毒恶意脚本，切离 KeepAlive 收起链接弹窗', async () => {
    const { container, rerender } = render(
      <CachedPageActiveProvider active>
        <AntdApp>
          <div>
            <RichTextEditor value="<p>正文</p>" />
            <RichTextView value='<p>安全文本</p><script>window.__xss=1</script><a href="javascript:alert(1)">x</a>' />
          </div>
        </AntdApp>
      </CachedPageActiveProvider>,
    )

    fireEvent.click(screen.getByLabelText('插入链接'))
    const urlInput = await screen.findByPlaceholderText(/https:\/\//)
    fireEvent.change(urlInput, { target: { value: 'javascript:alert(1)' } })
    fireEvent.click(screen.getByRole('button', { name: /确\s*定/ }))
    await waitFor(() => expect(screen.getByText(/http\(s\)、mailto/)).toBeTruthy())

    rerender(
      <CachedPageActiveProvider active={false}>
        <AntdApp>
          <div>
            <RichTextEditor value="<p>正文</p>" />
            <RichTextView value='<p>安全文本</p><script>window.__xss=1</script><a href="javascript:alert(1)">x</a>' />
          </div>
        </AntdApp>
      </CachedPageActiveProvider>,
    )
    await waitFor(() => expect(screen.queryByTestId('link-popover')).toBeNull())

    const prose = container.querySelector('.tenon-rte-prose')!
    expect(prose.innerHTML).toContain('安全文本')
    expect(prose.innerHTML).not.toContain('<script')
    expect(prose.innerHTML).not.toContain('javascript:')
  })

  it('异步上传图片期间切为 disabled，完成后不应插入图片或触发 onChange', async () => {
    let resolveUpload!: (res: never) => void
    vi.spyOn(fileApi, 'upload').mockReturnValue(
      new Promise((resolve) => {
        resolveUpload = resolve as (res: never) => void
      }) as never,
    )
    const onChange = vi.fn()

    const { container, rerender } = render(
      <CachedPageActiveProvider active>
        <AntdApp>
          <RichTextEditor value="<p>锁定前</p>" onChange={onChange} />
        </AntdApp>
      </CachedPageActiveProvider>,
    )

    const input = container.querySelector('input[type="file"]') as HTMLInputElement
    const imgFile = new File(['png'], 'late.png', { type: 'image/png' })
    fireEvent.change(input, { target: { files: [imgFile] } })

    rerender(
      <CachedPageActiveProvider active>
        <AntdApp>
          <RichTextEditor value="<p>锁定前</p>" disabled onChange={onChange} />
        </AntdApp>
      </CachedPageActiveProvider>,
    )

    await act(async () => {
      resolveUpload({ viewUrl: '/api/v1/sys/file/77/view?sig=late' } as never)
      await Promise.resolve()
      await Promise.resolve()
    })

    expect(container.querySelector('.tiptap img')).toBeNull()
    expect(onChange).not.toHaveBeenCalled()
  })

  it('非 1 起始有序列表在编辑器与 RichTextView 往返序列化时保留 start 编号', async () => {
    const onChange = vi.fn()
    const { container, rerender } = render(
      <CachedPageActiveProvider active>
        <AntdApp>
          <div>
            <RichTextEditor value='<ol start="3"><li><p>第三项</p></li></ol>' onChange={onChange} />
            <RichTextView value='<ol start="3"><li><p>第三项</p></li></ol>' />
          </div>
        </AntdApp>
      </CachedPageActiveProvider>,
    )

    await waitFor(() => expect(container.querySelector('.tiptap ol')?.getAttribute('start')).toBe('3'))
    expect(container.querySelector('.tenon-rte-prose ol')?.getAttribute('start')).toBe('3')

    fireEvent.click(screen.getByLabelText('插入链接'))
    const urlInput = await screen.findByPlaceholderText(/https:\/\//)
    fireEvent.change(urlInput, { target: { value: 'https://tenon.dev' } })
    fireEvent.click(screen.getByRole('button', { name: /确\s*定/ }))

    await waitFor(() => expect(onChange).toHaveBeenCalledWith(expect.stringContaining('<ol start="3">')))
    const latestHtml = onChange.mock.calls.at(-1)?.[0] as string
    rerender(
      <CachedPageActiveProvider active>
        <AntdApp>
          <div>
            <RichTextEditor value={latestHtml} onChange={onChange} />
            <RichTextView value={latestHtml} />
          </div>
        </AntdApp>
      </CachedPageActiveProvider>,
    )
    expect(container.querySelector('.tenon-rte-prose ol')?.getAttribute('start')).toBe('3')
  })

  it('支持超限外部受控值回填与运行期动态修改 maxLength 实时生效', async () => {
    const onChange = vi.fn()
    const renderWith = (
      rerender: ReturnType<typeof render>['rerender'],
      value: string,
      maxLength?: number,
    ) => {
      rerender(
        <CachedPageActiveProvider active>
          <AntdApp>
            <RichTextEditor value={value} maxLength={maxLength} onChange={onChange} />
          </AntdApp>
        </CachedPageActiveProvider>,
      )
    }

    const { container, rerender } = render(
      <CachedPageActiveProvider active>
        <AntdApp>
          <RichTextEditor value="<p>initial over limit</p>" maxLength={5} onChange={onChange} />
        </AntdApp>
      </CachedPageActiveProvider>,
    )

    await waitFor(() => expect(container.querySelector('.tiptap')?.textContent).toBe('initial over limit'))

    renderWith(rerender, '<p>old</p>', 5)
    await waitFor(() => expect(container.querySelector('.tiptap')?.textContent).toBe('old'))

    renderWith(rerender, '<p>existing longer content</p>', 5)
    await waitFor(() => expect(container.querySelector('.tiptap')?.textContent).toBe('existing longer content'))
    expect(onChange).not.toHaveBeenCalled()

    renderWith(rerender, '<p>a</p>', 5)
    await waitFor(() => expect(container.querySelector('.tiptap')?.textContent).toBe('a'))

    const insertLinkViaPopover = async (url: string) => {
      fireEvent.click(screen.getByLabelText('插入链接'))
      const urlInput = await screen.findByPlaceholderText(/https:\/\//)
      fireEvent.change(urlInput, { target: { value: url } })
      fireEvent.click(screen.getByRole('button', { name: /确\s*定/ }))
    }

    await insertLinkViaPopover('https://tenon.dev')
    expect(container.querySelector('.tiptap')?.textContent).toBe('a')

    renderWith(rerender, '<p>a</p>', 30)
    await insertLinkViaPopover('https://tenon.dev')
    await waitFor(() => expect(container.querySelector('.tiptap')?.textContent).toContain('https://tenon.dev'))

    // 从无链接的 6 字符内容将 maxLength 调小到 5：既有内容保留，但继续插入被阻止
    renderWith(rerender, '<p>123456</p>', 5)
    await waitFor(() => expect(container.querySelector('.tiptap')?.textContent).toBe('123456'))
    await insertLinkViaPopover('https://x.co')
    expect(container.querySelector('.tiptap')?.textContent).toBe('123456')

    renderWith(rerender, '<p>123456</p>', undefined)
    await insertLinkViaPopover('https://x.co')
    await waitFor(() => expect(container.querySelector('.tiptap')?.textContent).toContain('https://x.co'))
  })

  it('外部受控值替换后重置撤销历史，按 Undo 不会恢复旧记录内容', async () => {
    const onChange = vi.fn()
    const { container, rerender } = render(
      <CachedPageActiveProvider active>
        <AntdApp>
          <RichTextEditor value="<p>记录A</p>" onChange={onChange} />
        </AntdApp>
      </CachedPageActiveProvider>,
    )

    const insertLinkViaPopover = async (url: string) => {
      fireEvent.click(screen.getByLabelText('插入链接'))
      const urlInput = await screen.findByPlaceholderText(/https:\/\//)
      fireEvent.change(urlInput, { target: { value: url } })
      fireEvent.click(screen.getByRole('button', { name: /确\s*定/ }))
    }

    await waitFor(() => expect(container.querySelector('.tiptap')?.textContent).toBe('记录A'))
    const undoBtn = () => screen.getByLabelText('撤销') as HTMLButtonElement
    expect(undoBtn().disabled).toBe(true)

    await insertLinkViaPopover('https://record-a.dev')
    await waitFor(() => expect(undoBtn().disabled).toBe(false))

    rerender(
      <CachedPageActiveProvider active>
        <AntdApp>
          <RichTextEditor value="<p>记录B</p>" onChange={onChange} />
        </AntdApp>
      </CachedPageActiveProvider>,
    )

    await waitFor(() => expect(container.querySelector('.tiptap')?.textContent).toBe('记录B'))
    onChange.mockClear()

    await waitFor(() => expect(undoBtn().disabled).toBe(true))
    fireEvent.click(undoBtn())
    expect(container.querySelector('.tiptap')?.textContent).toBe('记录B')
    expect(onChange).not.toHaveBeenCalled()

    await insertLinkViaPopover('https://record-b.dev')
    await waitFor(() => expect(container.querySelector('.tiptap')?.textContent).toContain('https://record-b.dev'))
    await waitFor(() => expect(undoBtn().disabled).toBe(false))

    fireEvent.click(undoBtn())
    await waitFor(() => expect(container.querySelector('.tiptap')?.textContent).toBe('记录B'))
    await waitFor(() => expect(undoBtn().disabled).toBe(true))
  })

  it('异步上传图片期间外部内容替换后，旧请求完成不应写入新内容或触发回调', async () => {
    let resolveUpload!: (res: never) => void
    vi.spyOn(fileApi, 'upload').mockReturnValue(
      new Promise((resolve) => {
        resolveUpload = resolve as (res: never) => void
      }) as never,
    )
    const onChange = vi.fn()
    const onImageUploaded = vi.fn()

    const { container, rerender } = render(
      <CachedPageActiveProvider active>
        <AntdApp>
          <RichTextEditor value="<p>记录A</p>" onChange={onChange} onImageUploaded={onImageUploaded} />
        </AntdApp>
      </CachedPageActiveProvider>,
    )

    const input = container.querySelector('input[type="file"]') as HTMLInputElement
    const imgFile = new File(['png'], 'stale.png', { type: 'image/png' })
    fireEvent.change(input, { target: { files: [imgFile] } })

    rerender(
      <CachedPageActiveProvider active>
        <AntdApp>
          <RichTextEditor value="<p>记录B</p>" onChange={onChange} onImageUploaded={onImageUploaded} />
        </AntdApp>
      </CachedPageActiveProvider>,
    )

    await waitFor(() => expect(container.querySelector('.tiptap')?.textContent).toBe('记录B'))
    onChange.mockClear()

    await act(async () => {
      resolveUpload({ id: 88, viewUrl: '/api/v1/sys/file/88/view?sig=stale' } as never)
      await Promise.resolve()
      await Promise.resolve()
    })

    expect(container.querySelector('.tiptap img')).toBeNull()
    expect(container.querySelector('.tiptap')?.textContent).toBe('记录B')
    expect(onChange).not.toHaveBeenCalled()
    expect(onImageUploaded).not.toHaveBeenCalled()
  })
})
