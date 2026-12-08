import { afterEach, describe, expect, it, vi } from 'vitest'
import { createApp, defineComponent, h, nextTick, ref, type App } from 'vue'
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

vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (key: string) => key }) }))

vi.mock('naive-ui', () => ({
  useMessage: () => ({ error: mockMessageError }),
  NButton: defineComponent({
    emits: ['click'],
    setup: (_, { emit, slots }) => () =>
      h('button', { onClick: () => emit('click') }, slots.default?.()),
  }),
  NSpin: defineComponent({ setup: () => () => h('span', { class: 'n-spin' }, 'loading') }),
  NText: defineComponent({ setup: (_, { slots }) => () => h('span', slots.default?.()) }),
  NCascader: defineComponent({
    name: 'NCascader',
    props: [
      'value',
      'options',
      'placeholder',
      'clearable',
      'filterable',
      'disabled',
      'separator',
      'expandTrigger',
      'checkStrategy',
      'filter',
    ],
    emits: ['update:value'],
    setup: (props, { emit, slots }) => () =>
      h('div', { 'data-testid': 'cascader' }, [
        h('span', { class: 'value' }, String(props.value ?? '')),
        h('span', { class: 'placeholder' }, props.placeholder),
        h('span', { class: 'strategy' }, props.checkStrategy),
        h('output', JSON.stringify(props.options)),
        h(
          'button',
          {
            class: 'pick-path',
            onClick: () =>
              emit('update:value', '110105', { value: '110105', label: '朝阳区' }, [
                { value: '110000', label: '北京市' },
                { value: '110100', label: '北京市' },
                { value: '110105', label: '朝阳区' },
              ]),
          },
          'pick',
        ),
        h(
          'button',
          {
            class: 'clear-val',
            onClick: () => emit('update:value', null, null, null),
          },
          'clear',
        ),
        h(
          'span',
          { class: 'filter-check' },
          String(
            props.filter?.('110105', { value: '110105', label: '朝阳区' }, [
              { value: '110000', label: '北京市' },
              { value: '110100', label: '北京市' },
              { value: '110105', label: '朝阳区' },
            ]),
          ),
        ),
        slots.arrow?.(),
        slots.empty?.(),
      ]),
  }),
}))

import RegionCascader from './index.vue'

let app: App | undefined
const flush = async () => {
  await Promise.resolve()
  await nextTick()
  await Promise.resolve()
  await nextTick()
}

afterEach(() => {
  app?.unmount()
  app = undefined
  document.body.replaceChildren()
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

describe('RegionCascader (Vue)', () => {
  it('按需加载区划树并回填/更新/清空路径编码数组', async () => {
    mockLoadRegionTree.mockResolvedValueOnce(sampleTree)
    const modelValue = ref<string[] | null>(['110000', '110100', '110105'])
    const onChange = vi.fn()

    const host = document.createElement('div')
    document.body.append(host)
    app = createApp(
      defineComponent({
        setup: () => () =>
          h(RegionCascader, {
            modelValue: modelValue.value,
            'onUpdate:modelValue': (val: string[] | null) => {
              modelValue.value = val
            },
            onChange,
          }),
      }),
    )
    app.mount(host)
    await flush()

    expect(mockLoadRegionTree).toHaveBeenCalledWith(3)
    expect(host.querySelector('.value')!.textContent).toBe('110105')
    expect(host.querySelector('.placeholder')!.textContent).toBe('region.placeholder')
    expect(host.querySelector('.strategy')!.textContent).toBe('child')
    expect(host.querySelector('.filter-check')!.textContent).toBe('true')
    expect(host.querySelector('output')!.textContent).toContain('朝阳区')

    host.querySelector<HTMLButtonElement>('.clear-val')!.click()
    await flush()
    expect(modelValue.value).toBeNull()
    expect(onChange).toHaveBeenLastCalledWith(null, [])

    host.querySelector<HTMLButtonElement>('.pick-path')!.click()
    await flush()
    expect(modelValue.value).toEqual(['110000', '110100', '110105'])
    expect(onChange).toHaveBeenLastCalledWith(
      ['110000', '110100', '110105'],
      expect.arrayContaining([expect.objectContaining({ value: '110105', label: '朝阳区' })]),
    )
  })

  it('level 变化时防止旧请求结果覆盖最新层级，并映射对应占位文案与 changeOnSelect', async () => {
    let resolveSlow!: (rows: RegionOption[]) => void
    mockLoadRegionTree
      .mockImplementationOnce(
        () =>
          new Promise<RegionOption[]>((resolve) => {
            resolveSlow = resolve
          }),
      )
      .mockResolvedValueOnce([{ value: '330000', label: '浙江省' }])

    const level = ref<1 | 2 | 3>(3)
    const host = document.createElement('div')
    document.body.append(host)
    app = createApp(
      defineComponent({
        setup: () => () =>
          h(RegionCascader, {
            level: level.value,
            changeOnSelect: true,
          }),
      }),
    )
    app.mount(host)
    await flush()
    expect(host.querySelector('.n-spin')).not.toBeNull()
    expect(host.querySelector('.strategy')!.textContent).toBe('all')

    level.value = 1
    await flush()
    expect(host.querySelector('.placeholder')!.textContent).toBe('region.placeholderProvince')
    expect(host.querySelector('output')!.textContent).toContain('浙江省')

    resolveSlow(sampleTree)
    await flush()
    expect(host.querySelector('output')!.textContent).not.toContain('北京市')
    expect(host.querySelector('output')!.textContent).toContain('浙江省')
  })

  it('传入自定义 options 时跳过默认数据加载', async () => {
    const custom: RegionOption[] = [{ value: 'CUSTOM', label: '自定义区域' }]
    const host = document.createElement('div')
    document.body.append(host)
    app = createApp(
      defineComponent({
        setup: () => () => h(RegionCascader, { options: custom }),
      }),
    )
    app.mount(host)
    await flush()

    expect(mockLoadRegionTree).not.toHaveBeenCalled()
    expect(host.querySelector('output')!.textContent).toContain('自定义区域')
  })

  it('加载失败提示错误信息并支持点击重试恢复', async () => {
    mockLoadRegionTree
      .mockRejectedValueOnce(new Error('network down'))
      .mockResolvedValueOnce(sampleTree)
    const onError = vi.fn()

    const host = document.createElement('div')
    document.body.append(host)
    app = createApp(
      defineComponent({
        setup: () => () => h(RegionCascader, { onError }),
      }),
    )
    app.mount(host)
    await flush()

    expect(mockMessageError).toHaveBeenCalledWith('region.loadFailed')
    expect(onError).toHaveBeenCalledTimes(1)
    expect(host.textContent).toContain('region.loadFailed')

    const retryBtn = Array.from(host.querySelectorAll('button')).find((btn) =>
      btn.textContent?.includes('common.retry'),
    )!
    retryBtn.click()
    await flush()

    expect(host.querySelector('output')!.textContent).toContain('朝阳区')
  })

  it('组件卸载后在途请求结束或失败均不触发提示', async () => {
    let rejectInFlight!: (err: Error) => void
    mockLoadRegionTree.mockImplementationOnce(
      () =>
        new Promise<RegionOption[]>((_, reject) => {
          rejectInFlight = reject
        }),
    )

    const host = document.createElement('div')
    document.body.append(host)
    app = createApp(
      defineComponent({
        setup: () => () => h(RegionCascader),
      }),
    )
    app.mount(host)
    await flush()
    app.unmount()
    app = undefined

    rejectInFlight(new Error('late error'))
    await flush()
    expect(mockMessageError).not.toHaveBeenCalled()
  })
})
