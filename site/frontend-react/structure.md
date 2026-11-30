# Project Structure and Startup

`web-react/` is a standalone admin frontend built with React 19, TypeScript, Ant Design 6, Zustand, and React Router 7, using Vite as both dev server and bundler. Knowing what each directory owns, how startup runs, and how the dev proxy is wired helps you locate the right files quickly when building features.

## Quick Start

Confirm the backend is running at `http://localhost:5100` (for example, `dotnet run --project backend/samples/MinimalHost`), then start the frontend from the repository root:

```bash
npm --prefix web-react install
npm --prefix web-react run dev
```

The dev server listens on `http://localhost:5174` by default. After opening the browser and signing in, you can map the interface directly to source directories: the top bar, sidebar, and tabs live in `layouts/`, business pages in `views/`, API wrappers in `api/`, login state and UI preferences in `stores/`, and routing and guards in `router/`.

[![React admin interface](/screenshots/react-admin.png)](/screenshots/react-admin.png)

## Directory Layout

All paths below are relative to `web-react/src/`:

| Directory | Responsibility |
|---|---|
| `api/` | `client.ts` (`openapi-fetch` client with auth, refresh, and reauth middlewares), `index.ts` (API functions grouped by domain), and `schema.d.ts` (types auto-generated from OpenAPI) |
| `assets/` | `svg/` (local custom SVG icons) and `icons.generated.json` (offline subset of common icons generated automatically before build) |
| `components/` | Frequently reused business components such as `DataTable`, `TreeTable`, `FormContainer`, `Can`, `StatusSwitch`, and `DictSelect` |
| `composables/` | Module-level logic independent of component lifecycles, including portal initialization, app switching, and SignalR realtime notification subscriptions |
| `hooks/` | Custom hooks that rely on React component context, such as `useConfirm` and `useBatchDelete` |
| `layouts/` | Main admin layout shell (header, sidebar, tab bar, keep-alive container, settings drawer, menu search, and notification bell) plus the secondary personal center layout |
| `lib/` | Global third-party initialization, including offline icon registration (`icons.ts`), Markdown XSS sanitization (`markdown.ts`), and on-demand ECharts registration (`echarts.ts`) |
| `locales/` | `i18next` instance and Chinese/English dictionaries; custom business copy placed under `locales/ext/` merges automatically |
| `motion/` | Motion runtime controls and page entrance animation helpers |
| `router/` | `buildRoutes.tsx` (menu tree to routes), `menuRoutes.ts` (menu routing rules), `detailRoutes.tsx` (convention-based detail routes), `Protected.tsx` (protected-area guard), and `MissingRoute.tsx` |
| `stores/` | Zustand stores (`app`, `auth`, `user`, `dict`, `site`, `tabs`), selectively persisted to `localStorage` as needed |
| `styles/` | Global stylesheets: `tokens.css` (design tokens), `motion.css` (motion variables), `chrome.css` (layout styles and base reset), and `code.css` (code block syntax colors) |
| `theme/` | Bridge from CSS variables to Ant Design themes: `antd-theme.ts`, `useAntdTheme.ts`, `accents.ts`, `mix.ts`, and site-wide grayscale `useDocumentGrayscale.ts` |
| `types/` | Hand-written domain types for pages and business logic (`menu.ts`, `api.ts`) |
| `utils/` | General utilities: error translation (`error.ts`), chunked upload (`chunkUpload.ts`), tree building (`tree.ts`), URL helpers (`url.ts`), and more |
| `views/` | Business page components organized by module |

At the root of `src/`, `main.tsx` and `App.tsx` split initialization into two layers: `main.tsx` handles global styles and singleton setup, while `App.tsx` handles the React Provider tree and top-level routing.

## Startup and Assembly Order

### Entry File: `main.tsx`

Before mounting the React application, `web-react/src/main.tsx` loads global stylesheets, initializes i18n, registers offline icon sets, and configures Markdown XSS filtering:

```tsx
import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import '@/styles/tokens.css'
import '@/styles/motion.css'
import '@/styles/chrome.css'
import '@/styles/code.css'
import '@/locales'
import { setupIcons } from '@/lib/icons'
import { setupMarkdown } from '@/lib/markdown'
import App from './App'

setupIcons()
setupMarkdown()

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App />
  </StrictMode>,
)
```

Stylesheet imports must come before `import App`. ES modules execute in declaration order, and the theme bridge reads CSS variables defined in `tokens.css` via `getComputedStyle`. Placing styles after `App` can return empty values during module evaluation, causing Ant Design to fall back to default colors.

### Root Component: `App.tsx`

`web-react/src/App.tsx` assembles global configuration, Ant Design context, top-level routes, and the sensitive-operation reauthentication modal:

```tsx
export default function App() {
  const dark = useAppStore(isDark)
  const accent = useAppStore((s) => s.accent)
  const density = useAppStore((s) => s.density)
  const locale = useAppStore((s) => s.locale)
  const motionMode = useAppStore(effectiveMotionMode)

  useMotionRuntime()
  const themeConfig = useAntdTheme({ dark, accent, density, motionMode })
  useDocumentGrayscale()

  useEffect(() => {
    void useSiteStore.getState().load().then(() => {
      const { title } = useSiteStore.getState().site
      if (title) document.title = title
    })
  }, [])

  return (
    <ConfigProvider theme={themeConfig} locale={locale === 'en-US' ? antdEnUS : antdZhCN}>
      <AntdApp>
        <BrowserRouter>
          <Suspense fallback={routeFallback}>
            <Routes>
              <Route path="/login" element={<LoginPage />} />
              <Route path="/oauth/callback" element={<CallbackPage />} />
              <Route path="/mfa/bind" element={<MfaBindPage />} />
              <Route path="/*" element={<Protected />} />
            </Routes>
          </Suspense>
        </BrowserRouter>
        <ReauthModal />
      </AntdApp>
    </ConfigProvider>
  )
}
```

Key design choices:

- **Per-field Zustand subscriptions**: `App` subscribes separately to `dark`, `accent`, `density`, `locale`, and `motionMode` instead of the entire `app` store, preventing unrelated changes such as collapsing the sidebar from rebuilding the whole `ConfigProvider`.
- **Synchronized dual-layer localization**: The `locale` prop on `ConfigProvider` controls Ant Design's built-in components (pagination, empty states, date pickers, etc.) and derives from `app.locale` alongside `react-i18next`, avoiding mixed-language UI.
- **`<AntdApp>` nested inside `<ConfigProvider>`**: Supplies the `message`, `modal`, and `notification` context required by `App.useApp()`, which hooks like `useConfirm` and `<ReauthModal />` depend on.
- **Only three top-level public routes**: `/login` (sign-in page), `/oauth/callback` (third-party login callback), and `/mfa/bind` (multi-factor authentication binding). All other paths fall under `/*` and are handled by `<Protected />` for login guards, dynamic menus, and the layout shell.
- **Site title sync**: Calls `useSiteStore.getState().load()` once on mount to fetch anonymous site branding and writes `title` to `document.title`.

## Dev Proxy and Environment Variables

`web-react/vite.config.ts` configures proxies for both dev and preview modes so the browser only talks to `http://localhost:5174`:

```ts
const apiTarget = process.env.TENON_API_TARGET ?? 'http://localhost:5100'

export default defineConfig({
  server: {
    port: 5174,
    strictPort: true,
    proxy: {
      '/api': { target: apiTarget, changeOrigin: true },
      '/openapi': { target: apiTarget, changeOrigin: true },
      '/hub': { target: apiTarget, changeOrigin: true, ws: true },
    },
  },
  preview: {
    port: 5174,
    strictPort: true,
    proxy: {
      '/api': { target: apiTarget, changeOrigin: true },
      '/openapi': { target: apiTarget, changeOrigin: true },
      '/hub': { target: apiTarget, changeOrigin: true, ws: true },
    },
  },
})
```

- **Fixed port `5174`**: `strictPort: true` causes Vite to fail loudly instead of silently shifting ports if `5174` is already occupied, keeping scripts and bookmarks from hitting the wrong service.
- **Switch backend with `TENON_API_TARGET`**: Defaults to `http://localhost:5100`. Set `TENON_API_TARGET` before starting Vite to point at another host or port.
- **Realtime notification proxy**: `/hub` enables `ws: true` to forward SignalR WebSocket connections.
- **Same-origin access**: The backend denies CORS requests by default. Local development relies on the Vite proxy for same-origin access; see [Deployment Guide](/guide/deployment/) for production reverse-proxy and cross-origin options.
- **Path alias and app version**: `resolve.alias` maps `@` to `./src`. At build time, `version` from `package.json` is injected as `__APP_VERSION__` and displayed in the login footer.

## Common Scripts

Run these commands inside `web-react/` (or add `--prefix web-react` from the repository root):

| Command | Description |
|---|---|
| `npm run dev` | Starts the dev server (`:5174`); `predev` runs `gen:icons` automatically |
| `npm run build` | Type-checks and builds production assets into `dist/`; `prebuild` runs `gen:icons` automatically |
| `npm run preview` | Previews the `dist/` production build locally (`:5174`, with the same proxy rules) |
| `npm run test` | Runs Vitest unit tests |
| `npm run test:watch` | Runs Vitest unit tests in watch mode |
| `npm run test:e2e` | Runs Playwright end-to-end tests |
| `npm run lint` | Runs static analysis with `oxlint` |
| `npm run lint:fix` | Automatically fixes fixable issues with `oxlint --fix` |
| `npm run typecheck` | Runs `tsc --noEmit` type checking |
| `npm run gen:api` | Runs `scripts/gen-api.mjs` to generate `src/api/schema.d.ts` from `/openapi/v1.json` |
| `npm run gen:icons` | Runs `scripts/generate-icon-subset.mjs` to scan source files and generate `src/assets/icons.generated.json` |

::: tip Automatic icon subset generation
`predev` and `prebuild` already chain `gen:icons`, so you do not need to run it manually during normal development or builds. Only run `npm run gen:icons` by hand when you add backend menu icons to `scripts/icon-manifest.json` and want to verify the generated output right away.
:::

::: warning `gen:api` requires a running backend
`npm run gen:api` fetches `${TENON_API_TARGET}/openapi/v1.json` (default `http://localhost:5100/openapi/v1.json`), so make sure the backend is running first. Never edit the generated `src/api/schema.d.ts` manually.
:::

## Startup Checklist

After running the project for the first time, verify the following before starting feature work:

- Opening `http://localhost:5174` loads the login page and lets you sign in;
- Network requests go to `:5174/api/...` and realtime notifications connect through `:5174/hub`;
- Changing language, dark theme, or UI density persists across a page refresh;
- The browser console has no errors.

Next, continue to [Routing and Dynamic Menus](/frontend-react/routing) or [HTTP Request Layer](/frontend-react/request).
