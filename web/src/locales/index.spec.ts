import { describe, expect, it, vi } from 'vitest'
import { readPersistedLocale, withExt } from './index'
import zhCN from './zh-CN'
import enUS from './en-US'

const mod = (keys: Record<string, unknown>) => ({ default: keys })

describe('withExt', () => {
  // 形状照内置真实结构:error 是嵌套语义键(后端 msgKey = error.dict.typeNotFound),不是扁平数字码。
  const base = {
    user: { title: '用户', name: '姓名' },
    error: {
      _fallback: '操作失败',
      auth: { passwordWrong: '账号或密码错误', captchaExpired: '验证码已过期' },
    },
  }

  it('无 ext 文件时原样返回', () => {
    expect(withExt(base, {}, 'zh-CN')).toEqual(base)
  })

  it('新命名空间按文件名并入', () => {
    const out = withExt(base, { './ext/zh-CN/sampleDoc.ts': mod({ title: '标题' }) }, 'zh-CN')
    expect(out.sampleDoc).toEqual({ title: '标题' })
    expect(out.user).toEqual(base.user)
  })

  // 消费者给自己的错误码加文案是文档里明写的常规操作,写法是嵌套的 { doc: { titleDuplicated } }
  // ——必须并进内置 error,不能把 _fallback / auth 顶掉。
  it('自定义错误码并入内置 error,内置键存活', () => {
    const out = withExt(base, { './ext/zh-CN/error.ts': mod({ doc: { titleDuplicated: '文档标题重复' } }) }, 'zh-CN')
    expect(out.error).toEqual({
      _fallback: '操作失败',
      auth: { passwordWrong: '账号或密码错误', captchaExpired: '验证码已过期' },
      doc: { titleDuplicated: '文档标题重复' },
    })
  })

  // 深层覆写:改写内置一条错误文案,不能连坐同一子树的其他键(浅合并会在这里静默抹掉 captchaExpired)。
  it('深层覆写只动那一个键,兄弟键不连坐', () => {
    const out = withExt(base, { './ext/zh-CN/error.ts': mod({ auth: { passwordWrong: '账号或密码不正确' } }) }, 'zh-CN')
    expect(out.error.auth).toEqual({ passwordWrong: '账号或密码不正确', captchaExpired: '验证码已过期' })
    expect(out.error._fallback).toBe('操作失败')
  })

  it('同键时 ext 覆盖内置', () => {
    const out = withExt(base, { './ext/zh-CN/user.ts': mod({ title: '员工' }) }, 'zh-CN')
    expect(out.user).toEqual({ title: '员工', name: '姓名' })
  })

  it('对象覆盖字符串时 ext 侧胜出,不炸', () => {
    const out = withExt(base, { './ext/zh-CN/user.ts': mod({ title: { a: 'x' } }) }, 'zh-CN')
    expect(out.user.title).toEqual({ a: 'x' })
  })

  it('只吃当前 locale 的文件', () => {
    const mods = {
      './ext/zh-CN/sampleDoc.ts': mod({ title: '标题' }),
      './ext/en-US/sampleDoc.ts': mod({ title: 'Title' }),
    }
    expect(withExt(base, mods, 'en-US').sampleDoc).toEqual({ title: 'Title' })
    expect(withExt(base, mods, 'zh-CN').sampleDoc).toEqual({ title: '标题' })
  })

  it('不修改传入的 base(含深层)', () => {
    withExt(base, { './ext/zh-CN/error.ts': mod({ auth: { passwordWrong: 'x' } }) }, 'zh-CN')
    expect(base.error.auth).toEqual({ passwordWrong: '账号或密码错误', captchaExpired: '验证码已过期' })
  })

  // 数组不是"普通对象",不能往下钻:isPlainObject 一旦漏掉 !Array.isArray(v),
  // ['a','b','c'] 与 ['x'] 会按下标逐项合并成 ['x','b','c'] —— 而上面 8 条一条都不红(实测)。
  // 反向 port 自 web-react/src/locales/index.spec.ts:73:deepMerge 两边逐字相同(自包含之后是有意重复),
  // 所以同一个失败模式两个模板都存在,用例也得各写一份。用行内 base,不碰上面共享的那个。
  it('数组不当作对象往下钻(否则会按下标逐项合并出四不像)', () => {
    const out = withExt({ m: { tags: ['a', 'b', 'c'] } }, { './ext/zh-CN/m.ts': mod({ tags: ['x'] }) }, 'zh-CN')
    expect(out.m).toEqual({ tags: ['x'] })
  })

  it('扩展文件忘写 export default 对象时跳过并点名告警,不炸整站', () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {})
    try {
      const bad = { './ext/zh-CN/oops.ts': { notDefault: { a: 1 } } as unknown as { default: Record<string, unknown> } }
      expect(() => withExt(base, bad, 'zh-CN')).not.toThrow()
      expect(withExt(base, bad, 'zh-CN')).toEqual(base)
      expect(warn.mock.calls.flat().join(' ')).toContain('./ext/zh-CN/oops.ts')
    } finally {
      warn.mockRestore()
    }
  })
})

describe('glob 接线与首帧语言读取', () => {
  const probe = import.meta.glob('./ext/**/*.md', { eager: true, query: '?raw' })
  it('ext/ 目录路径本身没写错', () => {
    expect(Object.keys(probe)).toContain('./ext/README.md')
  })

  it('readPersistedLocale 能安全解析持久化语言并在异常输入下回落 zh-CN', () => {
    const mem = (value: string | null) => ({ getItem: () => value })
    expect(readPersistedLocale(null)).toBe('zh-CN')
    expect(readPersistedLocale({} as Storage)).toBe('zh-CN')
    expect(readPersistedLocale(mem(null))).toBe('zh-CN')
    expect(readPersistedLocale(mem(JSON.stringify({ locale: 'en-US' })))).toBe('en-US')
    expect(readPersistedLocale(mem(JSON.stringify({ locale: 'fr-FR' })))).toBe('zh-CN')
    expect(readPersistedLocale(mem('{broken-json'))).toBe('zh-CN')
  })
})

function flattenMessages(obj: Record<string, unknown>, prefix = '', out: Record<string, unknown> = {}): Record<string, unknown> {
  for (const [k, v] of Object.entries(obj)) {
    const path = prefix ? `${prefix}.${k}` : k
    if (typeof v === 'object' && v !== null && !Array.isArray(v)) flattenMessages(v as Record<string, unknown>, path, out)
    else out[path] = v
  }
  return out
}

function extractPlaceholders(value: unknown): string[] {
  if (typeof value !== 'string') return []
  return [...new Set([...value.matchAll(/\{([a-zA-Z0-9_]+)\}/g)].map((m) => m[1]))].sort()
}

describe('内置中英词典对称性守卫', () => {
  it('zh-CN 与 en-US 的键集合、插值占位符完全一致且不含双花括号', () => {
    const zh = flattenMessages(zhCN as unknown as Record<string, unknown>)
    const en = flattenMessages(enUS as unknown as Record<string, unknown>)
    const zhKeys = Object.keys(zh).sort()
    const enKeys = Object.keys(en).sort()

    expect(zhKeys.filter((k) => !(k in en)), '仅在 zh-CN 出现的键').toEqual([])
    expect(enKeys.filter((k) => !(k in zh)), '仅在 en-US 出现的键').toEqual([])

    const phDiffs: string[] = []
    const doubleBraces: string[] = []
    for (const k of zhKeys) {
      if (typeof zh[k] === 'string' && /\{\{.*?\}\}/.test(zh[k])) doubleBraces.push(`zh-CN:${k}`)
      if (typeof en[k] === 'string' && /\{\{.*?\}\}/.test(en[k])) doubleBraces.push(`en-US:${k}`)
      const pZh = extractPlaceholders(zh[k]).join(',')
      const pEn = extractPlaceholders(en[k]).join(',')
      if (pZh !== pEn) phDiffs.push(`${k} (zh:[${pZh}] vs en:[${pEn}])`)
    }

    expect(doubleBraces, '不应混用 i18next 默认双花括号占位符').toEqual([])
    expect(phDiffs, '中英插值占位符名称不一致').toEqual([])
  })
})
