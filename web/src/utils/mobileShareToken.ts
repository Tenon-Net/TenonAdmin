/**
 * 移动端免登分享审批令牌提取与地址栏早期清理工具（Issue #101）。
 * 优先从 URL Fragment（#t=）读取，同时向下兼容历史 /m/approve/:token 与 ?t= 链接；
 * 仅在 /m/approve 路由下生效，避免误扫业务页 hash/query。
 */
export const MOBILE_APPROVE_ROUTE_PATH = '/m/approve'
export const MOBILE_TOKEN_STORAGE_KEY = 'tenon_wf_mobile_token'

// 仅在 sessionStorage 不可用（抛异常）时兜底存放，成功写入时立即清空避免跨用例污染。
let fallbackCapturedToken = ''

function safeDecode(raw: string): string {
  try {
    return decodeURIComponent(raw).trim()
  } catch {
    return raw.trim()
  }
}

export function extractMobileShareTokenFromHash(hash: string): string {
  if (!hash) return ''
  const match = hash.match(/(?:^|[#&?])t=([^&]+)/)
  return match?.[1] ? safeDecode(match[1]) : ''
}

function extractTokenFromSearch(search: string): string {
  if (!search) return ''
  const match = search.match(/(?:^|[?&])t=([^&]+)/)
  return match?.[1] ? safeDecode(match[1]) : ''
}

function isMobileApprovePath(pathname: string): boolean {
  return pathname === MOBILE_APPROVE_ROUTE_PATH || pathname.startsWith(`${MOBILE_APPROVE_ROUTE_PATH}/`)
}

export function extractMobileShareTokenFromLocation(
  pathname: string,
  search: string,
  hash: string,
): string {
  if (!isMobileApprovePath(pathname)) return ''

  const fromHash = extractMobileShareTokenFromHash(hash)
  if (fromHash) return fromHash

  const rest = pathname.slice(MOBILE_APPROVE_ROUTE_PATH.length)
  if (rest.startsWith('/') && rest.length > 1) {
    const segment = rest.slice(1)
    if (!segment.includes('/')) {
      const fromPath = safeDecode(segment)
      if (fromPath) return fromPath
    }
  }

  return extractTokenFromSearch(search)
}

export function persistMobileShareToken(rawToken: string, win?: Window): void {
  const trimmed = rawToken.trim()
  if (!trimmed) return

  const targetWin = win ?? (typeof window !== 'undefined' ? window : undefined)
  try {
    const storage = targetWin?.sessionStorage
    if (!storage) {
      fallbackCapturedToken = trimmed
    } else {
      storage.setItem(MOBILE_TOKEN_STORAGE_KEY, trimmed)
      fallbackCapturedToken = ''
    }
  } catch {
    fallbackCapturedToken = trimmed
  }

  if (targetWin && typeof targetWin.history?.replaceState === 'function') {
    targetWin.history.replaceState(null, '', MOBILE_APPROVE_ROUTE_PATH)
  }
}

export function captureMobileShareTokenFromWindow(win?: Window): string {
  const targetWin = win ?? (typeof window !== 'undefined' ? window : undefined)
  const location = targetWin?.location
  if (!location) return ''

  const found = extractMobileShareTokenFromLocation(
    location.pathname,
    location.search,
    location.hash,
  )
  if (!found) return ''

  persistMobileShareToken(found, targetWin)
  return found
}

export function readStoredMobileShareToken(win?: Window): string {
  const targetWin = win ?? (typeof window !== 'undefined' ? window : undefined)
  try {
    const value = targetWin?.sessionStorage.getItem(MOBILE_TOKEN_STORAGE_KEY)?.trim()
    if (value) return value
  } catch {
    // 受限隐私模式下回退内存变量。
  }
  return fallbackCapturedToken
}
