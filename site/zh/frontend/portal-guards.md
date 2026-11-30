# 多应用门户与路由守卫

一个用户可能同时被授权访问多个应用（模块）。登录成功或按 F5 刷新页面后，前端需要依次完成会话恢复、应用选择、动态路由重建和目标地址解析，这部分流程由 `web/src/composables/useModule.ts` 和 `web/src/router/index.ts` 共同负责。

## 登录与刷新后进入哪个应用：`enterInitial`

TenonAdmin 的外壳是一个多应用门户，用户可以通过顶栏右上角的九宫格随时切换应用。登录或刷新页面时，由 `composables/useModule.ts` 中的 `enterInitial()` 拉取启动数据并决定进入哪个应用：

```ts
async function enterInitial(): Promise<EnterResult> {
  const [{ modules, defaultModuleId }, permissionCodes, profile] = await Promise.all([
    personalApi.modules(),
    personalApi.permissions(),
    personalApi.profile(),
  ])
  auth.modules = modules
  auth.defaultModuleId = defaultModuleId ?? null
  auth.permissionCodes = permissionCodes
  auth.permissionsLoaded = true
  auth.isSuperAdmin = profile.isSuperAdmin
  auth.initializationError = ''
  auth.initializationRedirect = ''
  const user = useUserStore()
  if (user.userInfo) user.userInfo.avatar = profile.avatar ?? null
  if (modules.length === 0) return { chooser: true }
  const remembered = auth.currentModuleId
  if (remembered && modules.some((m) => m.id === remembered)) return enter(remembered)
  if (modules.length === 1) return enter(modules[0]!.id)
  if (defaultModuleId && modules.some((m) => m.id === defaultModuleId)) return enter(defaultModuleId)
  return { chooser: true }
}
```

这里有两个关键保证：

1. **三项启动数据全成功才写入状态**：模块列表、按钮权限码和个人资料通过 `Promise.all` 并行拉取，全部成功后才更新 `auth` store 并把 `permissionsLoaded` 设为 `true`。任一请求失败都会中止本次初始化，不会在空权限或残缺资料状态下继续渲染门户。服务端的超级管理员标识和接口权限过滤器仍是最终授权边界。
2. **按固定优先级确定落点**：数据拉取完成后，自上而下依次判断，命中的第一条生效：
   - 未分配任何应用：进入 `/module` 应用选择页，显示「未分配应用」空态提示。
   - 存在上次记住的应用（`auth.currentModuleId`）且仍在当前授权列表中：直接进入该应用。`currentModuleId` 是 `auth` store 中唯一持久化到 `localStorage` 的字段，刷新页面或打开深链时能够自动回到上次所在的应用。
   - 仅分配了一个应用：直接进入该应用，跳过选择页。
   - 配置了默认应用（`defaultModuleId`，可在应用选择页通过 `setDefault` 设定）且仍在授权列表中：直接进入该应用。
   - 以上均不满足：进入 `/module` 由用户自行选择。

### 切换应用：`switchModule`

从右上角切换应用时，调用 `switchModule(moduleId)` 会按顺序执行三步：

1. 调用 `enter(moduleId)`，内部经 [路由与动态菜单](/zh/frontend/routing) 中的 `buildRoutesForModule(moduleId)` 重建目标应用的动态路由；
2. 调用 `useTabsStore().clearTabs()` 清空上一个应用打开的所有标签页；
3. 跳转到目标应用的 `auth.homePath`。

`auth.homePath` 的取值顺序为：优先取该应用配置的 `defaultRoute`，没有则取菜单树的第一个叶子节点路径，如果该应用下没有任何可用菜单，则回到 `/module` 选择页。

## 全局前置守卫：`beforeEach`

`web/src/router/index.ts` 中的全局前置守卫把会话恢复、公开页放行、强制改密和动态路由重建串联在一起：

```ts
router.beforeEach(async (to) => {
  const user = useUserStore()
  const auth = useAuthStore()

  if (!user.accessToken && (user.cookieSession || user.refreshToken)) {
    const ok = await ensureAccessToken()
    if (!ok) user.clear()
  }

  if (to.name === 'login') {
    const needReauth = !!(to.query.pendingLink || to.query.totpChallenge)
    if (needReauth) {
      if (user.accessToken || user.refreshToken || user.cookieSession) {
        resetRouter()
        auth.reset()
        user.clear()
      }
      return true
    }
    return user.isLoggedIn ? { path: '/', replace: true } : true
  }

  if (to.meta.public && to.name !== 'not-found') return true
  if (!user.isLoggedIn) return { path: '/login', replace: true }

  if (user.userInfo?.mustChangePassword) {
    return to.path === '/personal/password' ? true : { path: '/personal/password', replace: true }
  }

  if (to.name === 'initialization-error') return true

  if (!auth.routesReady) {
    try {
      const { useModule } = await import('@/composables/useModule')
      const res = await useModule().enterInitial()
      if (res.chooser) return to.name === 'module' ? true : { path: '/module', replace: true }
      if (to.name === 'module') return true
      if (to.path === '/') return { path: auth.homePath, replace: true }
      const resolved = router.resolve(to.fullPath)
      if (resolved.name && resolved.name !== 'not-found') {
        return { name: resolved.name, params: resolved.params, query: to.query, hash: to.hash, replace: true }
      }
      return { path: to.path, query: to.query, hash: to.hash, replace: true }
    } catch (error) {
      return resolveInitializationFailure(auth, user, to.fullPath, error)
    }
  }

  if (to.path === '/') return { path: auth.homePath, replace: true }
  return true
})
```

守卫按以下六个阶段顺序执行：

1. **恢复登录会话**：在 [HttpOnly Cookie 会话模式](/zh/backend/auth-security) 下，访问令牌只保存在内存中，刷新页面后会丢失。此时守卫发现 `accessToken` 为空但存在持久化的 `cookieSession` 标记（或常规模式下的 `refreshToken`），便调用 `ensureAccessToken()` 通过后端刷新接口静默换取新的访问令牌。常规令牌模式下，`accessToken` 在页面加载时已从本地存储恢复，会直接跳过这一步。
2. **处理登录页与公开页**：
   - 访问 `/login` 时，已登录用户会被重定向到 `/`；但若 URL 带有 `pendingLink`（第三方登录待绑定）或 `totpChallenge`（双因素认证挑战），守卫会主动清理残留会话并留在登录页完成验证。
   - `/oauth/callback`、`/mfa/bind` 等标记了 `meta.public` 的页面无需登录即可访问。注意这里刻意排除了 `not-found`：因为动态路由尚未注册前，直接访问业务深链会先临时命中 catch-all 404，不能在这里直接放行。
3. **未登录拦截**：未通过上述公开页判断且未登录的用户，统一重定向到 `/login`。
4. **强制修改密码**：管理员新建账号或重置密码后，首次登录会带有 `mustChangePassword: true`。此时除 `/personal/password` 外，所有导航都会被拦截并重定向到改密页。该判断刻意放在动态路由重建之前，因为改密页属于静态路由，直接放行可以避免先拉取菜单选应用、再被弹回改密页的无谓绕圈。改密成功后会退出重登，由后端清除该标记。
5. **放行初始化错误页**：静态页 `/initialization-error` 仅对已登录用户放行，让用户在启动接口暂时出错时可以停留并点击重试。
6. **重建动态路由并恢复深链**：动态路由只保存在内存中，刷新页面或直接打开业务链接时 `auth.routesReady` 为 `false`。守卫调用 `enterInitial()` 拉取数据并注册动态路由：
   - 需要用户选应用时，跳转 `/module`；
   - 访问目标本身就是 `/module` 时，直接放行（确保用户随时可以通过右上角九宫格重新进入应用选择页）；
   - 访问根路径 `/` 时，直接跳转 `auth.homePath`（不能重定向回 `/` 自身，否则会触发无限重定向）；
   - 访问具体业务深链时，使用刚更新的路由表执行 `router.resolve(to.fullPath)` 重新匹配。如果匹配到真实的动态路由，则按路由名重新导航，完整保留 `params`、`query` 和 `hash`，避免继续沿用本次导航开始时命中的 404 记录。

当路由已经就绪（`auth.routesReady === true`）后，后续正常导航如果访问 `/`，也会由守卫统一落到 `auth.homePath`。

## 初始化失败与深链重试

如果在动态路由重建期间 `enterInitial()` 抛出异常，`router/initialization.ts` 中的 `resolveInitializationFailure()` 会区分两类故障：

```ts
export function resolveInitializationFailure(
  auth: ReturnType<typeof useAuthStore>,
  user: ReturnType<typeof useUserStore>,
  redirect: string,
  error: unknown,
): RouteLocationRaw {
  if (!user.isLoggedIn) return { path: '/login', replace: true }
  auth.initializationError = translateError(error)
  auth.initializationRedirect = redirect
  return { name: 'initialization-error', replace: true }
}
```

- **会话已失效**：如后端返回 401 且刷新令牌失败，请求中间件已清空 `user` 状态，此时 `user.isLoggedIn` 为 `false`，守卫将其送回 `/login`。
- **临时性故障**：如网络中断、后端返回 5xx 或某个启动接口暂时超时，用户会话仍然有效。此时守卫保留登录态，把翻译后的错误文案和原始地址 `to.fullPath` 写入 `auth` store，并跳转到静态页 `/initialization-error`。

在 `InitializationError.vue` 中点击「重试」后，页面会以保存的原始地址执行 `router.replace(target)`。由于 `auth.routesReady` 仍为 `false`，前置守卫会重新执行初始化，成功后直接回到原来的深链地址，查询参数与 hash 均完整保留。

## 后置守卫与标签页记录

每次导航确认后，`router.afterEach` 会自动将页面登记到多标签栏，同时排除不需要进入标签栏的三类路由：

```ts
router.afterEach((to) => {
  if (to.meta.public) return
  if (['login', 'module', 'not-found', 'personal'].includes(to.name as string)) return
  if (!to.matched.some((r) => r.name === 'layout')) return
  useTabsStore().addTab(to)
})
```

除此之外，`router/index.ts` 还在顶层挂载了加载进度条钩子：导航开始时调用 `loadingBar.start()`，完成时调用 `loadingBar.finish()`，出错时调用 `loadingBar.error()`。

## 典型场景自检

调整路由守卫或门户逻辑后，建议按下面五条路径逐一验证：

1. **未登录直达深链**：退出登录后直接访问某个业务页地址，应被重定向到 `/login`。
2. **强制改密账号首登**：使用带 `mustChangePassword` 标记的账号登录，访问其他任意地址都应被锁定在 `/personal/password`。
3. **单应用与多应用落点**：仅分配一个应用的账号登录后应直接进入该应用首页；分配多个应用且无可用记忆项和默认项时，应停留在 `/module` 选择页。
4. **动态页 F5 刷新**：在任意业务页面按 F5 刷新，应重建路由并回到同一页面，不出现误跳 404 的情况。
5. **启动接口临时报错**：让首次启动时的模块或权限接口返回一次 5xx，页面应停留在 `/initialization-error` 且不清空登录会话；恢复接口后点击「重试」，应直接回到刚才访问的原地址。

如需了解菜单树如何映射为动态路由以及 `keep-alive` 缓存机制，请继续阅读 [路由与动态菜单](/zh/frontend/routing)。
