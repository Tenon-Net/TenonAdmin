# HTTP Request Layer

All backend requests in `web-react/` go through a strongly typed `openapi-fetch` client mounted with three middlewares for authentication, token refresh, and sensitive-operation reauthentication. Business pages simply call wrapped API functions without manually attaching tokens, retrying 401 responses, or managing CSRF headers.

## Request Pipeline Overview

An API request passes through four layers from type generation to page consumption:

```text
Backend OpenAPI document (/openapi/v1.json)
  │  npm run gen:api (node scripts/gen-api.mjs)
  ▼
src/api/schema.d.ts      Auto-generated OpenAPI types (read-only; never hand-edit)
  │
  ▼
src/api/client.ts        Typed client + auth / refresh / reauth middlewares
  │
  ▼
src/api/index.ts         API functions grouped by domain, unwrapped via unwrap<T>
  │
  ▼
src/views/**             Calls domain APIs, catches ApiError, displays via translateError
```

For response unwrapping, pagination conversion, and error code localization after the response arrives, see [Response Contract and Error Codes](/frontend-react/api-contract).

## Generating OpenAPI Types: `gen:api`

After backend endpoints or DTOs change, keep the backend running and execute from `web-react/` (or with `--prefix web-react` from the repository root):

```bash
npm run gen:api
```

`gen:api` in `package.json` runs `node scripts/gen-api.mjs`. It reads `TENON_API_TARGET` (default `http://localhost:5100`), requests `${TENON_API_TARGET}/openapi/v1.json` directly from Node, and writes the output to `src/api/schema.d.ts`:

```bash
# When the backend runs on a custom port or host
TENON_API_TARGET=http://localhost:5200 npm --prefix web-react run gen:api
```

Key details:

- **Unaffected by browser CORS**: `gen-api.mjs` calls the backend directly from Node without going through the browser or the Vite dev proxy.
- **Never edit `src/api/schema.d.ts` by hand**: The file is a generated artifact and is overwritten on the next `gen:api` run.
- **End-to-end type safety**: `createClient<paths>()` uses `schema.d.ts` as its type source, so TypeScript validates all path parameters, query parameters, request bodies, and response payloads.

<a id="the-typed-client-and-its-two-middlewares"></a>
## Client Instances and Three Middlewares

`web-react/src/api/client.ts` creates two client instances backed by the same OpenAPI types:

```ts
const baseUrl = import.meta.env.VITE_API_BASE ?? ''
const rawTransport = globalThis.fetch

const client = createClient<paths>({ baseUrl, fetch: rawTransport, credentials: 'include' })
const bare = createClient<paths>({ baseUrl, fetch: rawTransport, credentials: 'include' })
```

- **`baseUrl` defaults to empty**: OpenAPI paths already include the `/api/v1` prefix, so requests use same-origin relative URLs by default (forwarded by the Vite proxy in development and usually by a reverse proxy or backend static hosting in production). Set `VITE_API_BASE` only when frontend and backend are deployed on different origins.
- **`credentials: 'include'`**: Ensures the browser sends the HttpOnly refresh cookie and CSRF cookie automatically in cookie session mode.
- **`bare` is reserved for token refresh**: `client` attaches `authMiddleware`, `refreshMiddleware`, and `reauthMiddleware` in order, while `bare` has no middlewares—guaranteeing that a 401 from the refresh endpoint itself never recurses into the refresh flow.
- **`rawTransport` enables safe replays**: After a 401 refresh or 403 reauthentication succeeds, the original request is replayed directly through native `fetch` instead of re-entering `client`'s middleware chain, preventing infinite loops at the root.

### 1. Authentication Middleware (`authMiddleware`)

Before each request leaves, this middleware synchronously reads the current access token from Zustand and the browser's CSRF cookie, writing them to the request headers:

```ts
const authMiddleware: Middleware = {
  onRequest({ request }) {
    const token = useUserStore.getState().accessToken
    if (token) request.headers.set('Authorization', `Bearer ${token}`)
    attachCsrf(request.headers)
    return request
  },
}
```

Because middlewares run outside React components, the latest token is read directly with `useUserStore.getState()`. `attachCsrf()` reads the readable `tenon_csrf` cookie and sets the `X-Tenon-CSRF` header; when cookie session mode is not active (no such cookie exists), no CSRF header is added.

### 2. 401 Token Refresh Middleware (`refreshMiddleware`)

A `Request` body is a single-use readable stream. When a `POST` or `PUT` request receives a 401, the first `fetch` has already drained its body, so replaying the original request directly would send an empty payload.

Before sending any non-`GET`/`HEAD` request, `refreshMiddleware` saves an untouched `request.clone()` in a `WeakMap<Request, Request>` (which is garbage-collected automatically once the request finishes):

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
    if (request.url.includes('/api/v1/auth/refresh') || request.url.includes('/api/v1/auth/login')) {
      return response
    }

    if (!(await refreshOnce())) {
      useUserStore.getState().clear()
      const { useAuthStore } = await import('@/stores/auth')
      useAuthStore.getState().reset()
      gotoLogin()
      return response
    }

    const base = replayable.get(request) ?? request
    const retry = new Request(base, { headers: new Headers(base.headers), credentials: base.credentials })
    retry.headers.set('Authorization', `Bearer ${useUserStore.getState().accessToken}`)
    attachCsrf(retry.headers)
    return rawTransport(retry)
  },
}
```

Full sequence on receiving a 401:

1. **Skip login and refresh endpoints**: A 401 from `/api/v1/auth/login` or `/api/v1/auth/refresh` indicates invalid credentials and is passed straight through.
2. **Coalesce concurrent refresh calls**: When multiple requests expire at once and return 401, `refreshOnce()` reuses a single in-flight refresh Promise so `/api/v1/auth/refresh` is called only once, clearing the cached Promise as soon as it settles.
3. **Refresh according to session mode**: `doRefresh()` calls `bare.POST('/api/v1/auth/refresh', ...)`. In cookie session mode, it sends an empty string for `refreshToken` (the backend reads the HttpOnly cookie) and attaches `X-Tenon-CSRF` manually; in standard token mode, it sends `userStore.refreshToken`.
4. **Clear state and redirect on failure**: Clears both the `user` store and `auth` store (preventing stale `routesReady` state) and navigates to `/login` via `window.location.assign('/login')`.
5. **Replay on success**: Retrieves the pre-cloned request (or reuses the original for `GET`/`HEAD`), updates the `Authorization` and CSRF headers, and replays it via `rawTransport`.

After reloading a page in cookie session mode, the router guard also calls `tryRestoreCookieSession()` exported from `client.ts`, reusing `refreshOnce()` to restore the in-memory access token silently.

### 3. 403 Sensitive-Operation Reauthentication Middleware (`reauthMiddleware`)

High-risk write endpoints may respond with HTTP 403 and business error code `40024`, asking the user to re-verify their identity with a password or verification code.

When `reauthMiddleware` detects a 403 whose JSON body has `code === 40024`:

1. Calls `requestReauth()` to open the global `<ReauthModal />`;
2. If the user cancels or verification fails, returns the original 403 response to the caller;
3. If verification succeeds, replays the pre-cloned request once through `rawTransport` with the latest token, CSRF header, and loop-prevention header `X-Tenon-Reauth-Retry: 1`. If the replayed request still returns 403, the presence of that retry header prevents reopening the modal.

## Local Dev Proxy and Production Deployment

Browser requests target same-origin `/api/*` and `/hub` by default. In local development, the proxy in `web-react/vite.config.ts` forwards them to the backend:

```ts
const apiTarget = process.env.TENON_API_TARGET ?? 'http://localhost:5100'

server: {
  port: 5174,
  strictPort: true,
  proxy: {
    '/api': { target: apiTarget, changeOrigin: true },
    '/openapi': { target: apiTarget, changeOrigin: true },
    '/hub': { target: apiTarget, changeOrigin: true, ws: true },
  },
}
```

Because the browser communicates only with `http://localhost:5174`, local development avoids CORS blocks. To target a backend running elsewhere, set `TENON_API_TARGET` before starting Vite (the same environment variable applies to both the Vite proxy and `gen:api`).

::: tip Proxying and CORS in production
The Vite proxy applies only to local development (`npm run dev`) and local preview (`npm run preview`). Production builds output static files in `web-react/dist`; keep frontend and backend same-origin via backend static hosting or an Nginx/Caddy reverse proxy. If you deploy them across separate domains, configure `VITE_API_BASE` on the frontend and `TenonAdmin:Api:Cors:AllowedOrigins` on the backend—see [Deployment Guide](/guide/deployment/) and [Traditional Deployment](/guide/deployment/traditional).
:::

## Integration Self-Check

- In the browser network panel, protected endpoints include the latest `Authorization: Bearer ...` header; write requests in cookie session mode also carry `X-Tenon-CSRF`.
- When multiple requests fire after the access token expires, only one `/api/v1/auth/refresh` appears in the network panel, followed by automatic successful replays of each business request.
- When the refresh token is invalid, the frontend clears `user` and `auth` state and redirects to `/login` without entering a retry loop.
