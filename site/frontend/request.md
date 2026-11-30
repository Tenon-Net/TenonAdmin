# HTTP Request Layer

All API calls in the Vue frontend pass through a single typed client in `web/src/api/client.ts`. Built on `openapi-fetch`, it pairs types generated from the backend's OpenAPI schema with three request middlewares that automatically inject auth headers, refresh and replay requests after 401 responses, and prompt for reauthentication on 403 sensitive-action checks. Business views simply call domain API functions without duplicating any of this plumbing.

## Request pipeline overview

```text
Backend OpenAPI (/openapi/v1.json)
  │  npm --prefix web run gen:api (fetched directly in Node; supports TENON_API_TARGET)
  ▼
src/api/schema.d.ts        Auto-generated API types (paths; do not edit by hand)
  │
  ▼
src/api/client.ts          Typed client + auth / refresh / reauth middlewares
  │
  ▼
src/api/index.ts           Domain-grouped API wrappers, unwrapped via unwrap<T>
  │
  ▼
views                      Catch ApiError and display via translateError(err)
```

For what happens after the response arrives—envelope unwrapping, pagination mapping, and localized error translation—see [Response Contract & Error Codes](/frontend/api-contract).

## Generating API types: `gen:api`

Compile-time type safety comes from `web/src/api/schema.d.ts`. After changing backend endpoints or DTOs, start the backend service and run from the repository root:

```bash
npm --prefix web run gen:api
```

This script runs `web/scripts/gen-api.mjs`, which fetches `${TENON_API_TARGET}/openapi/v1.json` directly in Node (`http://localhost:5100/openapi/v1.json` by default) and invokes `openapi-typescript` to generate `src/api/schema.d.ts`.

Keep three facts in mind when running `gen:api`:

- **Supports the `TENON_API_TARGET` environment variable**: When the backend runs on a non-default port or remote dev host, override the target without modifying `package.json`:
  ```bash
  # Bash / macOS / Linux
  TENON_API_TARGET=http://localhost:5200 npm --prefix web run gen:api
  ```
  ```powershell
  # Windows PowerShell
  $env:TENON_API_TARGET = "http://localhost:5200"
  npm --prefix web run gen:api
  ```
- **Not constrained by browser CORS**: `gen:api` runs in Node and connects directly to the backend rather than going through the browser or the Vite dev proxy. As long as the backend is running and `/openapi/v1.json` is reachable, generation succeeds.
- **Never edit `schema.d.ts` by hand**: It is a generated file and will be completely overwritten on the next `gen:api` run.

## Typed clients: `client` and `bare`

`web/src/api/client.ts` creates two client instances that share the same `paths` type definition:

```ts
const baseUrl = import.meta.env.VITE_API_BASE ?? ''
export const client = createClient<paths>({ baseUrl, credentials: 'include' })
// Refresh-only client: no middlewares attached, preventing recursion if refresh itself returns 401
const bare = createClient<paths>({ baseUrl, credentials: 'include' })
```

- **`baseUrl` defaults to empty**: Generated path keys already include the `/api/v1` prefix, so requests go to the current origin by default. Vite proxies them during development, and production deployments are best kept same-origin (via a reverse proxy or backend static hosting). Set `VITE_API_BASE` at build time only when the frontend and API must run on separate origins.
- **`credentials: 'include'`**: In [HttpOnly Cookie session mode](/backend/auth-security), the refresh token lives in an HttpOnly cookie. Setting `credentials: 'include'` ensures both same-origin deployments and credentialed cross-origin setups send that cookie automatically.
- **Why a separate `bare` client exists**: The three middlewares attach only to `client`, whereas refresh calls to `/api/v1/auth/refresh` use `bare`. Even if the refresh token itself has expired and the endpoint responds with 401, the call never re-enters `refreshMiddleware` and cannot recurse.

<a id="the-typed-client-and-its-two-middlewares"></a>
## Three request middlewares

Three middlewares attach to `client` in order: `authMiddleware` → `refreshMiddleware` → `reauthMiddleware`.

### 1. Auth middleware (`authMiddleware`)

```ts
const authMiddleware: Middleware = {
  async onRequest({ request }) {
    const token = useUserStore().accessToken
    if (token) request.headers.set('Authorization', `Bearer ${token}`)
    if (isMutating(request.method)) attachCsrf(request.headers)
    return request
  },
}
```

`useUserStore().accessToken` is read right before each request leaves so it always reflects the latest token. For state-changing methods (anything other than `GET`, `HEAD`, or `OPTIONS`), the middleware also copies the readable `tenon_csrf` cookie into the `X-Tenon-CSRF` header. JavaScript cannot read the HttpOnly refresh cookie; the browser attaches it automatically.

### 2. 401 auto-refresh middleware (`refreshMiddleware`)

When an expired access token triggers a 401 response, this middleware obtains a new token and replays the original request. One Fetch API detail matters here: a `Request` body is a single-use stream that gets consumed when first sent. Replaying the same `POST` or `PUT` request after receiving a 401 would send an empty body.

To prevent that, the middleware calls `request.clone()` before any write request leaves and stores the untouched copy in a `WeakMap` keyed by the original `Request` (allowing automatic garbage collection once the request finishes):

```ts
const replayable = new WeakMap<Request, Request>()

const refreshMiddleware: Middleware = {
  onRequest({ request }) {
    if (request.method !== 'GET' && request.method !== 'HEAD') {
      replayable.set(request, request.clone())
    }
    return request
  },
  async onResponse({ request, response }) {
    if (response.status !== 401) return response
    const url = request.url
    if (url.includes('/api/v1/auth/refresh') || url.includes('/api/v1/auth/login')) return response

    const ok = await refreshOnce()
    if (!ok) {
      useUserStore().clear()
      const { useAuthStore } = await import('@/stores/auth')
      useAuthStore().reset()
      const { router, resetRouter } = await import('@/router')
      resetRouter()
      if (router.currentRoute.value.path !== '/login') router.replace('/login')
      return response
    }

    const base = replayable.get(request) ?? request
    const retry = new Request(base, { headers: new Headers(base.headers), credentials: 'include' })
    retry.headers.set('Authorization', `Bearer ${useUserStore().accessToken}`)
    if (isMutating(retry.method)) attachCsrf(retry.headers)
    return fetch(retry)
  },
}
```

When a 401 arrives, the middleware follows five steps:

1. **Skip login and refresh endpoints**: A 401 from `/api/v1/auth/login` or `/api/v1/auth/refresh` means invalid credentials rather than an expired access token, so it passes straight through without entering the refresh loop.
2. **Coalesce concurrent refreshes (`refreshOnce`)**: Page startup or transitions often fire multiple requests in parallel. If several receive 401 at once, `refreshOnce()` shares a single in-flight `Promise` and clears the reference when it settles, guaranteeing only one `/api/v1/auth/refresh` request goes out:
   ```ts
   let refreshing: Promise<boolean> | null = null

   export function refreshOnce(): Promise<boolean> {
     refreshing ??= doRefresh().finally(() => {
       refreshing = null
     })
     return refreshing
   }
   ```
   The router guard reuses this same logic through `ensureAccessToken()` when restoring an HttpOnly Cookie session after a page reload.
3. **Support both session modes (`doRefresh`)**: In HttpOnly Cookie mode, the request sends an empty `refreshToken` in the body along with the `X-Tenon-CSRF` header so the backend reads the HttpOnly cookie. In standard token mode, it submits `useUserStore().refreshToken` in the request body.
4. **Clean up completely on failure**: If refresh fails, the middleware clears both `user` and `auth` stores, calls `resetRouter()` to remove registered dynamic routes, and redirects to `/login`.
5. **Replay via raw `fetch()` on success**: The middleware retrieves the saved clone (`GET` and `HEAD` reuse the original request), updates the `Authorization` and CSRF headers, and replays the request once using native `fetch()`. Bypassing `client` avoids re-entering the middleware chain if the new token is rejected again.

### 3. 403 reauthentication middleware (`reauthMiddleware`)

Some sensitive write operations (such as modifying critical security settings) require a recent identity confirmation on the backend. If none is active, the backend responds with HTTP 403 and business code `40024`.

`reauthMiddleware` intercepts only that response:

1. Checks that the status is 403, the URL is neither `/api/v1/auth/reauth` nor `/api/v1/auth/login`, and the request does not already carry `X-Tenon-Reauth-Retry: 1`.
2. Clones and parses the JSON body to verify `code === 40024`.
3. Calls `requestReauth()` to open the global `<ReauthModal />` dialog and waits for the user to complete password or MFA verification.
4. If the user cancels or verification fails, returns the original 403 response. If verification succeeds, reuses the request copy captured by `refreshMiddleware`, updates the access token and CSRF headers, adds `X-Tenon-Reauth-Retry: 1`, and replays once via native `fetch()`. The retry marker prevents an infinite loop if the server returns `40024` again.

## Dev proxy and production CORS

Runtime browser requests during development and preview are forwarded to the backend by `web/vite.config.ts`:

```ts
const apiTarget = process.env.TENON_API_TARGET ?? 'http://localhost:5100'

server: {
  port: 5175,
  strictPort: true,
  proxy: {
    '/api': { target: apiTarget, changeOrigin: true },
    '/openapi': { target: apiTarget, changeOrigin: true },
    '/hub': { target: apiTarget, changeOrigin: true, ws: true },
  },
}
```

Keep these two separate traffic paths distinct:

- **Browser runtime requests (subject to CORS)**: During local development, the browser talks only to `/api`, `/openapi`, and `/hub` on `http://localhost:5175`, and Vite proxies those requests to the backend. Because the backend denies cross-origin requests by default (see [Security Hardening](/backend/security-hardening)), the proxy keeps local development same-origin.
- **CLI `gen:api` (not subject to CORS)**: Node connects directly to `${TENON_API_TARGET}/openapi/v1.json`, bypassing both the browser and the Vite proxy. The two paths simply share the `TENON_API_TARGET` environment variable.

::: tip Production builds have no Vite dev proxy
The `web/dist` output produced by `npm run build` consists of plain static files with no proxy server. In production, serve frontend and backend from the same origin via a reverse proxy (such as Nginx or Caddy) or direct backend static hosting so CORS stays closed. Only when the frontend is hosted on a separate domain or CDN do you need to configure both `VITE_API_BASE` on the frontend and `TenonAdmin:Api:Cors:AllowedOrigins` on the backend; see [Deployment Guide](/guide/deployment/) and [Traditional Deployment](/guide/deployment/traditional).
:::

## Verifying the request flow in the browser

You can verify the full pipeline quickly in the browser Network panel:

1. Trigger one protected read and one write request: the read should include an `Authorization` header, and in HttpOnly Cookie session mode the write should also include `X-Tenon-CSRF`.
2. Let the access token expire (or tamper with the stored token to simulate expiry) and send another request: the panel should show a 401, followed by one `/api/v1/auth/refresh` call, and then an automatic replay returning 200.
3. Fire multiple requests concurrently with an expired token: only a single `/api/v1/auth/refresh` call should be sent, and every pending request should replay afterward.
4. Invalidate the refresh token as well: login state should clear and the browser should navigate to `/login` without looping on 401 responses.

For the complete dev server configuration and npm script reference, see [Project Structure & Startup](/frontend/structure).
