import { describe, expect, it } from 'vitest'
import { maskText } from './maskText'

describe('maskText', () => {
  it('空值与空白处理', () => {
    expect(maskText(null, 'phone')).toBe('')
    expect(maskText(undefined, 'email')).toBe('')
    expect(maskText('', 'generic')).toBe('')
    expect(maskText('   ', 'generic')).toBe('   ')
  })

  it('手机号各长度区间脱敏', () => {
    expect(maskText('13800138000', 'phone')).toBe('138****8000')
    expect(maskText('1234567', 'phone')).toBe('12****67')
    expect(maskText('123', 'phone')).toBe('1****')
    expect(maskText('9', 'phone')).toBe('*')
  })

  it('邮箱脱敏（含非法格式回落）', () => {
    expect(maskText('alice@example.com', 'email')).toBe('al***@example.com')
    expect(maskText('ab@example.com', 'email')).toBe('a*@example.com')
    expect(maskText('a@example.com', 'email')).toBe('*@example.com')
    expect(maskText('no-domain', 'email')).toBe('no****in')
  })

  it('身份证、银行卡、姓名（含代理对字符）与通用脱敏', () => {
    expect(maskText('11010119900101123X', 'idCard')).toBe('110***********123X')
    expect(maskText('6222020200000123', 'bankCard')).toBe('6222****0123')
    expect(maskText('张三', 'name')).toBe('张*')
    expect(maskText('欧阳娜', 'name')).toBe('欧*娜')
    expect(maskText('𠀀三丰', 'name')).toBe('𠀀*丰')
    expect(maskText('secret', 'generic')).toBe('se****et')
  })
})
