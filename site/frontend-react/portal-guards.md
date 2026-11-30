# Multi-App Portal and Router Guards

TenonAdmin supports a multi-app portal where a single account can access multiple backend applications (Modules), each with its own menu tree and home page. In `web-react/`, all protected routes are guarded by the always-mounted `Protected` component (`web-react/src/router/Protected.tsx`), while portal initialization and application switching are handled by module-level functions in `web-react/src/composables/useModule.ts`.

## How the Router Guard Works

`App.tsx` exposes only `/login`, `/oauth/callback`, and `/mfa/bind` as public routes, sending every other path `/*` to `<Protected />`. On each render, `Protected` evaluates four checks in fixed order and short-circuits on the first match:

```tsx
if (!sessionChecked) return <Spin size="large" />
if (!loggedIn) return <Navigate to="/login" replace />
if (mustChange) {
  return location.pathname === '/personal/password'
    ? lazyEl(PasswordPage)
    : <Navigate to="/personal/password" replace />
}
if (!routesReady && !booted) return <Spin size="large" />
return <DynamicRoutes />
```

Each gate has a single responsibility:

1. **Cookie session restoration (`!sessionChecked`)**: When cookie session mode is enabled on the backend, `accessToken` is kept only in memory and disappears on reload. `Protected` calls `tryRestoreCookieSession()` first to silently exchange the HttpOnly refresh cookie for a fresh access token so signed-in users are not kicked back to login on refresh, displaying a full-screen spinner while waiting.
2. **Unauthenticated redirect (`!loggedIn`)**: Once confirmed that no valid `accessToken` is present, redirects immediately to `/login`.
3. **Forced password change (`mustChange`)**: For newly created accounts or after a password reset, the backend returns `mustChangePassword: true`. The guard locks the user to `/personal/password` (rendered standalone without the layout shell or personal sidebar) and redirects any other path back there. Placing this check ahead of portal initialization avoids loading menus and entering an app only to bounce back.
4. **Portal bootstrap and dynamic route rebuild (`!routesReady && !booted`)**: Dynamic routes and the menu tree live only in memory, so `routesReady` is `false` on a hard refresh or direct deep link. An effect in `Protected` calls `enterInitial()` once to rebuild portal state and menus, showing a spinner until it finishes.

### Why a Separate `booted` Flag Is Needed

`routesReady` becomes `true` only after entering a specific application and fetching its menu tree. If an account stays on the app chooser page `/module` (for example, when it has multiple applications and no default), `routesReady` stays `false`. `Protected` therefore keeps a local `booted` state recording that portal bootstrap has already run for this session, preventing `/module` from triggering `enterInitial()` in a loop. When the user signs out or switches accounts (`loggedIn` becomes `false`), `booted` resets to `false` automatically.

If `enterInitial()` fails (for example, the module list request throws), `Protected` catches the error and clears both the `auth` store and `user` store; the resulting re-render sends the user back to `/login`.

## Portal Initialization Flow: `enterInitial()`

`web-react/src/composables/useModule.ts` implements portal entry as module-level async functions so the router guard, login page, and app chooser can share them without binding to any component lifecycle.

### Stage 1: Send 3 Initialization Requests in Parallel

When entering the portal, `doEnterInitial()` fires **3 requests** in parallel via `Promise.all`:

```ts
const [{ modules, defaultModuleId }, perm, profile] = await Promise.all([
  personalApi.modules(),
  personalApi
    .permissions()
    .then((codes) => ({ ok: true, codes }))
    .catch(() => ({ ok: false, codes: [] as string[] })),
  personalApi
    .profile()
    .then((p) => ({ sadm: p.isSuperAdmin, avatar: p.avatar ?? null }))
    .catch(() => ({
      sadm: useUserStore.getState().userInfo?.isSuperAdmin ?? false,
      avatar: null,
    })),
])
```

Each request handles failure differently to match the permission model:

| Endpoint | Purpose | Failure handling |
|---|---|---|
| `personalApi.modules()` | Fetches the applications accessible to the current user and the default module ID | **Blocks and throws**: `Protected` catches the error, clears auth and user state, and redirects to `/login` |
| `personalApi.permissions()` | Fetches the current user's API permission codes | **Graceful degradation**: does not block portal entry; `permissionsLoaded` remains `false`, hiding permission-gated buttons for regular users by default |
| `personalApi.profile()` | Fetches the latest profile (including `isSuperAdmin` and avatar) | **Graceful degradation**: does not block portal entry; `isSuperAdmin` falls back to the user snapshot from the login response (or `false` if absent), and avatar falls back to `null` |

### Stage 2: Resolve Target App and Send the 4th Request for Menus

Once the application list arrives, `doEnterInitial()` picks a target application in priority order or stays on the chooser page:

```ts
if (modules.length === 0) return { chooser: true }
const remembered = useAuthStore.getState().currentModuleId
if (remembered && modules.some((m) => m.id === remembered)) return enter(remembered)
if (modules.length === 1) return enter(modules[0]!.id)
if (defaultModuleId && modules.some((m) => m.id === defaultModuleId)) return enter(defaultModuleId)
return { chooser: true }
```

The decision order from highest to lowest priority:

1. **No applications assigned**: Returns `{ chooser: true }` so the chooser page renders an empty state.
2. **Restore the last visited application**: `currentModuleId` is the only field in the `auth` store persisted to `localStorage`. If it is still in the user's accessible list, enter it directly so reloads and deep links return to the same application.
3. **Only one application available**: Enter it directly without prompting.
4. **Default application matches**: If the backend's `defaultModuleId` (configurable on the chooser page via `setDefault`) is still in the list, enter it directly.
5. **None of the above**: Returns `{ chooser: true }` and waits on `/module` for the user to pick an application.

Once a target application is chosen, `enter(moduleId)` sends the **4th request**, `personalApi.menu(moduleId)`, and writes `menuTree`, `currentModuleId`, and `routesReady: true` into the `auth` store:

```ts
export async function enter(moduleId: ApiId): Promise<EnterResult> {
  const tree = await personalApi.menu(moduleId)
  useAuthStore.setState({ menuTree: tree, currentModuleId: moduleId, routesReady: true })
  return { chooser: false, moduleId }
}
```

As soon as `menuTree` updates, `DynamicRoutes` recomputes dynamic routes and matches the current URL. When staying on the chooser page, `menuTree` remains empty and `homePath` falls back to `/module`, eliminating the need for a separate guard branch for the chooser.

### Home Path Resolution: `homePath()`

When visiting `/` or after switching applications, `homePath()` computes the landing route in order:

1. The current application's configured `defaultRoute`;
2. The path of the first leaf menu in `menuTree`;
3. If both are empty, falls back to `/module` (avoiding a 404 on an unauthorized path).

### Coalescing Concurrent Requests

In development, React `<StrictMode>` mounts `useEffect` twice, and multiple entry points may invoke `enterInitial()` concurrently. Sharing the in-flight Promise deduplicates these calls and clears the reference immediately on settlement so the next hard refresh fetches fresh data from the backend:

```ts
let inflight: Promise<EnterResult> | null = null

export function enterInitial(): Promise<EnterResult> {
  inflight ??= doEnterInitial().finally(() => {
    inflight = null
  })
  return inflight
}
```

## Switching Apps and Clearing Tabs

Switching applications from the top bar calls `switchModule(moduleId)`:

```ts
export async function switchModule(moduleId: ApiId): Promise<string> {
  await enter(moduleId)
  useTabsStore.getState().clearTabs()
  return homePath(useAuthStore.getState())
}
```

It runs three steps in order: fetches the new application's menu tree and updates the `auth` store, clears tabs left over from the previous application so they do not become dead links, and returns the new home path for the calling component to navigate to.

Tabs are cleared only when switching applications (`switchModule`) and when signing out or changing accounts (`useAuthStore.getState().reset()`). During normal navigation, `web-react/src/layouts/useTabSync.ts` watches `location.pathname` and appends tabs automatically; `/module` outside the layout shell and 404 pages do not create tabs.

## Common Scenarios Checklist

After changing portal, login, or router guard code, verify each entry behavior:

- **Unauthenticated visit to a business deep link**: Redirects straight to `/login`;
- **Account flagged for forced password change**: Locked to `/personal/password`, with manual URL edits bouncing back;
- **Single-app account login**: Skips the chooser and lands directly on the app's home page;
- **Multi-app account without a default**: Stops at `/module` and enters the selected app on click;
- **Hard refresh on a business page**: Restores session and menus at the same URL, with no duplicate initialization requests in the network panel under `StrictMode`;
- **Switching applications**: Clears all previous tabs and makes the new app's home page the first tab.

To see how button-level permissions consume the permission codes and super-admin flag loaded by `enterInitial()`, continue to [Frontend Permissions](/frontend-react/permission).
