# Routing and Dynamic Menus

The route table in `web-react/` combines a static shell with dynamic menus and passes the result directly to React Router's `useRoutes`. Whenever `menuTree` updates in Zustand after signing in, switching applications, or refreshing the page, `useRoutes` automatically recomputes and matches the current URL without maintaining a manual business route table.

```text
Top-level routes (App.tsx)
  ├─ /login              Login page (public)
  ├─ /oauth/callback     Third-party OAuth callback (public)
  ├─ /mfa/bind           MFA binding page (public)
  └─ /*  → <Protected>
        ├─ /module       App chooser (full-screen, outside layout shell)
        └─ <LayoutShell>
              ├─ ...buildRoutes(menuTree)   Dynamic routes derived from menus
              ├─ ...buildDetailRoutes()     Convention-based detail routes
              ├─ <PersonalLayout>           Personal center layout (5 sub-pages)
              ├─ /personal/notice           Notifications page
              ├─ /  → <Navigate to={home}>  App home redirect
              └─ *  → <NotFoundPage>        In-shell 404
```

## Static Route Structure

Public routes live in `web-react/src/App.tsx`, while static routes inside the protected area live in `DynamicRoutes` within `web-react/src/router/Protected.tsx`:

```tsx
const routes = useMemo(
  () => [
    { path: '/module', element: <ModuleChooser /> },
    {
      element: <LayoutShell />,
      children: [
        ...buildRoutes(menuTree),
        ...buildDetailRoutes(),
        {
          element: lazyEl(PersonalLayout),
          children: [
            { path: '/personal', element: <Navigate to="/personal/profile" replace /> },
            { path: '/personal/profile', element: lazyEl(ProfilePage) },
            { path: '/personal/password', element: lazyEl(PasswordPage) },
            { path: '/personal/security', element: lazyEl(SecurityPage) },
            { path: '/personal/sessions', element: lazyEl(SessionsPage) },
            { path: '/personal/bindings', element: lazyEl(BindingsPage) },
          ],
        },
        { path: '/personal/notice', element: lazyEl(NoticePage) },
        { path: '/', element: <Navigate to={home} replace /> },
        { path: '*', element: lazyEl(NotFoundPage) },
      ],
    },
  ],
  [menuTree, home],
)
return useRoutes(routes)
```

Key conventions:

- **Dynamic redirect on `/`**: `home` is computed by `homePath()` from the active application and `menuTree`. While menus are still loading or if an application has no menus configured, it falls back to `/module`; once menus arrive, it redirects to the application's home page.
- **404 stays inside the layout shell**: The catch-all `*` route sits beneath `<LayoutShell>`, so visiting an unknown path preserves the header, sidebar, and tab bar for easy navigation back.
- **Static `/module` beats wildcard `*`**: React Router ranks matches by route specificity, so the exact path `/module` always wins over `*` and never falls through to the shell's 404 page.
- **Personal center bypasses menu configuration**: The six personal pages (profile, password, security, login sessions, third-party bindings, and notifications) are available to every signed-in user (enforced via `[ActiveSession]` on the backend). Users reach them from the header avatar menu and notification bell without adding menu entries or granting them per role.

## Dynamic Routes: Generating Page Routes from the Menu Tree

`buildRoutes(menuTree)` flattens the backend menu tree and generates routes only for nodes of type `MenuType.Menu` that define a `path`. Directories (`Catalog`) only organize the sidebar hierarchy, and buttons (`Button`) only control permissions; neither creates a route.

Route construction is split into two layers:

- **Decision layer (`web-react/src/router/menuRoutes.ts`)**: `menuToRouteDescriptors(tree, hasView)` determines whether each menu node produces a regular page (`view`), an embedded page (`iframe`), a missing-component notice (`missing`), or should be skipped (such as external links). Because it avoids filesystem and global dependencies, it is straightforward to unit-test.
- **Rendering layer (`web-react/src/router/buildRoutes.tsx`)**: `buildRoutes` turns descriptors into React Router `RouteObject` items, loads regular views on demand with `React.lazy` and `Suspense`, caches lazy component instances to avoid recreating them, and stores route name, title, and icon on `handle` for the layout shell.

### Component Path Mapping Rules

`buildRoutes.tsx` scans `src/views/**/*.tsx` with Vite's `import.meta.glob` to build a component map. A menu's `component` field only needs the path relative to `src/views/` without the `.tsx` extension:

```text
Menu component: system/user/index
Local file:     web-react/src/views/system/user/index.tsx
```

`buildRoutes.tsx` also exports `viewComponentPaths`, feeding valid scanned page paths directly into the **Component Path** dropdown in Menu Management to reduce typos.

If a menu points to a nonexistent `component`, the route is still registered, renders the `MissingRoute` alert component, and logs a `console.warn` naming the missing path—making issues much easier to spot than a generic 404.

### Glob Exclusion List

`import.meta.glob` explicitly excludes files that should never be selected as menu targets:

```ts
const views = import.meta.glob<ViewModule>([
  '/src/views/**/*.tsx',
  '!/src/views/**/*.spec.tsx',
  '!/src/views/**/components/**',
  '!/src/views/login/**',
  '!/src/views/module/**',
  '!/src/views/oauth/**',
  '!/src/views/error/**',
  '!/src/views/embed/**',
  '!/src/views/personal/**',
  '!/src/views/_placeholder/**',
  '!/src/views/**/detail.tsx',
])
```

- Test files (`*.spec.tsx`) and internal page subcomponents (`**/components/**`) are not standalone menu pages.
- `login/`, `module/`, `oauth/`, `error/`, `embed/`, and `personal/` are already imported statically or through dedicated entry points; scanning them into the dynamic glob would hurt code-splitting and expose context-dependent internal views in the menu dropdown.
- `**/detail.tsx` is handled by the separate detail-route mechanism.

When adding a new static route page, remember to add its directory to this exclusion list.

## External Links and Embedded iframe Menus

There are only three menu types: `Catalog`, `Menu`, and `Button`. External links and embedded iframes do not introduce extra types; instead, `isHttpUrl()` checks whether `path` or `component` starts with `http://` or `https://`:

| Use case | Menu configuration | Runtime behavior |
|---|---|---|
| Open an external link in a new tab | Set `path` to a full `http(s)://...` URL and leave `component` empty | `buildRoutes` skips creating an internal route; the sidebar still renders the item and calls `window.open` on click |
| Embed an external page inside the admin layout | Set `path` to an internal path (e.g. `/docs/help`) and `component` to a full `http(s)://...` URL | Registers an internal route rendering the shared `IframeView` component with `component` passed as `src` |

## Convention-Based Detail Routes

When a feature needs a standalone URL, refresh-safe deep links, or multiple record details open in parallel tabs, create a `detail.tsx` file inside the module directory. `web-react/src/router/detailRoutes.tsx` scans `src/views/**/detail.tsx` automatically and registers `/<directory-path>/:id/detail`:

```text
File path:       web-react/src/views/system/user/detail.tsx
Generated route: /system/user/:id/detail
```

Detail pages follow these rules:

- The route parameter is always named `id` and read with `useParams()`;
- No entry in **Menu Management** is required; hard refreshes and direct URL visits match cleanly;
- Tabs are keyed by full `pathname`, so multiple records with different IDs can stay open side by side;
- The default tab title is `common.detail`; after loading the record, call `useTabsStore.getState().setTitle(pathname, record.name)` to display its actual name;
- Detail routes default to `noCache`, unmounting when you leave and refetching fresh data when you return.

For lightweight details that do not need a standalone URL, prefer a drawer or modal; add `detail.tsx` only when shareable links or side-by-side record tabs are needed. If you need custom parameter names or multiple detail pages in the same directory, define explicit static routes instead.

## Multi-Tab Navigation and Page Caching

The content area implements multi-tab caching in `web-react/src/layouts/KeepAliveOutlet.tsx`, holding open cacheable tab elements in a `Map<path, ReactNode>`:

- **Preserve state across tab switches**: Inactive cached pages are hidden with `display: none` instead of unmounted, keeping form drafts, filters, and local component state intact when switching back.
- **Restore scroll position**: Hiding a page blurs any active input inside it and saves the scroll offset of `.shell-page`; switching back restores the saved offset.
- **Uncached pages**: Routes marked `noCache` (such as detail pages) skip the cache `Map`, unmounting on leave and refetching on revisit.
- **Release memory on tab close**: Closing a tab clears its cached node, saved scroll offset, and refresh version.
- **Refresh the active tab**: Clicking tab refresh (`refreshTab`) increments that path's version number and removes its cache entry, changing the container `key` so React fully unmounts and remounts the component.
- **React to active state**: If a cached page runs timers, polling, or custom animations that should pause while hidden, call `useCachedPageActive()` to check whether the page is currently active.

::: tip Page title and progress bar
Route transitions do not display a top progress bar. The browser tab's `document.title` updates only when site configuration loads at startup or when the title is saved in system configuration, not on every route change.
:::

## Common Troubleshooting

- **Clicking a menu shows "Missing view component"**: Verify that the menu's `component` matches the relative path under `src/views/` (without `.tsx`), and confirm the file is not inside an excluded folder such as `components/`.
- **Refreshing a dynamic page directly results in 404**: Check that the menu is assigned to the current role and that `enterInitial()` successfully loaded the application's menu tree; see [Multi-App Portal and Router Guards](/frontend-react/portal-guards) for the guard and portal recovery flow.
- **External link does nothing or opens as an internal page**: Verify that external links place the full URL in `path` with `component` left empty, whereas embedded iframes place an internal path in `path` and the full URL in `component`.
