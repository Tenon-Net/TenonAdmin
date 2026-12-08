import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { App as AntApp } from 'antd'
import '@/locales'
import { SensitiveText } from './index'

afterEach(() => {
  cleanup()
  vi.useRealTimers()
})

describe('SensitiveText', () => {
  beforeEach(() => {
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: { writeText: vi.fn().mockResolvedValue(undefined) },
    })
  })

  it('空值仅渲染占位符，无揭敏按钮', () => {
    render(
      <AntApp>
        <SensitiveText value={null} />
      </AntApp>,
    )
    expect(screen.getByText('—')).toBeTruthy()
    expect(screen.queryByRole('button')).toBeNull()
  })

  it('canReveal=false 时只显示脱敏文本且不提供复制或揭敏按钮', () => {
    render(
      <AntApp>
        <SensitiveText value="138****8000" canReveal={false} reveal={vi.fn()} />
      </AntApp>,
    )
    expect(screen.getByText('138****8000')).toBeTruthy()
    expect(screen.queryByRole('button')).toBeNull()
  })

  it('异步 reveal 成功后显示明文和复制按钮，并支持手动收起与自动隐藏', async () => {
    vi.useFakeTimers()
    const reveal = vi.fn().mockResolvedValue('13800138000')
    render(
      <AntApp>
        <SensitiveText value="138****8000" reveal={reveal} autoHideMs={5000} />
      </AntApp>,
    )

    expect(screen.queryByRole('button', { name: '复制' })).toBeNull()

    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: '查看明文' }))
      await Promise.resolve()
    })

    expect(reveal).toHaveBeenCalledOnce()
    expect(screen.getByText('13800138000')).toBeTruthy()
    expect(screen.getByRole('button', { name: '复制' })).toBeTruthy()

    act(() => {
      vi.advanceTimersByTime(5000)
    })
    expect(screen.getByText('138****8000')).toBeTruthy()
    expect(screen.queryByRole('button', { name: '复制' })).toBeNull()

    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: '查看明文' }))
      await Promise.resolve()
    })
    expect(screen.getByText('13800138000')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: '隐藏明文' }))
    expect(screen.getByText('138****8000')).toBeTruthy()
  })

  it('行数据或 resetKey 切换时作废在途异步 reveal 响应', async () => {
    let resolveSlow!: (v: string) => void
    const reveal = vi.fn(() => new Promise<string>((resolve) => { resolveSlow = resolve }))
    const { rerender } = render(
      <AntApp>
        <SensitiveText resetKey="1" value="138****8000" reveal={reveal} />
      </AntApp>,
    )

    fireEvent.click(screen.getByRole('button', { name: '查看明文' }))
    rerender(
      <AntApp>
        <SensitiveText resetKey="2" value="139****9999" reveal={reveal} />
      </AntApp>,
    )

    await act(async () => {
      resolveSlow('13800138000')
      await Promise.resolve()
    })

    expect(screen.getByText('139****9999')).toBeTruthy()
    expect(screen.queryByText('13800138000')).toBeNull()
  })

  it('支持仅传 maskKind 的本地脱敏与明文切换', () => {
    render(
      <AntApp>
        <SensitiveText value="alice@example.com" maskKind="email" autoHideMs={0} />
      </AntApp>,
    )
    expect(screen.getByText('al***@example.com')).toBeTruthy()
    fireEvent.click(screen.getByRole('button', { name: '查看明文' }))
    expect(screen.getByText('alice@example.com')).toBeTruthy()
  })
})
