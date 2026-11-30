# Routing & Dynamic Menus

Business pages in TenonAdmin do not require hand-written route entries. Frontend routes come from two sources: **static routes** fixed at build time, and **dynamic routes** registered at runtime from the active application's menu tree after login. Different users, roles, and applications each receive a route table generated from their own authorized menu tree.

For multi-app selection and per-navigation guard checks, see [Multi-App Portal & Router Guards](/frontend/portal-guards).

```text
staticRoutes (router/routes.ts)            buildRoutesForModule (useAuthMenu.ts)
  ├─ /login                                  Fetch personalApi.menu(moduleId)
  ├─ /oauth/callback                         Flatten the menu tree
  ├─ /mfa/bind                               For each Menu-type node:
  ├─ /module (app chooser)                     component string → /src/views/**/*.vue
  ├─ /initialization-error (retry page)        router.addRoute('layout', { name: 'menu-{id}', ... })
  └─ / → layout (layouts/default.vue)        Then call registerDetailRoutes() for detail.vue
        ├─ /personal (PersonalLayout)
        │    ├─ profile / password / security
        │    └─ sessions / bindings
        ├─ /personal/notice
        └─ /:pathMatch(.*)* (404)

Fixed at build time                          Rebuilt on login, app switch, and page reload
```

## Static routes

`web/src/router/routes.ts` defines module-independent pages: authentication, app selection, the initialization retry screen, the personal center, and the 404 fallback:

```ts
export const staticRoutes: RouteRecordRaw[] = [
  { path: '/login', name: 'login', component: () => import('@/views/login/index.vue'), meta: { public: true } },
  { path: '/oauth/callback', name: 'oauth-callback', component: () => import('@/views/oauth/callback.vue'), meta: { public: true } },
  { path: '/mfa/bind', name: 'mfa-bind', component: () => import('@/views/mfa/index.vue'), meta: { public: true } },
  { path: '/module', name: 'module', component: () => import('@/views/module/index.vue'), meta: { title: 'module.choose' } },
  { path: '/initialization-error', name: 'initialization-error', component: () => import('./InitializationError.vue') },
  {
    path: '/',
    name: 'layout',
    component: () => import('@/layouts/default.vue'),
    children: [
      {
        path: '/personal',
        name: 'personal',
        component: () => import('@/layouts/PersonalLayout.vue'),
        redirect: '/personal/profile',
        children: [/* profile, password, security, sessions, bindings */],
      },
      { path: '/personal/notice', name: 'personal-notice', component: namedPage('personal-notice', () => import('@/views/personal/notice.vue')) },
      { path: '/:pathMatch(.*)*', name: 'not-found', component: namedPage('not-found', () => import('@/views/error/404.vue')), meta: { public: true } },
    ],
  },
]
```

Four design choices stand out here:

- **No static `redirect` on `/`**: A route-level `redirect` runs during route matching, before the global `beforeEach` guard executes. At that point the menu tree has not loaded yet, so the current application's home path is unknown. Instead, `beforeEach` handles `/` and redirects to `auth.homePath`.
- **`/initialization-error` lives outside the menu tree**: If fetching modules or permissions hits a network error or 5xx on reload or deep-link entry, the frontend preserves the authenticated session and shows this static retry page rather than logging the user out.
- **404 is nested under `layout`, not at the top level**: Navigating to an invalid path still keeps the sidebar, tab bar, and logout menu visible instead of stranding the user on a bare screen. `afterEach` also skips `not-found` so it never creates a tab entry.
- **Personal center and `/personal/notice` are static routes**: Profile, password, security, active sessions, account bindings, and personal notifications are available to every signed-in user and enforced by active-session checks on the backend, so they do not need to be duplicated as menu items for every role.

## Dynamic routes: from menu tree to page components

All business pages under `layout` are built by `buildRoutesForModule(moduleId)` in `web/src/composables/useAuthMenu.ts`:

```ts
const views = import.meta.glob([
  '/src/views/**/*.vue',
  '!/src/views/**/components/**',
]) as Record<string, () => Promise<Component>>
const viewKeys = new Set(Object.keys(views))

export async function buildRoutesForModule(moduleId: ApiId): Promise<void> {
  const auth = useAuthStore()
  const tree = await personalApi.menu(moduleId)
  auth.menuTree = tree
  auth.currentModuleId = moduleId

  resetRouter()
  for (const node of flatten(tree)) {
    const route = describeMenuRoute(node, viewKeys)
    if (!route) continue

    if (router.hasRoute(route.name)) router.removeRoute(route.name)
    if (route.kind === 'iframe') {
      router.addRoute('layout', {
        path: route.path,
        name: route.name,
        component: namedPage(route.name, () => import('@/views/embed/iframe.vue')),
        meta: { title: route.title, icon: route.icon, keepAlive: true, iframeSrc: route.iframeSrc },
      })
      registerDynamic(route.name)
      continue
    }

    if (route.kind === 'missing') {
      console.warn('[menu] 缺少视图组件:', route.component)
      router.addRoute('layout', {
        path: route.path,
        name: route.name,
        component: namedPage(route.name, () => import('@/views/error/MissingRoute.vue')),
        meta: { title: route.title, icon: route.icon, keepAlive: true, missingComponent: route.component },
      })
      registerDynamic(route.name)
      continue
    }

    router.addRoute('layout', {
      path: route.path,
      name: route.name,
      component: namedPage(route.name, views[route.viewKey]),
      meta: { title: route.title, icon: route.icon, keepAlive: true },
    })
    registerDynamic(route.name)
  }
  registerDetailRoutes()
  auth.routesReady = true
}
```

The mapping follows four clear rules:

1. **Discovering page components**: At build time, `import.meta.glob` scans `/src/views/**/*.vue` while excluding `components/**` subdirectories inside feature folders.
2. **Resolving menu nodes**: `describeMenuRoute()` (in `composables/authMenuRoute.ts`) processes only `MenuType.Menu` nodes—directories (`Catalog`) and actions (`Button`) do not become routes. A menu's `component` field is a path relative to `src/views/` without the `.vue` suffix; for example, `system/user/index` maps to `/src/views/system/user/index.vue`.
3. **Graceful handling of missing components**: If `component` does not match any key in `views`, the menu is neither silently dropped nor sent to a generic 404. Its original path is preserved, a warning is logged to the console, and `views/error/MissingRoute.vue` renders a diagnostic view showing the missing component path. `useAuthMenu.ts` also exports `viewComponentPaths` to populate the component selector dropdown in Menu Management, preventing typos.
4. **Tracking and teardown**: Every dynamic route is named `menu-{id}` and tracked via `registerDynamic()`. On app switch or logout, `resetRouter()` removes only the tracked dynamic routes while leaving static routes intact.

## External links and embedded pages

`MenuType` has only three values: `Catalog`, `Menu`, and `Button`. External links and embedded iframes do not introduce extra menu types; instead, they reuse the existing `Path` and `Component` fields, with `isHttpUrl()` checking whether a value starts with `http://` or `https://`:

| Desired behavior | Menu configuration | Runtime handling |
| --- | --- | --- |
| Open external link in a new window | Put the full URL in `Path`, leave `Component` empty | `describeMenuRoute()` skips route registration; clicking the menu in the sidebar or global search opens it via `window.open` |
| Embed page inside an iframe | Put an internal route path in `Path`, put the full URL in `Component` | Registers the shared `views/embed/iframe.vue` component and stores the URL in `route.meta.iframeSrc` |

`views/embed/iframe.vue` reads `useRoute().meta.iframeSrc` once during `setup` and keeps it as a constant rather than binding reactively to the global route. Because embedded views are cached inside `keep-alive`, reacting to route changes would cause a cached iframe to recompute its `src` to `undefined` or another page's URL when switching tabs, blanking or reloading the frame in the background.

## Convention-based detail routes

Alongside menu-driven list pages, TenonAdmin supports zero-config detail routes implemented by `registerDetailRoutes()` in `web/src/router/detailRoutes.ts`.

Placing a `detail.vue` file inside any feature directory under `web/src/views/`—for example, `src/views/system/user/detail.vue`—automatically registers it during dynamic route setup as:

- Path: `/system/user/:id/detail`
- Route name: `detail-system-user`
- Meta: `meta: { title: 'common.detail', noCache: true }`

Because `registerDetailRoutes()` runs at the end of `buildRoutesForModule()` alongside menu routes, detail routes are restored automatically on login, app switch, and F5 deep-link reload, avoiding cases where the list page works but refreshing a detail page hits 404.

Keep two points in mind when using convention-based detail routes:

- Detail pages are uncached by default (`meta.noCache: true`) so each visit fetches fresh record data. The tab starts with a generic "Detail" title, and once the record loads you can call `useTabTitle()` to update it to the specific record name (such as a username or ticket number). Only call `useTabTitle()` on standalone detail tabs—never inside an inline detail view expanded on a list page, or it will overwrite the list page's tab title.
- The convention always uses `:id` as the route parameter. If a page needs multiple path parameters or custom parameter names, declare an explicit static route in `router/routes.ts` instead.

## Page caching and named wrappers

Multi-tab caching is configured in `web/src/layouts/default.vue`:

```vue
<keep-alive :include="tabs.cachedNames" :exclude="tabs.excludeName">
  <component :is="Component" v-if="rvShow" :key="activeKey" />
</keep-alive>
```

`<keep-alive>` matches `:include` against each rendered component's `name`. For `<script setup>` components, Vue infers `name` from the filename. With dozens of `index.vue` files across the project, inferred names collide with one another and never match dynamic route names like `menu-{id}`. `web/src/router/namedPage.ts` resolves this with a wrapper helper:

```ts
export function namedPage(name: string, loader: AsyncComponentLoader) {
  const hit = cache.get(name)
  if (hit?.loader === loader) return hit.comp

  const inner = defineAsyncComponent({ loader, loadingComponent: LOADING, delay: 0 })
  const comp = defineComponent({ name, render: () => h('div', { class: 'page-view' }, h(inner)) })
  cache.set(name, { loader, comp })
  return comp
}
```

`namedPage` solves three problems at once:

1. **Aligns component names with route names**: The outer wrapper component's `name` matches the route name exactly, allowing `tabs.cachedNames` (a list of tab route names) to target `<keep-alive>` accurately.
2. **Preserves caches across menu rebuilds**: Wrapper components are memoized in a `Map` by route name and recreated only if the underlying `loader` reference changes. Because `import.meta.glob` returns a stable `loader` function per file, editing an unrelated menu and rerunning `buildRoutesForModule()` keeps existing component references intact so open tabs are not forced to remount.
3. **Guarantees a single-element root for transitions**: Wrapping the lazy component inside `<div class="page-view">` with an immediate loading placeholder (`delay: 0`) ensures `<transition mode="out-in">` works safely even when a business page template has multiple root elements (such as main content alongside sibling modals).

Together with `stores/tabs.ts`, tab caching has two additional safeguards:

- The `cachedNames` getter excludes `noCache` tabs and filters out stale route names where `router.hasRoute(name)` is `false`, preventing invalid cache targets during menu rebuilds.
- Refreshing the active tab via `refreshTab(name)` writes the route name to `excludeName` and increments `reloadKey`. The layout watches this change and briefly unmounts and remounts the view with `v-if`, bypassing `<keep-alive>` cleanly.

::: tip Navigation loading bar and browser title
Every navigation start, completion, and failure drives `lib/loadingBar` automatically, giving visual feedback during lazy chunk loads and F5 route rebuilds. `document.title` does not change on route transitions; it is updated only on app mount and when site settings change.
:::

## Common troubleshooting

- **Clicking a menu shows "Missing view component"**: Check that the menu's component path omits both `src/views/` and `.vue`, and that the target file is not inside a `components/` subdirectory.
- **Refreshing a page lands on 404**: Verify that the user's role has permission for that menu and that the menu belongs to the active application. If startup API calls fail, the app should stay on `/initialization-error` rather than 404.
- **Filter state resets after switching tabs**: Confirm that the route is not a detail page marked `meta.noCache: true`, and that no two menus share the same route path.

To build a business page from scratch with menus and permissions configured end to end, see [Add a Vue Business Page](/guide/frontend-page).
