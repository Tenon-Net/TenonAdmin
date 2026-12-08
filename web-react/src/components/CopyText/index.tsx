import { useCallback, useEffect, useRef, useState, type CSSProperties, type MouseEvent } from 'react'
import { App, Button } from 'antd'
import { CheckOutlined, CopyOutlined } from '@ant-design/icons'
import { useTranslation } from 'react-i18next'

export interface CopyTextProps {
  /** 展示文本 */
  value?: string | number | null
  /** 实际复制文本（未传时取 value） */
  copyValue?: string | number | null
  /** 空值占位符 */
  placeholder?: string
  /** 超长单行省略 */
  truncate?: boolean
  /** 等宽字体展示 */
  monospace?: boolean
  /** 复制成功是否额外弹 toast */
  showMessage?: boolean
  /** 按钮悬停提示（未传时用通用“复制/已复制”文案） */
  tooltip?: string
  onCopied?: (text: string) => void
  onError?: () => void
}

async function copyViaTextarea(text: string): Promise<boolean> {
  if (typeof document === 'undefined') return false
  const ta = document.createElement('textarea')
  ta.value = text
  ta.setAttribute('readonly', '')
  ta.style.position = 'fixed'
  ta.style.opacity = '0'
  document.body.appendChild(ta)
  ta.select()
  try {
    return document.execCommand('copy')
  } catch {
    return false
  } finally {
    document.body.removeChild(ta)
  }
}

const MONO_FONT = 'ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace'

/** 行内文本展示 + 一键复制（支持独立 copyValue、行内防冒泡、剪贴板降级与定时器清理）。 */
export function CopyText({
  value,
  copyValue,
  placeholder = '—',
  truncate = false,
  monospace = false,
  showMessage = false,
  tooltip,
  onCopied,
  onError,
}: CopyTextProps) {
  const { t } = useTranslation()
  const { message } = App.useApp()
  const [copied, setCopied] = useState(false)
  const resetTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null)
  const disposedRef = useRef(false)

  const displayText = value == null ? '' : String(value)
  const rawCopySource = copyValue !== undefined ? copyValue : value
  const textToCopy = rawCopySource == null ? '' : String(rawCopySource)
  const hasDisplay = displayText.length > 0
  const canCopy = textToCopy.length > 0

  const clearResetTimer = useCallback(() => {
    if (resetTimerRef.current !== null) {
      clearTimeout(resetTimerRef.current)
      resetTimerRef.current = null
    }
  }, [])

  useEffect(() => {
    disposedRef.current = false
    return () => {
      disposedRef.current = true
      clearResetTimer()
    }
  }, [clearResetTimer])

  const handleCopy = async (e: MouseEvent<HTMLElement>) => {
    e.stopPropagation()
    if (!textToCopy) return

    let ok = false
    try {
      if (typeof navigator !== 'undefined' && navigator.clipboard?.writeText) {
        await navigator.clipboard.writeText(textToCopy)
        ok = true
      }
    } catch {
      ok = false
    }
    if (!ok) ok = await copyViaTextarea(textToCopy)
    if (disposedRef.current) return

    if (!ok) {
      message.error(t('common.copyFailed'))
      onError?.()
      return
    }

    setCopied(true)
    clearResetTimer()
    resetTimerRef.current = setTimeout(() => {
      if (!disposedRef.current) setCopied(false)
      resetTimerRef.current = null
    }, 1500)
    if (showMessage) message.success(t('common.copied'))
    onCopied?.(textToCopy)
  }

  if (!hasDisplay && !canCopy)
    return <span>{placeholder}</span>

  const textStyle: CSSProperties = {
    minWidth: 0,
    ...(monospace ? { fontFamily: MONO_FONT } : null),
    ...(truncate
      ? { overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }
      : null),
  }

  const label = copied ? t('common.copied') : (tooltip || t('common.copy'))

  return (
    <span style={{ display: 'inline-flex', alignItems: 'center', gap: 4, maxWidth: '100%', verticalAlign: 'middle' }}>
      <span style={textStyle} title={truncate ? displayText : undefined}>
        {hasDisplay ? displayText : placeholder}
      </span>
      {canCopy ? (
        <Button
          type="text"
          size="small"
          aria-label={label}
          title={label}
          style={{ flexShrink: 0 }}
          icon={copied ? <CheckOutlined /> : <CopyOutlined />}
          onClick={(e) => void handleCopy(e)}
        />
      ) : null}
    </span>
  )
}
