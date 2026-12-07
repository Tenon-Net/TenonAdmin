// 富文本 HTML 消毒与空值归一（独立自包含，使用 dompurify 阻止 XSS 与危险协议）。
import DOMPurify from 'dompurify'

const SAFE_LINK_RE = /^(?:https?:\/\/|mailto:|\/(?![/\\]))/i
const SAFE_IMAGE_RE = /^(?:https?:\/\/|\/(?![/\\]))/i

const ALLOWED_TAGS = [
  'p', 'br', 'strong', 'b', 'em', 'i', 'u', 's', 'del', 'code', 'pre',
  'h1', 'h2', 'h3', 'h4', 'h5', 'h6',
  'ul', 'ol', 'li', 'blockquote', 'hr', 'a', 'img', 'span',
]

const ALLOWED_ATTR = ['href', 'target', 'rel', 'src', 'alt', 'title', 'width', 'height', 'start']

const ALLOWED_TAG_SET = new Set(ALLOWED_TAGS.map((t) => t.toUpperCase()))
const ALLOWED_ATTR_SET = new Set(ALLOWED_ATTR.map((a) => a.toLowerCase()))
const DROP_WITH_CONTENT_TAGS = new Set([
  'SCRIPT', 'STYLE', 'IFRAME', 'OBJECT', 'EMBED', 'SVG', 'MATH',
  'TEMPLATE', 'NOSCRIPT', 'TEXTAREA', 'TITLE', 'XMP', 'FORM',
])

let domPurifyHealthy: boolean | null = null
function canUseDomPurify(): boolean {
  if (domPurifyHealthy !== null) return domPurifyHealthy
  try {
    domPurifyHealthy =
      typeof DOMPurify?.sanitize === 'function' &&
      DOMPurify.sanitize('<p>ok</p><script>bad</script>', { ALLOWED_TAGS: ['p'] }) === '<p>ok</p>'
  } catch {
    domPurifyHealthy = false
  }
  return domPurifyHealthy
}

/** 暴露当前运行时是否启用 DOMPurify 主路径（真实浏览器应为 true，用于 E2E 实证）。 */
export function isDomPurifyActive(): boolean {
  return canUseDomPurify()
}

function hasControlOrWhitespace(input: string): boolean {
  for (let i = 0; i < input.length; i++) {
    const code = input.charCodeAt(i)
    if (code <= 32 || code === 127) return true
  }
  return false
}

/** 校验链接 URL 是否属于安全的 http(s)、mailto 或站内相对路径（拒绝控制字符/空白混淆与危险协议）。 */
export function isSafeLinkUrl(url: string | null | undefined): boolean {
  const trimmed = (url ?? '').trim()
  if (!trimmed || hasControlOrWhitespace(trimmed)) return false
  return SAFE_LINK_RE.test(trimmed)
}

/** 校验图片地址是否为 http(s) 或站内签名直链（/api/...），拒绝空白混淆与危险协议。 */
export function isSafeImageUrl(url: string | null | undefined): boolean {
  const trimmed = (url ?? '').trim()
  if (!trimmed || hasControlOrWhitespace(trimmed)) return false
  return SAFE_IMAGE_RE.test(trimmed)
}

function sanitizeDomTree(root: Element): void {
  const children = Array.from(root.children)
  for (const el of children) {
    const tag = el.tagName.toUpperCase()
    if (DROP_WITH_CONTENT_TAGS.has(tag)) {
      el.remove()
      continue
    }
    sanitizeDomTree(el)
    if (!ALLOWED_TAG_SET.has(tag)) {
      const parent = el.parentNode
      if (parent) {
        while (el.firstChild) {
          parent.insertBefore(el.firstChild, el)
        }
        el.remove()
      }
      continue
    }
    for (const attr of Array.from(el.attributes)) {
      const name = attr.name.toLowerCase()
      if (!ALLOWED_ATTR_SET.has(name) || name.startsWith('on')) {
        el.removeAttribute(attr.name)
      }
    }
    if (tag === 'A') {
      const href = el.getAttribute('href')
      if (!isSafeLinkUrl(href)) {
        el.removeAttribute('href')
      }
      const target = (el.getAttribute('target') ?? '').trim().toLowerCase()
      if (target === '_blank') {
        el.setAttribute('target', '_blank')
        el.setAttribute('rel', 'noopener noreferrer')
      } else {
        el.removeAttribute('target')
      }
    }
    if (tag === 'IMG') {
      const src = el.getAttribute('src')
      if (!isSafeImageUrl(src)) {
        el.remove()
        continue
      }
      for (const dim of ['width', 'height'] as const) {
        if (el.hasAttribute(dim)) {
          const rawDim = (el.getAttribute(dim) ?? '').trim()
          if (/^\d+$/.test(rawDim)) {
            el.setAttribute(dim, rawDim)
          } else {
            el.removeAttribute(dim)
          }
        }
      }
    } else {
      if (el.hasAttribute('width')) el.removeAttribute('width')
      if (el.hasAttribute('height')) el.removeAttribute('height')
    }
    if (tag === 'OL') {
      const start = (el.getAttribute('start') ?? '').trim()
      if (!/^-?\d+$/.test(start)) {
        el.removeAttribute('start')
      } else {
        el.setAttribute('start', start)
      }
    } else if (el.hasAttribute('start')) {
      el.removeAttribute('start')
    }
  }
}

/** 对富文本 HTML 执行严格白名单消毒，清除脚本、事件属性及危险协议链接；无消毒引擎时 fail-closed 返回空串。 */
export function sanitizeRichHtml(html: string | null | undefined): string {
  const raw = (html ?? '').trim()
  if (!raw) return ''
  const hasPurify = canUseDomPurify()
  const hasDomParser = typeof DOMParser !== 'undefined'
  if (!hasPurify && !hasDomParser) {
    return ''
  }
  const clean = hasPurify
    ? DOMPurify.sanitize(raw, {
        ALLOWED_TAGS,
        ALLOWED_ATTR,
        ADD_URI_SAFE_ATTR: ['target', 'rel', 'width', 'height', 'start'],
        ALLOW_DATA_ATTR: false,
        ALLOWED_URI_REGEXP: /^(?:(?:https?|mailto):|\/(?![/\\]))/i,
      })
    : raw
  if (hasDomParser) {
    const doc = new DOMParser().parseFromString(clean, 'text/html')
    sanitizeDomTree(doc.body)
    return doc.body.innerHTML
  }
  return clean
}

/** 把仅含空段落/换行/空白的编辑器 HTML 归一为空字符串，便于表单必填校验。 */
export function normalizeRichHtml(html: string | null | undefined): string {
  const clean = sanitizeRichHtml(html)
  if (!clean) return ''
  if (/<img\b|<hr\b/i.test(clean)) return clean
  const plainText = clean
    .replace(/<[^>]+>/g, '')
    .replace(/&nbsp;/gi, ' ')
    .trim()
  return plainText ? clean : ''
}
