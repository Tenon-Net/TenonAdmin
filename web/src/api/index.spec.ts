import { describe, it, expect, expectTypeOf } from 'vitest'
import { unwrap, toPage, ApiError, fileDownloadHttpError, fileDownloadJsonError, orgApi, recycleApi, type RecycleBinItem } from './index'
import type { ApiId } from '@/types/api'

it('回收站和机构复制支持字符串形式的大整数编号', () => {
  expectTypeOf<RecycleBinItem['id']>().toEqualTypeOf<ApiId>()
  expectTypeOf<RecycleBinItem['deletedBy']>().toEqualTypeOf<ApiId | null>()
  expectTypeOf(recycleApi.restore).parameter(1).toEqualTypeOf<ApiId>()
  expectTypeOf(recycleApi.purge).parameter(1).toEqualTypeOf<ApiId>()
  expectTypeOf(orgApi.copy).returns.resolves.toEqualTypeOf<ApiId>()
})

// 零 mock:直接手工构造 openapi-fetch 返回形状 { data, error, response },测 unwrap 的分支覆盖。
describe('unwrap', () => {
  it('2xx 信封 code 0 → 返回 data.data', () => {
    const res = {
      data: { code: 0, data: { foo: 'bar' } },
      error: undefined,
      response: new Response(null, { status: 200 }),
    }
    expect(unwrap(res)).toEqual({ foo: 'bar' })
  })

  it('2xx code≠0 → 抛 ApiError 且 code/msgKey/args 透传', () => {
    const res = {
      data: { code: 40001, msgKey: 'error.auth.passwordWrong', args: { a: 1 }, message: 'bad' },
      error: undefined,
      response: new Response(null, { status: 200 }),
    }
    expect(() => unwrap(res)).toThrow(ApiError)
    try {
      unwrap(res)
      expect.unreachable()
    } catch (e) {
      const err = e as ApiError
      expect(err.code).toBe(40001)
      expect(err.msgKey).toBe('error.auth.passwordWrong')
      expect(err.args).toEqual({ a: 1 })
    }
  })

  it('非 2xx 且 error 带 code(如 401 信封)→ ApiError 用业务 code', () => {
    const res = {
      data: undefined,
      error: { code: 40006, msgKey: 'error.auth.tokenInvalid' },
      response: new Response(null, { status: 401 }),
    }
    try {
      unwrap(res)
      expect.unreachable()
    } catch (e) {
      const err = e as ApiError
      expect(err.code).toBe(40006)
      expect(err.msgKey).toBe('error.auth.tokenInvalid')
    }
  })

  it('非 2xx ProblemDetails(无 code)→ ApiError(response.status),message 取 title ?? detail ?? statusText', () => {
    // title 优先于 detail
    const withTitle = {
      data: undefined,
      error: { title: 'Bad Request', detail: 'field invalid' },
      response: new Response(null, { status: 400, statusText: 'Bad Request' }),
    }
    try {
      unwrap(withTitle)
      expect.unreachable()
    } catch (e) {
      const err = e as ApiError
      expect(err.code).toBe(400)
      expect(err.message).toBe('Bad Request')
    }

    // 无 title 时退回 detail
    const detailOnly = {
      data: undefined,
      error: { detail: 'field invalid' },
      response: new Response(null, { status: 422 }),
    }
    try {
      unwrap(detailOnly)
      expect.unreachable()
    } catch (e) {
      const err = e as ApiError
      expect(err.code).toBe(422)
      expect(err.message).toBe('field invalid')
    }
  })

  it.each([undefined, null, {}, { data: null }])('拒绝畸形成功信封: %j', (data) => {
    expect(() => unwrap({ data, response: new Response(null, { status: 200 }) })).toThrow('Malformed API response')
  })

  it('拒绝畸形分页数据', () => {
    expect(() => toPage({
      data: { code: 0, data: { items: null, total: '1' } },
      response: new Response(null, { status: 200 }),
    })).toThrow('Malformed paged API response')
    expect(() => toPage({
      data: { code: 0 },
      response: new Response(null, { status: 200 }),
    })).toThrow('Malformed paged API response')
  })
})

describe('file download errors', () => {
  it('keeps the business code on a 403 envelope instead of collapsing to HTTP status', () => {
    const err = fileDownloadHttpError(
      new Response(null, { status: 403, statusText: 'Forbidden' }),
      { code: 41001, msgKey: 'error.perm.denied', message: 'denied' },
    )
    expect(err).toBeInstanceOf(ApiError)
    expect(err.code).toBe(41001)
    expect(err.msgKey).toBe('error.perm.denied')
  })

  it('reads a 200 JSON envelope as a business failure and ignores real file text', () => {
    const missing = fileDownloadJsonError('{"code":44004,"msgKey":"error.file.notFound"}')
    expect(missing?.code).toBe(44004)
    expect(missing?.msgKey).toBe('error.file.notFound')
    expect(fileDownloadJsonError('not-json')).toBeNull()
    expect(fileDownloadJsonError('{"code":0}')).toBeNull()
  })
})
