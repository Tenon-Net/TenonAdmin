# Response Contract and Error Codes

Backend responses follow either the structured business envelope or standard ASP.NET Core `ProblemDetails`. In `src/api/index.ts`, `web-react/` exports four helpers—`unwrap`, `ApiError`, `pageParams`, and `toPage`—that normalize every HTTP response into one of two outcomes: ready-to-use typed data, or an `ApiError` that can be translated into a localized message.

## Unwrapping Responses: `unwrap` and `ApiError`

Every `openapi-fetch` call resolves to `{ data, error, response }`. Most API functions in `web-react/src/api/index.ts` end with `.then((r) => unwrap<T>(r))`:

```ts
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

`unwrap` handles both backend response formats:

- **Business envelope (`Result<T>`)**: shaped as `{ code, msgKey, args, message, data }`. Both 2xx responses and business-level rejections such as 401, 403, and 429 use this format. When `code === 0`, `unwrap` returns `env.data`; otherwise it throws an `ApiError` carrying `code`, `msgKey`, and `args`.
- **Framework `ProblemDetails`**: shaped as `{ title, detail, ... }` without a numeric `code`, typically returned on model validation failures (400) or unhandled server exceptions (500). `unwrap` wraps the HTTP status code and `title`/`detail` into an `ApiError`.
- **Malformed contract guard**: if the body is not an object or lacks a numeric `code`, `unwrap` throws `Malformed API response` so invalid payloads are never passed to a view as data.

File downloads (such as Excel exports) return binary streams rather than JSON envelopes, so they bypass `unwrap` and use `parseAs: 'blob'` paired with the internal `unwrapDownload` helper. If the backend instead responds with a JSON error envelope (for example, when exported row counts exceed the limit), `unwrapDownload` parses it and throws an `ApiError` instead of saving the error JSON as an `.xlsx` file.

### `ApiError` Shape and Handling in Views

```ts
export class ApiError extends Error {
  code: number
  msgKey?: string
  args?: Record<string, unknown>
  constructor(code: number, msgKey?: string, args?: Record<string, unknown>, message?: string) {
    super(message ?? msgKey ?? `Error ${code}`)
    this.name = 'ApiError'
    this.code = code
    this.msgKey = msgKey
    this.args = args
  }
}
```

Standard pattern for catching and displaying API errors in a page component:

```tsx
import { App } from 'antd'
import { userApi } from '@/api'
import { translateError } from '@/utils/error'

const { message } = App.useApp()

async function handleRemove(id: ApiId) {
  try {
    await userApi.remove(id)
    message.success(t('common.deleteSuccess'))
  } catch (e) {
    message.error(translateError(e))
  }
}
```

## Pagination Helpers and Custom Module APIs

To keep paginated table queries consistent across pages, `web-react/src/api/index.ts` exports two pagination helpers:

```ts
export const pageParams = (p: { page: number; pageSize: number }) => ({
  Current: p.page,
  Size: p.pageSize,
})

export function toPage<T>(res: Parameters<typeof unwrap>[0]): { items: T[]; total: number } {
  const p = unwrap<PagedList<T>>(res)
  if (!Array.isArray(p.items) || typeof p.total !== 'number') {
    throw new ApiError(res.response.status, undefined, undefined, 'Malformed paged API response')
  }
  return { items: p.items, total: p.total }
}
```

- **Request parameters**: `pageParams` converts the frontend `{ page, pageSize }` convention into the backend `{ Current, Size }` query fields so you can spread it directly into query params.
- **Paged response**: `toPage` unwraps the response, validates the types of `items` and `total`, and returns `{ items, total }`, matching the `fetcher` contract expected by `<DataTable>`.

### Writing API Files for Your Own Modules

`src/api/index.ts` holds endpoints for built-in system modules and is updated with upstream releases. When adding your own business module, create a dedicated file under `src/api/` (for example, `src/api/order.ts`) and reuse the client and helpers exported from `@/api`:

```ts
import { client } from '@/api/client'
import { pageParams, toPage, unwrap } from '@/api'

export interface OrderItem {
  id: string | number
  orderNo: string
  status: number
}

export const orderApi = {
  page: (p: { page: number; pageSize: number; keyword?: string }) =>
    client
      .GET('/api/v1/order/page', {
        params: { query: { ...pageParams(p), Keyword: p.keyword } },
      })
      .then((r) => toPage<OrderItem>(r)),

  remove: (id: string | number) =>
    client
      .DELETE('/api/v1/order/{id}', { params: { path: { id } } })
      .then((r) => unwrap<void>(r)),
}
```

## Handling 64-Bit Integer IDs (`ApiId`)

Backend primary keys use C# `long`. To handle values outside JavaScript's safe integer range (`Number.MAX_SAFE_INTEGER`), the backend serializer writes safe values as JSON numbers and out-of-range values as decimal strings, while accepting both formats on input.

In `web-react/`, all primary keys share the `ApiId = number | string` type defined in `src/types/api.ts`. Follow these rules in business code:

- **Never coerce to `number`**: do not call `Number(id)`, `parseInt(id)`, or unary `+id` on a string ID; values beyond the safe integer range will silently lose precision.
- **Pass through unchanged**: pass `ApiId` values directly to `openapi-fetch` path, query, or body parameters, and use string interpolation when building route paths (such as `/system/user/${id}/detail`).
- **Read directly from URLs**: values returned by `useParams()` and `URLSearchParams` are already strings and can be used directly as `ApiId`.

## Mapping Error Codes to Localized Messages

TenonAdmin draws a strict line between backend and frontend: **the backend only returns numeric error codes and translation keys, never localized text**. All user-facing error messages are resolved on the frontend.

The backend defines business error codes in `backend/src/TenonAdmin.Core/ErrorCode.cs` and tags them with a dotted `[MsgKey("...")]` path:

```csharp
[MsgKey("error.file.tooLarge")]
FileTooLarge = 44002,
```

Any enum member without `[MsgKey]` automatically falls back to `error.code.{number}` (for example, `error.code.44099`).

The frontend maintains matching copy under the `error` namespace in `web-react/src/locales/zh-CN.ts` and `en-US.ts`. Project-specific error codes can live in `src/locales/ext/<locale>/error.ts` without modifying the built-in files:

```ts
// src/locales/en-US.ts
error: {
  _fallback: 'Operation failed, please try again',
  file: {
    tooLarge: 'File too large',
  },
}
```

### How `translateError(err)` Resolves Messages

`translateError` in `web-react/src/utils/error.ts` converts any error value into a displayable string:

1. If given a plain numeric error code (such as a cell validation error during Excel import), it looks up the matching translation key in the internal `CODE_MSG_KEY` table.
2. If given an `ApiError`:
   - First checks specialized keys that include `args.reason` (such as workflow errors);
   - Next checks `err.msgKey` and returns `t(err.msgKey)` when `te(err.msgKey)` is true;
   - If `msgKey` is absent or unmatched but `err.code` exists in `CODE_MSG_KEY`, translates via the numeric code;
   - Otherwise falls back to the raw `err.message` returned by the backend.
3. If given a standard `Error` instance, returns `err.message`.
4. If none of the above matches, returns the generic fallback `t('error._fallback')`.

`te(key)` is a helper exported from `web-react/src/locales/index.ts`. In addition to checking key existence, it verifies that the resolved value is a string rather than a nested object, preventing a namespace prefix (such as `error.auth`) from exposing an i18next debug string to users.

::: warning Keep frontend translations in sync when adding backend error codes
When you add a new `ErrorCode` tagged with `[MsgKey("error.order.closed")]` on the backend, forgetting to add `error.order.closed` to both frontend dictionaries causes `translateError` to display the raw `error.order.closed` key. Treat adding the backend error code and updating the frontend translation keys as a single task, and trigger the error once during integration testing to verify the displayed message.
:::

## Syncing the Latest Backend Contract

After adding or modifying backend endpoints or DTOs, keep the backend server running and run this command in `web-react/`:

```bash
npm run gen:api
```

`web-react/scripts/gen-api.mjs` fetches the OpenAPI document from `http://localhost:5100/openapi/v1.json` by default and overwrites `src/api/schema.d.ts`. If the backend runs at a different URL, set `TENON_API_TARGET`. Because Node performs the request directly, browser CORS rules do not apply.

Run `npm run typecheck` right after regeneration to catch any frontend type mismatches caused by backend schema changes. For how the backend constructs envelopes and handles exceptions, see [Backend Architecture](/backend/architecture) and [Request Pipeline](/backend/request-pipeline).
