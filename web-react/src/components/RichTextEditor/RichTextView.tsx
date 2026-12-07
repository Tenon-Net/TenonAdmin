import { useMemo } from 'react'
import { sanitizeRichHtml } from './sanitizeHtml'
import './rich-text.css'

export interface RichTextViewProps {
  value?: string | null
}

/** 富文本只读展示组件，渲染前强制经过 DOMPurify + 白名单树消毒。 */
export function RichTextView({ value = '' }: RichTextViewProps) {
  const safeHtml = useMemo(() => sanitizeRichHtml(value), [value])
  return <div className="tenon-rte-prose" dangerouslySetInnerHTML={{ __html: safeHtml }} />
}
