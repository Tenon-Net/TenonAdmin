# HTTP 请求层

Vue 前端的所有接口调用都经过统一的类型化客户端 `web/src/api/client.ts`。它基于 `openapi-fetch` 构建，结合从后端 OpenAPI 自动生成的类型定义和三个请求中间件，自动处理认证头注入、401 令牌刷新重放和 403 敏感操作二次认证。业务页面只需调用封装好的 API 函数，无需重复编写这些逻辑。

## 请求链路总览

```text
后端 OpenAPI (/openapi/v1.json)
  │  npm --prefix web run gen:api (Node 直接拉取，支持 TENON_API_TARGET)
  ▼
src/api/schema.d.ts        自动生成的接口类型（paths，禁止手工修改）
  │
  ▼
src/api/client.ts          类型化客户端 + 认证 / 刷新 / 二次认证中间件
  │
  ▼
src/api/index.ts           按业务域封装的 API 函数，统一经 unwrap<T> 解包
  │
  ▼
views                      捕获 ApiError，经 translateError(err) 展示错误提示
```

请求发出之后的响应解包、分页转换和错误码本地化翻译，请参见 [响应契约与错误码](/zh/frontend/api-contract)。

## 生成接口类型：`gen:api`

前端的强类型约束来自 `web/src/api/schema.d.ts`。后端接口或 DTO 变更后，先启动后端服务，再在仓库根目录执行：

```bash
npm --prefix web run gen:api
```

该命令执行的是 `web/scripts/gen-api.mjs`，由 Node 进程直接向 `${TENON_API_TARGET}/openapi/v1.json`（默认 `http://localhost:5100/openapi/v1.json`）拉取 OpenAPI 文档，并调用 `openapi-typescript` 生成 `src/api/schema.d.ts`。

使用 `gen:api` 时有三个事实需要明确：

- **支持 `TENON_API_TARGET` 环境变量**：后端跑在非默认端口或远程开发机时，无需修改 `package.json`，直接通过环境变量覆盖目标地址即可：
  ```bash
  # Bash / macOS / Linux
  TENON_API_TARGET=http://localhost:5200 npm --prefix web run gen:api
  ```
  ```powershell
  # Windows PowerShell
  $env:TENON_API_TARGET = "http://localhost:5200"
  npm --prefix web run gen:api
  ```
- **不受浏览器 CORS 限制**：`gen:api` 在 Node 进程中运行，直接请求后端地址，不经过浏览器，也不依赖 Vite 开发代理。只要目标后端正在运行且 `/openapi/v1.json` 可访问就能生成成功。
- **禁止手工修改 `schema.d.ts`**：该文件是自动生成产物，下次运行 `gen:api` 会被完整覆盖。

## 类型化客户端：`client` 与 `bare`

`web/src/api/client.ts` 创建了两个共享同一份 `paths` 类型的客户端实例：

```ts
const baseUrl = import.meta.env.VITE_API_BASE ?? ''
export const client = createClient<paths>({ baseUrl, credentials: 'include' })
// 刷新专用客户端：不挂任何中间件，避免刷新请求自身返回 401 时触发递归
const bare = createClient<paths>({ baseUrl, credentials: 'include' })
```

- **`baseUrl` 默认为空**：生成的路径键本身已经包含 `/api/v1` 前缀，请求默认走当前同源地址。开发期由 Vite 代理转发给后端，生产环境推荐同源部署（反向代理或后端托管静态产物）。只有在前端与 API 必须独立域名跨源部署时，才需要在构建期设置 `VITE_API_BASE`。
- **`credentials: 'include'`**：在 [HttpOnly Cookie 会话模式](/zh/backend/auth-security) 下，刷新令牌存放在 HttpOnly Cookie 中，显式开启 `credentials: 'include'` 可确保同源和允许凭据的跨源部署都能自动携带该 Cookie。
- **为什么需要独立的 `bare` 客户端**：三个中间件只挂在 `client` 上，而刷新令牌请求 `/api/v1/auth/refresh` 走 `bare`。这样即使刷新令牌也已过期、后端返回 401，也不会再次进入刷新中间件触发递归。

<a id='类型化客户端与两个中间件'></a>
## 三个请求中间件
三个中间件按顺序挂载在 `client` 上：`authMiddleware` → `refreshMiddleware` → `reauthMiddleware`。

### 1. 认证中间件（`authMiddleware`）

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

每次请求真正发出前才读取 `useUserStore().accessToken`，确保拿到的是最新令牌。对于非 `GET`、`HEAD`、`OPTIONS` 的写请求，还会从可读的 `tenon_csrf` Cookie 中取出令牌写入 `X-Tenon-CSRF` 请求头。HttpOnly 的刷新 Cookie 无法由 JavaScript 读取，交由浏览器自动携带。

### 2. 401 自动刷新中间件（`refreshMiddleware`）

当令牌过期导致接口返回 401 时，中间件会自动换发新令牌并重放原请求。这里有一个浏览器 Fetch API 的细节：`Request` 的请求体是一次性可读流，第一次发出时就会被消耗掉；如果等到收到 401 再重放同一个 `POST` 或 `PUT` 请求，请求体会丢失。

因此，中间件会在写请求发出之前先调用 `request.clone()` 保留一份未消耗的副本，以原始 `Request` 为键存入 `WeakMap`（请求结束后自动垃圾回收，不会造成内存泄漏）：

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

遇到 401 后的处理步骤如下：

1. **跳过登录与刷新接口自身**：`/api/v1/auth/login` 或 `/api/v1/auth/refresh` 返回的 401 属于凭证无效而非令牌过期，直接放行，避免进入刷新循环。
2. **并发请求复用同一次刷新（`refreshOnce`）**：页面初始化或切换时往往同时发出多个接口请求。如果它们同时收到 401，`refreshOnce()` 会复用同一个正在进行的刷新 `Promise`，等该次刷新结束后再释放缓存，确保只发一次 `/api/v1/auth/refresh`：
   ```ts
   let refreshing: Promise<boolean> | null = null

   export function refreshOnce(): Promise<boolean> {
     refreshing ??= doRefresh().finally(() => {
       refreshing = null
     })
     return refreshing
   }
   ```
   路由守卫在刷新页面恢复 HttpOnly Cookie 会话时，也会通过 `ensureAccessToken()` 复用这份逻辑。
3. **兼容两种会话模式的刷新请求（`doRefresh`）**：在 HttpOnly Cookie 会话模式下，请求体传空 `refreshToken` 并附上 `X-Tenon-CSRF` 头，由服务端读取 HttpOnly Cookie；在常规令牌模式下，从 `useUserStore().refreshToken` 读取刷新令牌提交。
4. **刷新失败时彻底清理**：如果刷新失败，清空 `user` 与 `auth` 状态，调用 `resetRouter()` 移除已注册的动态路由，并跳转到 `/login`。
5. **刷新成功后原生重放**：取出预先备份的请求副本（`GET`/`HEAD` 直接复用原请求），替换新的 `Authorization` 和 CSRF 请求头，使用原生 `fetch()` 重放一次。不再次走 `client` 是为了绕过中间件链，防止新令牌再次被拒时形成递归。

### 3. 403 二次认证中间件（`reauthMiddleware`）

部分敏感写操作（如修改关键安全配置）在后端会要求近期完成过二次身份确认；若未确认，后端会返回 HTTP 403 且响应体业务码为 `40024`。

`reauthMiddleware` 专门拦截这一类响应：

1. 检查响应状态为 403，且非 `/api/v1/auth/reauth`、`/api/v1/auth/login`，且未携带重试标记头 `X-Tenon-Reauth-Retry: 1`。
2. 克隆并解析响应 JSON，确认业务码 `code === 40024`。
3. 调用 `requestReauth()` 唤起全局的 `<ReauthModal />` 弹窗，等待用户完成密码或 MFA 验证。
4. 若用户取消或验证失败，直接返回原始 403 响应；若验证通过，复用 `refreshMiddleware` 预先保存的请求副本，附上最新令牌、CSRF 头以及 `X-Tenon-Reauth-Retry: 1` 后用原生 `fetch()` 重放一次。重试标记头可避免服务端再次返回 `40024` 时陷入死循环。

## 开发代理与生产跨域

浏览器在开发和预览期间发起的运行期请求，由 `web/vite.config.ts` 中的代理配置转发给后端：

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

需要注意区分两套独立链路：

- **浏览器运行期请求（受 CORS 约束）**：本地开发时浏览器只访问 `http://localhost:5175` 下的 `/api`、`/openapi`、`/hub`，由 Vite 代理转发给后端。因为后端默认拒绝跨域请求（详见 [安全防护](/zh/backend/security-hardening)），这层代理让本地开发保持同源访问。
- **命令行 `gen:api`（不受 CORS 约束）**：由 Node 直接连接 `${TENON_API_TARGET}/openapi/v1.json`，不经过浏览器和 Vite 代理。两者只是共用了同一个环境变量名 `TENON_API_TARGET`。

::: tip 生产环境没有 Vite 开发代理
执行 `npm run build` 产出的 `web/dist` 是纯静态文件，不包含 Vite 代理。生产环境推荐采用反向代理（如 Nginx、Caddy）或由后端直接托管静态产物，保持前后端同源，无需放开 CORS。只有在前端部署在独立域名或 CDN 时，才需要同时配置前端的 `VITE_API_BASE` 和后端的 `TenonAdmin:Api:Cors:AllowedOrigins`，详见 [部署指南](/zh/guide/deployment/) 与 [传统部署](/zh/guide/deployment/traditional)。
:::

## 在浏览器中验证请求链路

可以在浏览器开发者工具的网络面板中快速验证整套机制：

1. 触发一次受保护的查询和一次写操作：查询请求应携带 `Authorization` 头；在 HttpOnly Cookie 会话模式下，写操作还应携带 `X-Tenon-CSRF` 头。
2. 等待访问令牌过期（或手动篡改本地令牌模拟失效）后再发起请求：网络面板应先出现一次 401，随后发出一次 `/api/v1/auth/refresh`，紧接着原请求自动重放并成功返回 200。
3. 同时并发触发多个过期请求：应当只发出一次 `/api/v1/auth/refresh`，且所有原请求在刷新完成后均正常重放。
4. 刷新令牌也失效时：应清空登录态并自动跳转 `/login`，不会在后台持续循环发出 401 请求。

完整的开发服务器配置与脚本清单，可对照 [项目结构与启动](/zh/frontend/structure)。
