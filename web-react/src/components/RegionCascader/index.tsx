import { useEffect, useMemo, useRef, useState } from 'react'
import { App, Button, Cascader, Space, Spin, Typography } from 'antd'
import { useTranslation } from 'react-i18next'
import {
  filterRegionPath,
  loadRegionTree,
  type RegionLevel,
  type RegionOption,
} from '@/utils/region'

export interface RegionCascaderProps {
  /** 选中的区划编码路径，例如 ['110000', '110100', '110105'] */
  value?: string[] | null
  /** 选中值或清空变化回调，兼容 Ant Design Form.Item 受控协议 */
  onChange?: (value: string[] | null, selectedOptions: RegionOption[]) => void
  /** 级联层级：1=省，2=省/市，3=省/市/区县 */
  level?: RegionLevel
  /** 是否允许选择任意一级（默认仅允许选中末级节点） */
  changeOnSelect?: boolean
  /** 是否显示清除按钮 */
  allowClear?: boolean
  /** 是否可搜索（支持中文名称与 6 位区划编码） */
  showSearch?: boolean
  /** 是否禁用 */
  disabled?: boolean
  /** 自定义占位文案（未传时按 level 自动选用对应国际化文案） */
  placeholder?: string
  /** 选中路径展示分隔符 */
  separator?: string
  /** 子级展开触发方式 */
  expandTrigger?: 'click' | 'hover'
  /** 自定义级联选项树（传入后直接使用，跳过默认行政区划数据按需加载） */
  options?: RegionOption[]
  /** 离线区划包动态加载失败时的回调 */
  onError?: (error: unknown) => void
  className?: string
  style?: React.CSSProperties
}

const EMPTY_REGION_VALUE: string[] = []

/**
 * 离线省市区行政区划级联选择器：
 * 组件挂载时通过动态 import() 独立分包加载 @vant/area-data，兼顾首屏体积与内网离线可用性；
 * 支持层级裁剪、中文名与 6 位区划编码检索、任意级选择及外部自定义选项树。
 */
export function RegionCascader({
  value,
  onChange,
  level = 3,
  changeOnSelect = false,
  allowClear = true,
  showSearch = true,
  disabled = false,
  placeholder,
  separator = ' / ',
  expandTrigger = 'click',
  options,
  onError,
  className,
  style,
}: RegionCascaderProps) {
  const { t } = useTranslation()
  const { message } = App.useApp()
  const [loadedOptions, setLoadedOptions] = useState<RegionOption[]>([])
  const [loading, setLoading] = useState(false)
  const [loadError, setLoadError] = useState(false)
  const [retryTick, setRetryTick] = useState(0)

  const onErrorRef = useRef(onError)
  onErrorRef.current = onError
  const messageRef = useRef(message)
  messageRef.current = message
  const tRef = useRef(t)
  tRef.current = t

  useEffect(() => {
    if (options !== undefined) {
      setLoading(false)
      setLoadError(false)
      return
    }

    let cancelled = false
    setLoading(true)
    setLoadError(false)

    void loadRegionTree(level)
      .then((tree) => {
        if (cancelled) return
        setLoadedOptions(tree)
      })
      .catch((error: unknown) => {
        if (cancelled) return
        setLoadError(true)
        onErrorRef.current?.(error)
        messageRef.current.error(tRef.current('region.loadFailed'))
      })
      .finally(() => {
        if (!cancelled) {
          setLoading(false)
        }
      })

    return () => {
      cancelled = true
    }
  }, [level, options, retryTick])

  const resolvedOptions = options ?? loadedOptions

  const resolvedPlaceholder = useMemo(() => {
    if (placeholder) return placeholder
    if (level === 1) return t('region.placeholderProvince')
    if (level === 2) return t('region.placeholderCity')
    return t('region.placeholder')
  }, [placeholder, level, t])

  const emptyContent = useMemo(() => {
    if (loading) {
      return (
        <div style={{ padding: '8px 12px', textAlign: 'center' }}>
          <Spin size="small" />
        </div>
      )
    }
    if (loadError) {
      return (
        <Space size={6} style={{ padding: '8px 12px' }}>
          <Typography.Text type="secondary">{t('region.loadFailed')}</Typography.Text>
          <Button
            type="link"
            size="small"
            style={{ padding: 0, height: 'auto' }}
            onClick={() => setRetryTick((prev) => prev + 1)}
          >
            {t('common.retry')}
          </Button>
        </Space>
      )
    }
    return undefined
  }, [loading, loadError, t])

  return (
    <Cascader<RegionOption>
      multiple={false}
      // 显式传入 null 时映射为稳定的空数组，维持 Antd Cascader 受控语义；仅在 undefined 时保留非受控行为
      value={value === null ? EMPTY_REGION_VALUE : value}
      options={resolvedOptions}
      placeholder={resolvedPlaceholder}
      allowClear={allowClear}
      disabled={disabled}
      loading={loading}
      changeOnSelect={changeOnSelect}
      expandTrigger={expandTrigger}
      showSearch={
        showSearch
          ? {
              filter: (inputValue, path) =>
                filterRegionPath(
                  inputValue,
                  path.map((node) => ({
                    value: String(node.value ?? ''),
                    label: String(node.label ?? ''),
                  })),
                ),
            }
          : false
      }
      displayRender={(labels) => labels.join(separator)}
      notFoundContent={emptyContent}
      className={className}
      style={style}
      onChange={(nextValue, selectedOptions) => {
        if (!nextValue?.length) {
          onChange?.(null, [])
          return
        }
        onChange?.(
          nextValue.map((item) => String(item)),
          selectedOptions ?? [],
        )
      }}
    />
  )
}

export default RegionCascader
