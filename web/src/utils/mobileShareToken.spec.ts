import { afterEach, describe, expect, it, vi } from 'vitest'
import {
  MOBILE_APPROVE_ROUTE_PATH,
  MOBILE_TOKEN_STORAGE_KEY,
  captureMobileShareTokenFromWindow,
  extractMobileShareTokenFromLocation,
  persistMobileShareToken,
  readStoredMobileShareToken,
} from './mobileShareToken'

afterEach(() => {
  vi.restoreAllMocks()
  sessionStorage.clear()
  window.history.replaceState(null, '', '/')
})

describe('mobileShareToken', () => {
  it('优先从 #t= fragment 提取令牌并保留编码后的 + 号', () => {
    window.history.replaceState(null, '', '/m/approve#t=abc%2Bdef')
    const replaceSpy = vi.spyOn(window.history, 'replaceState')

    const captured = captureMobileShareTokenFromWindow()
    expect(captured).toBe('abc+def')
    expect(sessionStorage.getItem(MOBILE_TOKEN_STORAGE_KEY)).toBe('abc+def')
    expect(replaceSpy).toHaveBeenCalledWith(null, '', MOBILE_APPROVE_ROUTE_PATH)
    expect(window.location.pathname).toBe(MOBILE_APPROVE_ROUTE_PATH)
    expect(window.location.hash).toBe('')
  })

  it('兼容历史 /m/approve/:token 路径形式', () => {
    window.history.replaceState(null, '', '/m/approve/legacy-token-123')
    expect(captureMobileShareTokenFromWindow()).toBe('legacy-token-123')
    expect(sessionStorage.getItem(MOBILE_TOKEN_STORAGE_KEY)).toBe('legacy-token-123')
    expect(window.location.pathname).toBe(MOBILE_APPROVE_ROUTE_PATH)
  })

  it('兼容历史 ?t= 查询参数形式', () => {
    window.history.replaceState(null, '', '/m/approve?t=query-token-456')
    expect(captureMobileShareTokenFromWindow()).toBe('query-token-456')
    expect(sessionStorage.getItem(MOBILE_TOKEN_STORAGE_KEY)).toBe('query-token-456')
    expect(window.location.search).toBe('')
  })

  it('刷新干净的 /m/approve 页面时不会清空会话内令牌', () => {
    sessionStorage.setItem(MOBILE_TOKEN_STORAGE_KEY, 'existing-session-token')
    window.history.replaceState(null, '', '/m/approve')

    expect(captureMobileShareTokenFromWindow()).toBe('')
    expect(readStoredMobileShareToken()).toBe('existing-session-token')
  })

  it('忽略无关业务路由和类似前缀路径', () => {
    expect(extractMobileShareTokenFromLocation('/workflow/todo', '?t=a', '#t=b')).toBe('')
    expect(extractMobileShareTokenFromLocation('/m/approved', '', '#t=b')).toBe('')
    expect(extractMobileShareTokenFromLocation('/m/approve/a/b', '', '')).toBe('')
  })

  it('sessionStorage 写入异常时仍可通过内存兜底读取', () => {
    const setItemSpy = vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new DOMException('blocked', 'SecurityError')
    })
    window.history.replaceState(null, '', '/m/approve#t=mem-only-token')

    try {
      expect(captureMobileShareTokenFromWindow()).toBe('mem-only-token')
      expect(readStoredMobileShareToken()).toBe('mem-only-token')
      expect(window.location.hash).toBe('')
    } finally {
      setItemSpy.mockRestore()
      persistMobileShareToken('cleanup')
      sessionStorage.clear()
    }
  })
})
