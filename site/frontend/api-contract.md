# Response Contract & Error Codes

Backend endpoints can return a business response envelope, an ASP.NET framework error (`ProblemDetails`), or a binary file stream. `web/src/api/index.ts` collapses those shapes behind `unwrap` and `ApiError`: successful calls return strongly typed data directly, and failures throw an error object that can be translated into Chinese or English.

## Response unwrapping: `unwrap` and `ApiError`

`npm run gen:api` generates only the type definitions in `src/api/schema.d.ts`; concrete API wrappers are organized by domain in `src/api/index.ts`. Each wrapper calls `client.GET/POST/PUT/DELETE(...)`, receives the `{ data, error, response }` result from `openapi-fetch`, and passes it to `unwrap<T>`:

```ts
export class ApiError extends Error {
  code: number
  msgKey?: string
  args?: Record<string, unknown>
}

export function unwrap<T>(res: { data?: unknown; error?: unknown; response: Response }): T {
  const { data, error, response } = res
  if (error !== undefined && error !== null) {
    const env = error as Envelope
    if (typeof env.code === 'number') {
      throw new ApiError(env.code, env.msgKey, env.args, env.message)
    }
    const pd = error as { title?: string; detail?: string }
    throw new ApiError(response.status, undefined, undefined, pd.title ?? pd.detail ?? response.statusText)
  }
  if (!data || typeof data !== 'object') throw malformedResponse(response)
  const env = data as Envelope
  if (typeof env.code !== 'number') throw malformedResponse(response)
  if (env.code !== 0) {
    throw new ApiError(env.code, env.msgKey, env.args, env.message)
  }
  return env.data as T
}
```

`unwrap` handles three response cases:

- **Business response envelope `Result<T>`**: Shaped as `{ code, msgKey, args, message, data }`. All normal business responses and business-level failures—such as 401 invalid token, 403 forbidden, 429 rate limit, or thrown business exceptions—use this envelope. When `code === 0`, `unwrap` returns `data`; otherwise it throws an `ApiError` carrying `code`, `msgKey`, and `args`.
- **Framework error `ProblemDetails`**: Shaped as `{ title, detail, ... }` with no numeric `code`. This occurs when ASP.NET rejects a request before business code runs, such as model-binding validation errors (400) or unhandled exceptions (500). `unwrap` builds an `ApiError` from the HTTP status code together with `title` or `detail`.
- **Malformed response**: If the body is not an object or lacks a numeric `code`, the live response no longer matches the API contract. `unwrap` throws `Malformed API response` immediately so views do not continue executing with `undefined`.

### File download responses

Binary endpoints such as Excel exports and file downloads do not return JSON envelopes, so they pass `parseAs: 'blob'` and go through `unwrapDownload`. Even when an export fails with HTTP 200 and a JSON error envelope (for instance, exceeding the row limit), `unwrapDownload` inspects `content-type` and the leading bytes of the payload to throw an `ApiError` instead of saving an error JSON file to disk.

### Standard usage in views

Inside page components, call API functions inside a standard `try / catch` block and pass caught errors to `translateError`:

```ts
import { userApi } from '@/api'
import { translateError } from '@/utils/error'

try {
  await userApi.remove(id)
} catch (err) {
  message.error(translateError(err))
}
```

::: tip Recommended layout for custom API modules in consumer projects
In projects built on top of the template, place custom business APIs in separate files (for example, `src/api/order.ts`), importing `client` from `@/api/client` and `unwrap`, `ApiError`, `pageParams`, and `toPage` from `@/api`. Keeping custom wrappers out of the built-in `src/api/index.ts` reduces merge conflicts when syncing upstream template updates.
:::

## Pagination helpers: `pageParams` and `toPage`

Two helpers eliminate repeated pagination field mapping across list endpoints:

```ts
export const pageParams = (p: { page: number; pageSize: number }) => ({
  Current: p.page,
  Size: p.pageSize,
})

export function toPage<T>(res: Parameters<typeof unwrap>[0]): { items: T[]; total: number } {
  const p = unwrap<PagedList<T>>(res)
  if (!p || typeof p !== 'object' || !Array.isArray(p.items) || typeof p.total !== 'number') {
    throw new ApiError(res.response.status, undefined, undefined, 'Malformed paged API response')
  }
  return { items: p.items, total: p.total }
}
```

- **Request conversion**: Maps frontend `{ page, pageSize }` options to the backend's PascalCase `{ Current, Size }` query fields. Spread `...pageParams(p)` alongside domain filters inside the typed query object.
- **Response conversion**: Unwraps the backend `PagedList<T>`, validates that `items` is an array and `total` is a number, and returns `{ items, total }`—the exact shape expected by ProTable's `fetcher`.

## 64-bit integer IDs: `ApiId`

Backend entity primary keys use `long` (64-bit integers). Although IDs generated by the default snowflake layout usually fit inside JavaScript's safe-integer range, both MVC and SignalR use `JavaScriptSafeInt64Converter` for safety: values within the safe range serialize as JSON numbers, values outside it serialize as decimal strings, and deserialization accepts both formats. OpenAPI therefore emits `long` as `number | string`.

The frontend defines `export type ApiId = number | string` in `src/types/api.ts`. Follow three rules when working with IDs:

- **Do not coerce to `number`**: Never pass a string ID through `Number()`, `parseInt()`, or unary `+`, or values outside the safe-integer range will lose low-order digits.
- **Pass through unchanged**: Pass IDs directly to `openapi-fetch` path parameters and Vue Router paths without numeric conversion.
- **Parse query-string IDs with `parseQueryApiId(value)`**: Located in `src/utils/id.ts`, this helper accepts only positive decimal strings, converts them to `number` when safe, preserves the original string when out of range, and returns `undefined` for invalid input.

## Error codes and localized translation

Error handling in TenonAdmin follows one rule: **the backend returns only numeric error codes and translation keys (`msgKey`), never localized user-facing text**. The frontend looks up and renders copy for the active locale, keeping backend logic decoupled from UI languages.

All business error codes live in `backend/src/TenonAdmin.Core/ErrorCode.cs`, with each enum member annotated by `[MsgKey("...")]`:

```csharp
/// <summary>文件超过大小上限；args 可携带 maxSizeMb</summary>
[MsgKey("error.file.tooLarge")]
FileTooLarge = 44002,
```

At runtime, `ErrorCodeExtensions.GetMsgKey()` reads and caches the attribute. If a code is missing `[MsgKey]`, it falls back to `error.code.{numericValue}` (for example, `error.code.44099`) rather than throwing at runtime.

The frontend maintains matching localized strings under the `error` namespace in `src/locales/zh-CN.ts` and `src/locales/en-US.ts`:

```ts
// src/locales/zh-CN.ts
error: {
  _fallback: '操作失败，请稍后重试',
  file: {
    tooLarge: '文件超出大小限制',
  },
}
```

`translateError(err)` in `web/src/utils/error.ts` resolves the display string locally (without network calls) in the following priority order:

1. **Plain numeric error code** (such as `CellError.code` in Excel import previews): Looks up the corresponding key in the built-in `CODE_MSG_KEY` map.
2. **`ApiError` instance**:
   - First checks for a more specific business key derived from `err.args?.reason` (such as workflow designer, monitor, or detail node errors, with parameter interpolation);
   - Next checks whether `err.msgKey` exists in the active locale (`i18n.global.te(err.msgKey)`) and returns the translated string if found;
   - If `msgKey` is absent, falls back to `CODE_MSG_KEY` by `err.code`;
   - If still unmatched, falls back to `err.message`.
3. **Standard `Error` instance**: Returns `err.message` directly.
4. **Final fallback**: Returns `t('error._fallback')` (for example, "Operation failed, please try again later").

Taking `FileTooLarge` (`44002`) as an example, the full chain is: backend throws `AdminException(ErrorCode.FileTooLarge)` → response envelope contains `code: 44002` and `msgKey: "error.file.tooLarge"` → `unwrap` throws `ApiError` → `translateError` matches `error.file.tooLarge` in the active locale → the UI shows the localized "file exceeds size limit" message.

::: warning Update backend and frontend together when adding an error code
Whenever you add a new error code with `[MsgKey]` in `ErrorCode.cs`, add the matching translation key to both `zh-CN.ts` and `en-US.ts`. Leaving it out causes the UI to display the raw `msgKey` string at runtime and fails the backend `ErrorCodeLocaleConsistencyTests` test suite.
:::

## Syncing the backend API contract

After changing backend route paths, query parameters, or DTOs, start the backend service and run from the repository root:

```bash
npm --prefix web run gen:api
```

This runs `web/scripts/gen-api.mjs` in Node, fetches the latest OpenAPI schema directly from `${TENON_API_TARGET}/openapi/v1.json` (`http://localhost:5100/openapi/v1.json` by default), and overwrites `web/src/api/schema.d.ts`. Because the fetch runs in Node, browser CORS does not apply; set `TENON_API_TARGET` if the backend runs on another port or host.

Once generated, run type checking to locate every caller that needs updating:

```bash
npm --prefix web run typecheck
```

An API integration is verified when the regenerated `schema.d.ts` reflects the latest contract, frontend `typecheck` passes cleanly, normal calls return a `code: 0` envelope that unwraps as expected, and triggering a business error renders a translated message rather than a raw `msgKey` or `Malformed API response`.

For how locale dictionaries are structured, see [Internationalization](/frontend/i18n). For how the backend builds unified envelopes and executes the request pipeline, see [Request Pipeline](/backend/request-pipeline).
