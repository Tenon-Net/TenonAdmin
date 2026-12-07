import { describe, expect, it } from 'vitest'
import { isSafeImageUrl, isSafeLinkUrl, normalizeRichHtml, sanitizeRichHtml } from './sanitizeHtml'

describe('sanitizeHtml', () => {
  it('校验链接与图片 URL 协议安全边界（含空白/控制字符混淆）', () => {
    expect(isSafeLinkUrl('https://example.com/a')).toBe(true)
    expect(isSafeLinkUrl('http://localhost:5100/docs')).toBe(true)
    expect(isSafeLinkUrl('mailto:test@example.com')).toBe(true)
    expect(isSafeLinkUrl('/api/v1/sys/file/1/view?sig=abc')).toBe(true)

    expect(isSafeLinkUrl('javascript:alert(1)')).toBe(false)
    expect(isSafeLinkUrl('java\tscript:alert(1)')).toBe(false)
    expect(isSafeLinkUrl('h t t p s : //example.com')).toBe(false)
    expect(isSafeLinkUrl('data:text/html,<script>alert(1)</script>')).toBe(false)
    expect(isSafeLinkUrl('//evil.com/phish')).toBe(false)
    expect(isSafeLinkUrl('/\\evil.com/phish')).toBe(false)

    expect(isSafeImageUrl('/api/v1/sys/file/1/view?sig=abc')).toBe(true)
    expect(isSafeImageUrl('https://cdn.example.com/a.png')).toBe(true)
    expect(isSafeImageUrl('data:image/png;base64,AAA')).toBe(false)
    expect(isSafeImageUrl('DATA:image/svg+xml,<svg/>')).toBe(false)
    expect(isSafeImageUrl('/\\evil.com/a.png')).toBe(false)
    expect(isSafeImageUrl('h t t p s : //cdn.example.com/a.png')).toBe(false)
  })

  it('清除危险标签、事件属性与恶意协议，规范 target 并补全 _blank rel', () => {
    const dirty = [
      '<p onclick="alert(1)">Hello <strong>World</strong></p>',
      '<script>alert(2)</script>',
      '<a href="javascript:alert(3)" target="_BLANK">bad</a>',
      '<a href="/\\evil.com">backslash</a>',
      '<a href="https://tenon.dev" target="_BLANK">good</a>',
      '<a href="https://tenon.dev" target="evilFrame">frame</a>',
      '<img src="DATA:image/svg+xml,<svg onload=alert(1)>">',
      '<img src="/api/v1/sys/file/2/view?sig=xyz" alt="ok">',
    ].join('')

    const clean = sanitizeRichHtml(dirty)
    expect(clean).not.toContain('<script')
    expect(clean).not.toContain('onclick')
    expect(clean).not.toContain('javascript:')
    expect(clean).not.toContain('evil.com')
    expect(clean).not.toContain('DATA:image')
    expect(clean).not.toContain('evilFrame')
    expect(clean).toContain('<strong>World</strong>')
    expect(clean).toContain('target="_blank"')
    expect(clean).toContain('rel="noopener noreferrer"')
    expect(clean).toContain('/api/v1/sys/file/2/view?sig=xyz')
  })

  it('normalizeRichHtml 把空段落与纯空白归一为空串，保留含图/分割线内容', () => {
    expect(normalizeRichHtml(null)).toBe('')
    expect(normalizeRichHtml('<p></p>')).toBe('')
    expect(normalizeRichHtml('<p><br></p>')).toBe('')
    expect(normalizeRichHtml('<p>   &nbsp; </p>')).toBe('')
    expect(normalizeRichHtml('<p>正文</p>')).toContain('正文')
    expect(normalizeRichHtml('<p><img src="/api/v1/sys/file/1/view?sig=1"></p>')).toContain('<img')
  })

  it('仅在 <ol> 上保留合法整数 start 编号，仅在 <img> 上保留合法整数尺寸', () => {
    const clean = sanitizeRichHtml(
      '<ol start="3"><li>第三项</li></ol><ol start="abc"><li>默认</li></ol><p start="9" width="200">段落</p><img src="/api/v1/sys/file/2/view?sig=ok" width="120" height="80">',
    )
    expect(clean).toContain('<ol start="3">')
    expect(clean).not.toContain('start="abc"')
    expect(clean).not.toContain('start="9"')
    expect(clean).toContain('width="120"')
    expect(clean).not.toContain('width="200"')
  })
})
