# Multi-App Portal & Router Guards

A single user can be authorized for multiple applications (modules) at the same time. After signing in or pressing F5 to reload, the frontend must restore the session, pick an application, rebuild dynamic routes, and resolve the target URL. That flow is coordinated by `web/src/composables/useModule.ts` and `web/src/router/index.ts`.

## Choosing the initial app on login or reload: `enterInitial`

TenonAdmin runs as a multi-app portal where users can switch applications anytime from the grid switcher in the top-right header. On login or page reload, `enterInitial()` in `composables/useModule.ts` loads startup data and decides which application to enter:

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

Two guarantees anchor this function:

1. **Commit state only when all three startup calls succeed**: The module list, button permission codes, and user profile are fetched in parallel via `Promise.all`. The `auth` store is updated and `permissionsLoaded` becomes `true` only after all three resolve. If any call fails, initialization aborts instead of rendering the portal with empty permissions or incomplete profile data. Server-side super-admin flags and API permission filters remain the final authorization boundary.
2. **Pick the target application in a fixed priority order**: Once startup data arrives, the rules are evaluated top to bottom, and the first match wins:
   - No applications assigned: route to `/module` and show the "no applications assigned" empty state.
   - A remembered application (`auth.currentModuleId`) is still in the authorized list: enter it directly. `currentModuleId` is the only field in the `auth` store persisted to `localStorage`, which lets a hard reload or deep link return to the last active application automatically.
   - Exactly one application is assigned: enter it directly and skip the chooser.
   - A default application is configured (`defaultModuleId`, selectable via `setDefault` on the chooser page) and still authorized: enter it directly.
   - None of the above applies: open `/module` so the user can choose.

### Switching apps: `switchModule`

Switching applications from the top-right switcher calls `switchModule(moduleId)`, which runs three steps in order:

1. Calls `enter(moduleId)`, which invokes `buildRoutesForModule(moduleId)` (see [Routing & Dynamic Menus](/frontend/routing)) to rebuild dynamic routes for the target application;
2. Calls `useTabsStore().clearTabs()` to close all open tabs from the previous application;
3. Navigates to the target application's `auth.homePath`.

`auth.homePath` prefers the module's configured `defaultRoute`, falls back to the first leaf route in the menu tree, and returns `/module` if the application has no available menus.

## Global before guard: `beforeEach`

The global navigation guard in `web/src/router/index.ts` ties session restoration, public routes, forced password changes, and dynamic route reconstruction together:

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

The guard runs through six stages in sequence:

1. **Restore the session**: In [HttpOnly Cookie session mode](/backend/auth-security), the access token stays in memory and disappears on reload. When `accessToken` is empty while the persisted `cookieSession` flag (or `refreshToken` in standard token mode) is present, the guard calls `ensureAccessToken()` to silently fetch a fresh access token from the refresh endpoint. In standard token mode, `accessToken` is already restored from storage at startup, so this step is skipped.
2. **Handle login and public routes**:
   - Signed-in users visiting `/login` are redirected to `/`. However, if the URL carries `pendingLink` (pending third-party account binding) or `totpChallenge` (two-factor challenge), the guard clears any stale session and keeps the user on `/login` to finish verification.
   - Pages marked `meta.public`—such as `/oauth/callback` and `/mfa/bind`—are accessible without signing in. Note that `not-found` is intentionally excluded: before dynamic routes are registered, a valid business deep link temporarily matches the catch-all 404 route and must not bypass the guard here.
3. **Block unauthenticated access**: Users who do not match a public route and are not signed in are redirected to `/login`.
4. **Enforce forced password change**: Accounts created or reset by an administrator receive `mustChangePassword: true` on first sign-in. Every navigation except `/personal/password` is intercepted and redirected there. This check intentionally runs before dynamic route reconstruction: because `/personal/password` is a static route, allowing it directly avoids loading menus and choosing an app only to bounce back to the password page. Completing the password change signs the user out so the backend clears the flag on next login.
5. **Allow the initialization error page**: The static `/initialization-error` route is allowed for signed-in users so they can remain on the page and trigger a retry when startup endpoints fail temporarily.
6. **Rebuild dynamic routes and restore deep links**: Dynamic routes exist only in memory, so `auth.routesReady` starts as `false` after a refresh or direct deep-link visit. The guard calls `enterInitial()` to load startup state and register dynamic routes:
   - If the user needs to choose an application, redirect to `/module`;
   - If the user intentionally navigated to `/module`, allow it (so the top-right switcher can reopen the app chooser anytime);
   - If the target is `/`, redirect straight to `auth.homePath` (retrying `/` itself would cause an infinite redirect);
   - For any concrete business deep link, call `router.resolve(to.fullPath)` against the freshly updated route table. If a real dynamic route matches, re-navigate by route name while preserving `params`, `query`, and `hash` instead of sticking to the temporary 404 match from before registration.

Once `auth.routesReady === true`, any later navigation to `/` is also redirected to `auth.homePath`.

## Initialization failures and deep-link retry

When `enterInitial()` throws during dynamic route reconstruction, `resolveInitializationFailure()` in `router/initialization.ts` separates two failure types:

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

- **Expired session**: If the backend returned 401 and token refresh failed, the request middleware has already cleared `user` state. Because `user.isLoggedIn` is `false`, the guard sends the user back to `/login`.
- **Transient failure**: For network drops, backend 5xx errors, or temporary timeouts on a startup call, the session is still valid. The guard preserves login state, saves the translated error message and original `to.fullPath` in the `auth` store, and routes to the static `/initialization-error` page.

Clicking **Retry** in `InitializationError.vue` runs `router.replace(target)` with the saved path. Since `auth.routesReady` is still `false`, `beforeEach` reruns initialization and returns directly to the original deep link with its query string and hash intact.

## After guard and tab tracking

Once navigation succeeds, `router.afterEach` registers the page in the tab bar while skipping three categories of routes:

```ts
router.afterEach((to) => {
  if (to.meta.public) return
  if (['login', 'module', 'not-found', 'personal'].includes(to.name as string)) return
  if (!to.matched.some((r) => r.name === 'layout')) return
  useTabsStore().addTab(to)
})
```

In addition, `router/index.ts` hooks the top loading bar into navigation lifecycle events: calling `loadingBar.start()` when navigation begins, `loadingBar.finish()` when it completes, and `loadingBar.error()` on failure.

## Verification scenarios

After modifying router guards or portal logic, test these five paths:

1. **Unauthenticated deep link**: Sign out and visit a business page URL directly; the app should redirect to `/login`.
2. **Forced password change on first login**: Sign in with an account carrying `mustChangePassword`; visiting any other URL should keep the user on `/personal/password`.
3. **Single-app vs. multi-app landing**: An account assigned one application should land straight on its home page; an account assigned multiple applications with no valid remembered or default module should land on `/module`.
4. **F5 reload on a dynamic page**: Press F5 on any business page; dynamic routes should rebuild and return to the same page instead of 404.
5. **Transient startup failure**: Force the initial module or permission endpoint to return one 5xx response; the app should stop on `/initialization-error` without clearing the session, and clicking **Retry** after recovery should return to the original URL.

To see how menu trees become dynamic routes and how `keep-alive` caching works, continue with [Routing & Dynamic Menus](/frontend/routing).
