import { describe, expect, it, vi } from 'vitest'
import { ApiError, integrationCatalogApi, normalizeKeyIdInput } from '@/api'
import { client } from '@/api/client'
import { translateError } from '@/utils/error'
import { snapshotPermissionList } from '../shared'

describe('integration frontend utilities (Vue)', () => {
  it('interpolates backend error args into localized messages', () => {
    const errLimit = new ApiError(49015, 'error.code.49015', { max: 5 })
    expect(translateError(errLimit)).toContain('5')
    expect(translateError(errLimit)).not.toContain('error.code.')

    const errOverlap = new ApiError(49018, 'error.code.49018', { max: 720 })
    expect(translateError(errOverlap)).toContain('720')
    expect(translateError(errOverlap)).not.toContain('error.code.')

    const errVersion = new ApiError(49022, 'error.code.49022', { version: 'v9' })
    expect(translateError(errVersion)).toContain('v9')
    expect(translateError(errVersion)).not.toContain('error.code.')
  })

  it('normalizes pasted full or masked api keys to bare keyId', () => {
    expect(normalizeKeyIdInput('')).toBeUndefined()
    expect(normalizeKeyIdInput('   ')).toBeUndefined()
    expect(normalizeKeyIdInput('0123456789abcdef')).toBe('0123456789abcdef')
    expect(normalizeKeyIdInput('tna_0123456789abcdef.****')).toBe('0123456789abcdef')
    expect(normalizeKeyIdInput('  tna_0123456789abcdef.secretPartHere  ')).toBe('0123456789abcdef')
  })

  it('detects dirty grants when only stale permissions exist so save clears them', () => {
    const rawFromServer = ['GET:/api/open/v1/whoami', 'GET:/api/open/v1/removed']
    const stale = ['GET:/api/open/v1/removed']
    const checked = rawFromServer.filter((p) => !stale.includes(p))
    expect(snapshotPermissionList(checked)).not.toBe(snapshotPermissionList(rawFromServer))
    expect(snapshotPermissionList(checked)).toBe(snapshotPermissionList(['GET:/api/open/v1/whoami']))
  })

  it('handles non-JSON and error-envelope responses safely in openApiDocument', async () => {
    const getSpy = vi.spyOn(client, 'GET')
    try {
      // 1) 业务错误信封抛 ApiError 且带 args
      getSpy.mockResolvedValueOnce({
        data: new Blob([JSON.stringify({ code: 49022, msgKey: 'error.code.49022', args: { version: 'v9' } })]),
        error: undefined,
        response: new Response(null, { status: 200 }),
      } as never)
      await expect(integrationCatalogApi.openApiDocument('v9')).rejects.toMatchObject({ code: 49022 })

      // 2) 非 JSON 文本不抛 SyntaxError,原样返回 Blob
      getSpy.mockResolvedValueOnce({
        data: new Blob(['not-json-content']),
        error: undefined,
        response: new Response(null, { status: 200 }),
      } as never)
      const blob = await integrationCatalogApi.openApiDocument('v1')
      expect(await blob.text()).toBe('not-json-content')
    } finally {
      getSpy.mockRestore()
    }
  })
})
