import { StrictMode } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { App as AntApp } from 'antd'
import '@/locales'
import type { RegionOption } from '@/utils/region'

const { mockLoadRegionTree, mockMessageError } = vi.hoisted(() => ({
  mockLoadRegionTree: vi.fn(),
  mockMessageError: vi.fn(),
}))

vi.mock('@/utils/region', async () => {
  const actual = await vi.importActual<typeof import('@/utils/region')>('@/utils/region')
  return {
    ...actual,
    loadRegionTree: mockLoadRegionTree,
  }
})

vi.mock('antd', async () => {
  const actual = await vi.importActual<typeof import('antd')>('antd')
  const MockCascader = ({
    value,
    options,
    placeholder,
    loading,
    changeOnSelect,
    showSearch,
    displayRender,
    notFoundContent,
    onChange,
  }: {
    value?: string[]
    options?: RegionOption[]
    placeholder?: string
    loading?: boolean
    changeOnSelect?: boolean
    showSearch?: false | { filter?: (input: string, path: RegionOption[]) => boolean }
    displayRender?: (labels: string[]) => string
    notFoundContent?: React.ReactNode
    onChange?: (val?: string[], opts?: RegionOption[]) => void
  }) => (
    <div data-testid="antd-cascader">
      <span className="value">{value === undefined ? 'undefined' : JSON.stringify(value)}</span>
      <span className="placeholder">{placeholder}</span>
      <span className="loading">{String(Boolean(loading))}</span>
      <span className="change-on-select">{String(Boolean(changeOnSelect))}</span>
      <span className="display">{displayRender?.(['北京市', '北京市', '朝阳区']) ?? ''}</span>
      <span className="filter-check">
        {typeof showSearch === 'object' && showSearch?.filter
          ? String(
              showSearch.filter('110105', [
                { value: '110000', label: '北京市' },
                { value: '110100', label: '北京市' },
                { value: '110105', label: '朝阳区' },
              ]),
            )
          : 'disabled'}
      </span>
      <output>{JSON.stringify(options ?? [])}</output>
      <button
        type="button"
        className="pick-btn"
        onClick={() =>
          onChange?.(['110000', '110100', '110105'], [
            { value: '110000', label: '北京市' },
            { value: '110100', label: '北京市' },
            { value: '110105', label: '朝阳区' },
          ])
        }
      >
        pick
      </button>
      <button type="button" className="clear-btn" onClick={() => onChange?.(undefined, undefined)}>
        clear
      </button>
      <div className="empty-slot">{notFoundContent}</div>
    </div>
  )

  return {
    ...actual,
    App: Object.assign(actual.App, {
      useApp: () => ({ message: { error: mockMessageError }, modal: {}, notification: {} }),
    }),
    Cascader: MockCascader,
  }
})

import { RegionCascader } from './index'

afterEach(() => {
  cleanup()
  mockLoadRegionTree.mockReset()
  mockMessageError.mockReset()
})

const sampleTree: RegionOption[] = [
  {
    value: '110000',
    label: '北京市',
    children: [
      {
        value: '110100',
        label: '北京市',
        children: [{ value: '110105', label: '朝阳区' }],
      },
    ],
  },
]

describe('RegionCascader (React)', () => {
  it('StrictMode 下可按需加载数据、回填值、触发搜索与清空', async () => {
    mockLoadRegionTree.mockResolvedValue(sampleTree)
    const onChange = vi.fn()

    render(
      <StrictMode>
        <AntApp>
          <RegionCascader
            value={['110000', '110100', '110105']}
            separator="-"
            onChange={onChange}
          />
        </AntApp>
      </StrictMode>,
    )

    await act(async () => {
      await Promise.resolve()
      await Promise.resolve()
    })

    const root = screen.getByTestId('antd-cascader')
    expect(root.querySelector('.value')?.textContent).toBe('["110000","110100","110105"]')
    expect(root.querySelector('.placeholder')?.textContent).toBe('请选择省 / 市 / 区')
    expect(root.querySelector('.display')?.textContent).toBe('北京市-北京市-朝阳区')
    expect(root.querySelector('.filter-check')?.textContent).toBe('true')
    expect(root.querySelector('output')?.textContent).toContain('朝阳区')

    fireEvent.click(root.querySelector('.clear-btn')!)
    expect(onChange).toHaveBeenLastCalledWith(null, [])

    fireEvent.click(root.querySelector('.pick-btn')!)
    expect(onChange).toHaveBeenLastCalledWith(
      ['110000', '110100', '110105'],
      expect.arrayContaining([expect.objectContaining({ value: '110105', label: '朝阳区' })]),
    )
  })

  it('level 变化防竞态覆盖，并按层级匹配默认占位文案', async () => {
    let resolveSlow!: (rows: RegionOption[]) => void
    mockLoadRegionTree
      .mockImplementationOnce(
        () =>
          new Promise<RegionOption[]>((resolve) => {
            resolveSlow = resolve
          }),
      )
      .mockResolvedValueOnce([{ value: '330000', label: '浙江省' }])

    const { rerender } = render(
      <AntApp>
        <RegionCascader level={3} changeOnSelect showSearch={false} />
      </AntApp>,
    )

    const root = screen.getByTestId('antd-cascader')
    expect(root.querySelector('.loading')?.textContent).toBe('true')
    expect(root.querySelector('.change-on-select')?.textContent).toBe('true')
    expect(root.querySelector('.filter-check')?.textContent).toBe('disabled')

    rerender(
      <AntApp>
        <RegionCascader level={2} />
      </AntApp>,
    )
    await act(async () => {
      await Promise.resolve()
      await Promise.resolve()
    })

    expect(root.querySelector('.placeholder')?.textContent).toBe('请选择省 / 市')
    expect(root.querySelector('output')?.textContent).toContain('浙江省')

    await act(async () => {
      resolveSlow(sampleTree)
      await Promise.resolve()
    })
    expect(root.querySelector('output')?.textContent).not.toContain('北京市')
    expect(root.querySelector('output')?.textContent).toContain('浙江省')
  })

  it('传入自定义 options 时跳过加载，并区分受控 null 与非受控 undefined', () => {
    const { rerender } = render(
      <AntApp>
        <RegionCascader value={null} options={[{ value: 'CUST', label: '自定义' }]} />
      </AntApp>,
    )
    expect(mockLoadRegionTree).not.toHaveBeenCalled()
    const root = screen.getByTestId('antd-cascader')
    expect(root.querySelector('output')?.textContent).toContain('自定义')
    expect(root.querySelector('.value')?.textContent).toBe('[]')

    rerender(
      <AntApp>
        <RegionCascader options={[{ value: 'CUST', label: '自定义' }]} />
      </AntApp>,
    )
    expect(root.querySelector('.value')?.textContent).toBe('undefined')
  })

  it('加载失败时提示错误并支持点击重试恢复', async () => {
    mockLoadRegionTree
      .mockRejectedValueOnce(new Error('load failed'))
      .mockResolvedValueOnce(sampleTree)
    const onError = vi.fn()

    render(
      <AntApp>
        <RegionCascader onError={onError} />
      </AntApp>,
    )

    await act(async () => {
      await Promise.resolve()
      await Promise.resolve()
    })

    expect(mockMessageError).toHaveBeenCalledWith('行政区划数据加载失败')
    expect(onError).toHaveBeenCalledTimes(1)
    expect(screen.getByText('行政区划数据加载失败')).toBeTruthy()

    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: '重试' }))
      await Promise.resolve()
      await Promise.resolve()
    })

    expect(screen.getByTestId('antd-cascader').querySelector('output')?.textContent).toContain('朝阳区')
  })

  it('卸载后在途请求失败不触发错误提示', async () => {
    let rejectInFlight!: (err: Error) => void
    mockLoadRegionTree.mockImplementationOnce(
      () =>
        new Promise<RegionOption[]>((_, reject) => {
          rejectInFlight = reject
        }),
    )

    const { unmount } = render(
      <AntApp>
        <RegionCascader />
      </AntApp>,
    )
    unmount()

    await act(async () => {
      rejectInFlight(new Error('late error'))
      await Promise.resolve()
    })
    expect(mockMessageError).not.toHaveBeenCalled()
  })

  it('真实 Antd Cascader 在受控 value={null} 且父级未放行时保持空占位显示', async () => {
    vi.resetModules()
    vi.doUnmock('antd')
    const realAntd = await import('antd')
    const { RegionCascader: RealRegionCascader } = await import('./index')
    const onChange = vi.fn()

    const { container } = render(
      <realAntd.App>
        <RealRegionCascader
          value={null}
          options={[{ value: '110000', label: '北京市' }]}
          onChange={onChange}
        />
      </realAntd.App>,
    )

    fireEvent.mouseDown(container.querySelector('input')!)
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 150))
    })

    const item = document.querySelector('.ant-cascader-menu-item')
    expect(item).not.toBeNull()
    fireEvent.click(item!)

    expect(onChange).toHaveBeenCalledWith(['110000'], [{ value: '110000', label: '北京市' }])
    expect(container.textContent).not.toContain('北京市')
  })
})
