# HTTP 请求层

`web-react/` 的所有后端接口都通过一个基于 `openapi-fetch` 的强类型客户端发出，并在客户端上统一挂载了认证、令牌刷新和敏感操作再认证三个中间件。业务页面只需调用封装好的 API 函数，不需要手动拼接令牌、处理 401 重试或处理 CSRF 请求头。

## 请求链路全景

一次接口请求从类型定义到页面消费，依次经过四层：

```text
后端 OpenAPI 文档（/openapi/v1.json）
  │  npm run gen:api（node scripts/gen-api.mjs）
  ▼
src/api/schema.d.ts      自动生成的 OpenAPI 类型定义（只读，禁止手改）
  │
  ▼
src/api/client.ts        强类型客户端 + 认证 / 刷新 / 再认证中间件
  │
  ▼
src/api/index.ts         按领域分组的 API 函数，统一经 unwrap<T> 解包
  │
  ▼
src/views/**             调用业务 API，捕获 ApiError 后用 translateError 展示
```

拿到响应后的解包、分页转换和错误码本地化见[响应契约与错误码](/zh/frontend-react/api-contract)。

## 生成 OpenAPI 类型：`gen:api`

后端接口或 DTO 变更后，保持后端运行，在 `web-react/` 目录下执行（或在仓库根目录加 `--prefix web-react`）：

```bash
npm run gen:api
```

`package.json` 中的 `gen:api` 执行的是 `node scripts/gen-api.mjs`。它会读取环境变量 `TENON_API_TARGET`（默认 `http://localhost:5100`），直接由 Node 进程请求 `${TENON_API_TARGET}/openapi/v1.json`，并将结果写入 `src/api/schema.d.ts`：

```bash
# 后端运行在自定义端口或地址时
TENON_API_TARGET=http://localhost:5200 npm --prefix web-react run gen:api
```

注意事项：

- **不受浏览器 CORS 限制**：`gen-api.mjs` 在 Node 环境中直接访问后端，不经过浏览器，也不依赖 Vite 开发代理。
- **禁止手动修改 `src/api/schema.d.ts`**：该文件是自动生成产物，下次执行 `gen:api` 会直接覆盖。
- **全链路类型安全**：`createClient<paths>()` 使用 `schema.d.ts` 作为类型源，所有路径参数、查询参数、请求体和响应体都会由 TypeScript 校验。

<a id='类型化客户端与两个中间件'></a>
## 客户端实例与三个中间件

`web-react/src/api/client.ts` 创建了两个共享同一套 OpenAPI 类型的客户端实例：

```ts
const baseUrl = import.meta.env.VITE_API_BASE ?? ''
const rawTransport = globalThis.fetch

const client = createClient<paths>({ baseUrl, fetch: rawTransport, credentials: 'include' })
const bare = createClient<paths>({ baseUrl, fetch: rawTransport, credentials: 'include' })
```

- **`baseUrl` 默认为空**：OpenAPI 里的路径本身包含 `/api/v1` 前缀，默认直接走同源相对路径（开发期由 Vite 代理转发，生产环境通常由反向代理或后端托管）。仅在前后端真正跨域部署时才需要配置 `VITE_API_BASE`。
- **`credentials: 'include'`**：确保 Cookie 会话模式下浏览器自动携带 HttpOnly refresh Cookie 和 CSRF Cookie。
- **`bare` 专用于刷新令牌**：`client` 依次挂载了 `authMiddleware`、`refreshMiddleware` 和 `reauthMiddleware` 三个中间件，而 `bare` 不挂任何中间件，确保刷新令牌接口自身返回 401 时不会递归触发刷新逻辑。
- **`rawTransport` 用于安全重放**：401 刷新或 403 再认证成功后，直接使用原生 `fetch` 重放原请求，不再重复经过 `client` 的中间件链，从根源避免无限循环。

### 1. 认证中间件（`authMiddleware`）

每次请求发出前，同步读取 Zustand 中的当前访问令牌和浏览器里的 CSRF Cookie 并写入请求头：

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

因为中间件运行在 React 组件之外，这里直接调用 `useUserStore.getState()` 获取最新令牌。`attachCsrf()` 会读取名为 `tenon_csrf` 的可读 Cookie 并写入 `X-Tenon-CSRF` 请求头；如果当前不是 Cookie 会话模式（没有该 Cookie），则不会附加该请求头。

### 2. 401 令牌刷新中间件（`refreshMiddleware`）

`Request` 对象的请求体是一次性可读流。当一个 `POST` 或 `PUT` 请求返回 401 后，原请求的 body 已被首次 `fetch` 消耗，直接重放会丢失请求体。

因此，`refreshMiddleware` 在非 `GET`/`HEAD` 请求发出前，先调用 `request.clone()` 保存一份未读取的副本到 `WeakMap<Request, Request>` 中（请求结束后自动随原对象被垃圾回收）：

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

收到 401 时的完整处理步骤：

1. **放过登录与刷新接口**：`/api/v1/auth/login` 和 `/api/v1/auth/refresh` 返回的 401 代表凭证无效，直接透传错误。
2. **合并并发刷新请求**：多个接口同时过期返回 401 时，`refreshOnce()` 会复用同一个正在进行的刷新 Promise，只向后端发一次 `/api/v1/auth/refresh`，待刷新完成后立即清理缓存引用。
3. **区分会话模式执行刷新**：`doRefresh()` 通过 `bare.POST('/api/v1/auth/refresh', ...)` 发送请求。如果是 Cookie 会话模式，请求体里的 `refreshToken` 传空字符串（由后端从 HttpOnly Cookie 读取）并手动附加 `X-Tenon-CSRF`；如果是普通令牌模式，则发送 `userStore.refreshToken`。
4. **刷新失败清理状态并跳登录**：清空 `user` store 和 `auth` store（防止旧的 `routesReady` 残留），通过 `window.location.assign('/login')` 跳转到登录页。
5. **刷新成功重放请求**：取出预克隆的请求副本（`GET`/`HEAD` 直接复用原请求），替换最新的 `Authorization` 和 CSRF 请求头，通过 `rawTransport` 重放。

Cookie 会话刷新页面后，路由守卫还会调用 `client.ts` 导出的 `tryRestoreCookieSession()`，借助同一套 `refreshOnce()` 静默恢复内存中的访问令牌。

### 3. 403 敏感操作再认证中间件（`reauthMiddleware`）

当调用高危写操作接口时，后端可能返回 HTTP 403 且业务错误码为 `40024`，要求用户再次输入密码或验证码确认身份。

`reauthMiddleware` 识别到 403 且响应 JSON 的 `code === 40024` 后：

1. 调用 `requestReauth()` 唤起全局的 `<ReauthModal />`；
2. 如果用户取消或验证失败，直接把原始 403 响应返回给调用方；
3. 如果验证成功，使用预克隆的请求副本补上最新令牌、CSRF 请求头以及防循环标记头 `X-Tenon-Reauth-Retry: 1`，通过 `rawTransport` 重放一次。若重放请求再次返回 403，因为已携带重试头，不会再次弹窗。

## 本地开发代理与生产部署

浏览器端请求默认发往同源的 `/api/*` 和 `/hub`。本地开发时，`web-react/vite.config.ts` 的代理会把这些请求转发到后端：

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

因为浏览器只与 `http://localhost:5174` 通信，所以开发期间不会触发跨域拦截。后端运行在其他地址时，在启动前指定 `TENON_API_TARGET` 即可（该环境变量同时对 `vite` 代理和 `gen:api` 生效）。

::: tip 生产环境的代理与跨域
Vite 的开发代理只在本地开发（`npm run dev`）和本地预览（`npm run preview`）时有效。生产构建生成的 `web-react/dist` 是纯静态文件，推荐通过后端静态托管或 Nginx/Caddy 反向代理保持前后端同源；若前后端分域名跨域部署，需要配置前端 `VITE_API_BASE` 及后端 `TenonAdmin:Api:Cors:AllowedOrigins`，具体方案见[部署指南](/zh/guide/deployment/)与[传统部署](/zh/guide/deployment/traditional)。
:::

## 联调自检要点

- 打开浏览器网络面板，受保护接口的请求头应包含最新的 `Authorization: Bearer ...`；Cookie 会话模式下的写操作应携带 `X-Tenon-CSRF`。
- 访问令牌过期后同时发起多个接口请求，网络面板中应只出现一次 `/api/v1/auth/refresh`，刷新完成后各业务请求自动重放成功。
- 刷新令牌失效后，前端应清空 `user` 与 `auth` 状态并跳转到 `/login`，不会出现死循环请求。
