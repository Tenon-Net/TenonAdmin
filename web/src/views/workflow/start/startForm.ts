// 摘要变量的键值行 ↔ variablesJson 纯函数（供发起页与退回重提复用）。
export interface WfVarRow {
  key?: string
  value?: string
}

/** 十进制文本规范形：去整数前导零、去小数尾零，并把所有负零归一为 0。 */
function canonicalDecimal(value: string): string {
  const negative = value.startsWith('-')
  const unsigned = negative ? value.slice(1) : value
  const [integerPart, fractionPart] = unsigned.split('.')
  const integer = integerPart!.replace(/^0+(?=\d)/, '')
  const fraction = fractionPart?.replace(/0+$/, '') ?? ''
  const magnitude = fraction ? `${integer}.${fraction}` : integer
  return negative && magnitude !== '0' ? `-${magnitude}` : magnitude
}

/** 'true'/'false' → 布尔；仅当 JSON number 的可见文本无精度损失时才转数字。 */
export function coerceVarValue(raw: string | undefined): unknown {
  const s = (raw ?? '').trim()
  if (s === '') return ''
  if (s === 'true') return true
  if (s === 'false') return false
  if (/^-?\d+(?:\.\d+)?$/.test(s)) {
    const canonical = canonicalDecimal(s)
    const value = Number(s)
    if (!Number.isFinite(value) || String(value) !== canonical) return raw
    if (canonical === '0') return 0
    return canonical.includes('.') || Number.isSafeInteger(value) ? value : raw
  }
  return raw
}

/** 无有效键则返回 null（后端把 null 当"没有摘要变量"，空对象会被当成一份空变量集）。 */
export function serializeVars(rows: readonly WfVarRow[]): string | null {
  const obj: Record<string, unknown> = Object.create(null) as Record<string, unknown>
  for (const row of rows) {
    const k = (row?.key ?? '').trim()
    if (!k || k === '__proto__') continue
    obj[k] = coerceVarValue(row?.value)
  }
  return Object.keys(obj).length ? JSON.stringify(obj) : null
}

/** 将现有 variablesJson 还原为键值行；空或非对象时给出一行空行方便直接输入。 */
export function parseVarRows(json: string | null | undefined): { key: string; value: string }[] {
  if (!json?.trim()) return [{ key: '', value: '' }]
  try {
    const parsed: unknown = JSON.parse(json)
    if (parsed && typeof parsed === 'object' && !Array.isArray(parsed)) {
      const entries = Object.entries(parsed as Record<string, unknown>)
      if (entries.length > 0) {
        return entries.map(([key, val]) => ({
          key,
          value: val == null ? '' : typeof val === 'string' ? val : JSON.stringify(val),
        }))
      }
    }
  } catch {
    // 非对象 JSON 保持原载荷，仅当用户主动编辑键值行时再覆盖。
  }
  return [{ key: '', value: '' }]
}
