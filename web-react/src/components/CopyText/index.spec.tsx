import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { App as AntApp } from 'antd'
import '@/locales'
import { CopyText } from './index'

afterEach(() => {
  cleanup()
  vi.useRealTimers()
})

describe('CopyText', () => {
  beforeEach(() => {
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: { writeText: vi.fn().mockResolvedValue(undefined) },
    })
  })

  it('空值仅渲染占位符，不显示复制按钮', () => {
    render(
      <AntApp>
        <CopyText value={null} />
      </AntApp>,
    )
    expect(screen.getByText('—')).toBeTruthy()
    expect(screen.queryByRole('button')).toBeNull()
  })

  it('支持 copyValue 独立覆盖并在 1.5s 后恢复图标状态', async () => {
    vi.useFakeTimers()
    const onCopied = vi.fn()
    render(
      <AntApp>
        <CopyText value="alice" copyValue="alice@example.com" onCopied={onCopied} />
      </AntApp>,
    )

    expect(screen.getByText('alice')).toBeTruthy()
    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: '复制' }))
      await Promise.resolve()
    })

    expect(navigator.clipboard.writeText).toHaveBeenCalledWith('alice@example.com')
    expect(onCopied).toHaveBeenCalledWith('alice@example.com')
    expect(screen.getByRole('button', { name: '已复制' })).toBeTruthy()

    act(() => {
      vi.advanceTimersByTime(1500)
    })
    expect(screen.getByRole('button', { name: '复制' })).toBeTruthy()
  })

  it('clipboard 与 execCommand 均失败时触发 onError', async () => {
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: { writeText: vi.fn().mockRejectedValue(new Error('denied')) },
    })
    Object.defineProperty(document, 'execCommand', {
      configurable: true,
      value: vi.fn(() => false),
    })
    const onError = vi.fn()

    render(
      <AntApp>
        <CopyText value="secret" onError={onError} />
      </AntApp>,
    )

    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: '复制' }))
      await Promise.resolve()
    })

    expect(onError).toHaveBeenCalledOnce()
  })
})
