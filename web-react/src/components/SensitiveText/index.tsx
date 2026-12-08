import { useCallback, useEffect, useRef, useState, type CSSProperties, type MouseEvent } from 'react'
import { App, Button } from 'antd'
import { EyeInvisibleOutlined, EyeOutlined } from '@ant-design/icons'
import { useTranslation } from 'react-i18next'
import { CopyText } from '@/components/CopyText'
import { maskText, type SensitiveMaskKind } from '@/utils/maskText'
import { translateError } from '@/utils/error'

export interface SensitiveTextProps {
  /** 展示值：传 reveal 时通常为后端已脱敏值；仅传 maskKind 时可传前端待脱敏明文 */
  value?: string | null
  /** 本地脱敏类别（未传 reveal 时生效） */
  maskKind?: SensitiveMaskKind
  /** 是否允许显示切换明文按钮 */
  canReveal?: boolean
  /** 异步受审计揭敏回调；提供时优先于本地 maskKind */
  reveal?: () => Promise<string | null | undefined>
  /** 揭敏后是否允许一键复制明文 */
  copyable?: boolean
  /** 明文自动隐藏毫秒数（<= 0 关闭自动隐藏） */
  autoHideMs?: number
  /** 空值占位符 */
  placeholder?: string
  /** 等宽字体展示 */
  monospace?: boolean
  /** 外部行主键变化标识（表格翻页/行复用时强制重置明文与作废在途请求） */
  resetKey?: string | number
}

const MONO_FONT = 'ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace'

/**
 * 敏感字段受控展示：
 * 1. 未揭敏态仅显示脱敏文本，绝不暴露复制按钮；
 * 2. 支持受审计异步揭敏与本地分类脱敏切换，揭敏后提供 CopyText 与自动隐藏；
 * 3. props 切换或组件卸载立即回收定时器并作废在途异步结果。
 */
export function SensitiveText({
  value,
  maskKind,
  canReveal = true,
  reveal,
  copyable = true,
  autoHideMs = 30000,
  placeholder = '—',
  monospace = true,
  resetKey,
}: SensitiveTextProps) {
  const { t } = useTranslation()
  const { message } = App.useApp()

  const [revealed, setRevealed] = useState(false)
  const [loading, setLoading] = useState(false)
  const [plainText, setPlainText] = useState('')

  const requestTokenRef = useRef(0)
  const disposedRef = useRef(false)
  const hideTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null)

  const hasValue = value != null && value.length > 0
  const canToggle = hasValue && canReveal && Boolean(reveal || maskKind)
  const maskedDisplay = !hasValue
    ? ''
    : (maskKind && !reveal ? maskText(value, maskKind) : (value ?? ''))

  const clearHideTimer = useCallback(() => {
    if (hideTimerRef.current !== null) {
      clearTimeout(hideTimerRef.current)
      hideTimerRef.current = null
    }
  }, [])

  const reset = useCallback(() => {
    requestTokenRef.current += 1
    clearHideTimer()
    setRevealed(false)
    setLoading(false)
    setPlainText('')
  }, [clearHideTimer])

  const scheduleAutoHide = useCallback(() => {
    clearHideTimer()
    if (autoHideMs > 0) {
      hideTimerRef.current = setTimeout(() => {
        if (!disposedRef.current) reset()
      }, autoHideMs)
    }
  }, [autoHideMs, clearHideTimer, reset])

  useEffect(() => {
    disposedRef.current = false
    return () => {
      disposedRef.current = true
      requestTokenRef.current += 1
      clearHideTimer()
    }
  }, [clearHideTimer])

  useEffect(() => {
    reset()
  }, [value, maskKind, canReveal, resetKey, reset])

  const handleToggle = async (e: MouseEvent<HTMLElement>) => {
    e.stopPropagation()
    if (loading || !canToggle) return

    if (revealed) {
      reset()
      return
    }

    if (!reveal) {
      setPlainText(value ?? '')
      setRevealed(true)
      scheduleAutoHide()
      return
    }

    const token = ++requestTokenRef.current
    setLoading(true)
    try {
      const result = await reveal()
      if (disposedRef.current || token !== requestTokenRef.current) return
      setPlainText(result ?? value ?? '')
      setRevealed(true)
      scheduleAutoHide()
    } catch (err) {
      if (disposedRef.current || token !== requestTokenRef.current) return
      message.error(translateError(err))
    } finally {
      if (!disposedRef.current && token === requestTokenRef.current)
        setLoading(false)
    }
  }

  if (!hasValue)
    return <span>{placeholder}</span>

  const textStyle: CSSProperties = monospace ? { fontFamily: MONO_FONT } : {}
  const buttonLabel = revealed ? t('common.hide') : t('common.reveal')

  return (
    <span style={{ display: 'inline-flex', alignItems: 'center', gap: 4, maxWidth: '100%', verticalAlign: 'middle' }}>
      {revealed && copyable && plainText ? (
        <CopyText value={plainText} monospace={monospace} />
      ) : (
        <span style={textStyle}>{revealed ? plainText : maskedDisplay}</span>
      )}
      {canToggle ? (
        <Button
          type="text"
          size="small"
          loading={loading}
          aria-label={buttonLabel}
          title={buttonLabel}
          style={{ flexShrink: 0 }}
          icon={revealed ? <EyeInvisibleOutlined /> : <EyeOutlined />}
          onClick={(e) => void handleToggle(e)}
        />
      ) : null}
    </span>
  )
}
