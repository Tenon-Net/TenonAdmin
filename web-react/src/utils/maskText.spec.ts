import { describe, expect, it } from 'vitest'
import { maskText } from './maskText'

describe('maskText', () => {
  it('handles empty and whitespace strings', () => {
    expect(maskText(null, 'phone')).toBe('')
    expect(maskText(undefined, 'email')).toBe('')
    expect(maskText('', 'generic')).toBe('')
    expect(maskText('   ', 'generic')).toBe('   ')
  })

  it('masks phones across length buckets', () => {
    expect(maskText('13800138000', 'phone')).toBe('138****8000')
    expect(maskText('1234567', 'phone')).toBe('12****67')
    expect(maskText('123', 'phone')).toBe('1****')
    expect(maskText('9', 'phone')).toBe('*')
  })

  it('masks emails and falls back for non-standard inputs', () => {
    expect(maskText('alice@example.com', 'email')).toBe('al***@example.com')
    expect(maskText('ab@example.com', 'email')).toBe('a*@example.com')
    expect(maskText('a@example.com', 'email')).toBe('*@example.com')
    expect(maskText('no-domain', 'email')).toBe('no****in')
  })

  it('masks id cards, bank cards, Unicode names, and generic strings', () => {
    expect(maskText('11010119900101123X', 'idCard')).toBe('110***********123X')
    expect(maskText('6222020200000123', 'bankCard')).toBe('6222****0123')
    expect(maskText('张三', 'name')).toBe('张*')
    expect(maskText('欧阳娜', 'name')).toBe('欧*娜')
    expect(maskText('𠀀三丰', 'name')).toBe('𠀀*丰')
    expect(maskText('secret', 'generic')).toBe('se****et')
  })
})
