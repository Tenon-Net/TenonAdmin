/**
 * 前端展示脱敏类别（与后端 TenonAdmin.Core.SensitiveMaskKind 规则对齐）。
 */
export type SensitiveMaskKind = 'phone' | 'email' | 'idCard' | 'bankCard' | 'name' | 'generic'

function toCodePoints(text: string): string[] {
  return Array.from(text)
}

function maskGeneric(text: string): string {
  const chars = toCodePoints(text)
  if (chars.length <= 1) return '*'
  if (chars.length === 2) return `${chars[0]}*`
  if (chars.length <= 5) return `${chars[0]}***${chars[chars.length - 1]}`
  return `${chars.slice(0, 2).join('')}****${chars.slice(-2).join('')}`
}

function maskPhone(text: string): string {
  const chars = toCodePoints(text)
  if (chars.length >= 8) return `${chars.slice(0, 3).join('')}****${chars.slice(-4).join('')}`
  if (chars.length >= 5) return `${chars.slice(0, 2).join('')}****${chars.slice(-2).join('')}`
  if (chars.length >= 2) return `${chars[0]}****`
  return '*'
}

function maskEmail(text: string): string {
  const at = text.indexOf('@')
  if (at <= 0 || at === text.length - 1) return maskGeneric(text)
  const localChars = toCodePoints(text.slice(0, at))
  const domain = text.slice(at)
  if (localChars.length <= 1) return `*${domain}`
  if (localChars.length === 2) return `${localChars[0]}*${domain}`
  return `${localChars[0]}${localChars[1]}***${domain}`
}

function maskIdCard(text: string): string {
  const chars = toCodePoints(text)
  if (chars.length < 10) return maskGeneric(text)
  return `${chars.slice(0, 3).join('')}${'*'.repeat(Math.max(4, chars.length - 7))}${chars.slice(-4).join('')}`
}

function maskBankCard(text: string): string {
  const chars = toCodePoints(text)
  if (chars.length < 10) return maskGeneric(text)
  return `${chars.slice(0, 4).join('')}****${chars.slice(-4).join('')}`
}

function maskName(text: string): string {
  const chars = toCodePoints(text)
  if (chars.length <= 1) return '*'
  if (chars.length === 2) return `${chars[0]}*`
  return `${chars[0]}${'*'.repeat(chars.length - 2)}${chars[chars.length - 1]}`
}

/**
 * 按敏感类别格式化展示文本；null/undefined 返回空串，纯空白文本原样保留。
 */
export function maskText(value: string | null | undefined, kind: SensitiveMaskKind = 'generic'): string {
  if (value == null) return ''
  if (value.trim().length === 0) return value
  const trimmed = value.trim()
  switch (kind) {
    case 'phone':
      return maskPhone(trimmed)
    case 'email':
      return maskEmail(trimmed)
    case 'idCard':
      return maskIdCard(trimmed)
    case 'bankCard':
      return maskBankCard(trimmed)
    case 'name':
      return maskName(trimmed)
    default:
      return maskGeneric(trimmed)
  }
}
