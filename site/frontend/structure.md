# Project Structure & Startup

The Vue frontend template lives in the `web/` directory and is built with Vue 3, Vite, Pinia, Vue Router, and Naive UI. Knowing how its directories are organized, in what order plugins initialize, and how the dev proxy routes traffic makes it easy to locate pages, stores, HTTP logic, and global styles.

For system-level design topics such as data scope and service replaceability, see [Core Concepts](/guide/concepts) and [Backend Architecture](/backend/architecture). For page coding conventions, see [Frontend Standards](/standard/frontend). To wire up your first page right away, start with [Vue Single-Page Quickstart](/frontend/getting-started) or the full walkthrough in [Add a Vue Business Page](/guide/frontend-page).

## Startup and common commands

Start the backend service first, then launch the Vue dev server:

```bash
dotnet run --project backend/samples/MinimalHost
npm --prefix web install
npm --prefix web run dev
```

The default URL is `http://localhost:5175` (check the terminal output if your port configuration differs). After signing in, the UI maps directly to the source tree: the header and sidebar live in `layouts/`, business views live in `views/`, API calls go through `api/`, and post-reload session and menu recovery are handled by `stores/` and `router/`.

[![Mapping between Vue UI regions and source directories](/screenshots/vue-admin.png)](/screenshots/vue-admin.png)

Common npm scripts in `web/` (add `--prefix web` when running from the repository root):

| Script | Underlying command | Description |
| --- | --- | --- |
| `npm run dev` | `vite` | Starts the dev server on port `5175` by default; runs `gen:icons` automatically beforehand |
| `npm run build` | `vue-tsc --noEmit && vite build` | Type-checks and builds production assets; runs `gen:icons` automatically beforehand |
| `npm run preview` | `vite preview` | Previews the production build on port `5175` with the same local proxy rules |
| `npm run lint` | `oxlint` | Runs static code linting |
| `npm run lint:fix` | `oxlint --fix` | Automatically fixes lint issues where possible |
| `npm run typecheck` | `vue-tsc --noEmit` | Runs TypeScript and Vue template type checking only |
| `npm run test` | `vitest run` | Runs unit tests |
| `npm run test:e2e` | `playwright test` | Runs end-to-end tests |
| `npm run gen:api` | `node scripts/gen-api.mjs` | Fetches `/openapi/v1.json` from a running backend and generates `src/api/schema.d.ts` |
| `npm run gen:icons` | `node scripts/generate-icon-subset.mjs` | Regenerates the local offline icon subset |

::: warning Start the backend before running `gen:api`
`gen:api` runs in Node and requests `${TENON_API_TARGET}/openapi/v1.json` directly from a live backend (`http://localhost:5100` by default), so the backend must already be running. Each run overwrites `src/api/schema.d.ts` completely—do not edit it by hand.
:::

Two Windows batch scripts are also included at the repository root for quick local stack control:

| Script | Purpose |
| --- | --- |
| `dev.bat` | Starts the backend (`:5100`), Vue template (`:5175`), and React template (`:5174`) in separate windows |
| `stop.bat` | Stops processes listening on ports `5100`, `5173`, and `5174`; if the Vue template on `:5175` is still running, stop it manually in its terminal window |

## Directory layout

All paths below are relative to `web/src/`:

| Directory | Responsibility |
| --- | --- |
| `api/` | `client.ts` (typed client plus auth, refresh, and reauthentication middlewares), `index.ts` (domain-grouped API functions), and generated `schema.d.ts` |
| `assets/` | Static assets such as local SVGs |
| `components/` | Shared reusable components (ProTable wrapper, FormContainer, dictionary selectors, etc.; see `web/COMPONENTS.md`) |
| `composables/` | Reusable composables (menu route building, multi-app switching, theme and site settings, etc.) |
| `directives/` | Custom directives; `auth.ts` provides `v-auth` to show or hide elements by permission code |
| `layouts/` | Global layout shell: top bar, sidebar, tab bar, and settings drawer |
| `lib/` | Global setup helpers for offline icon registration, loading bar bridging, and Markdown XSS filtering |
| `locales/` | Chinese and English locale dictionaries plus the `vue-i18n` instance |
| `router/` | Static routes (`routes.ts`), router guards and dynamic route lifecycle (`index.ts`), convention-based detail routes, and initialization error page |
| `stores/` | Pinia stores (`app`, `user`, `auth`, `tabs`, etc.) |
| `styles/` | Design tokens (`tokens.css`), motion styles (`motion.css`), and global base CSS (`index.css`) |
| `theme/` | Naive UI theme configuration, accent presets, and color-mixing helpers |
| `types/` | Hand-written domain types (such as `menu.ts`, and `ApiId` / DTO aliases in `api.ts`) |
| `utils/` | General utilities (error translation in `error.ts`, chunked file upload, tree helpers, ID parsing, etc.) |
| `views/` | Business page components organized into subdirectories by module |

At the top of `web/src/`, `main.ts` and `App.vue` wire all of these pieces together into the running app.

## Bootstrap and assembly order

`web/src/main.ts` imports three stylesheets first (`styles/tokens.css`, `styles/motion.css`, and `styles/index.css`), then initializes plugins in a fixed order before mounting the root component:

```ts
const pinia = createPinia()
pinia.use(piniaPluginPersistedstate)

const app = createApp(App)
app.use(pinia) // Must be registered before router: route guards read from stores
app.use(router)
app.use(i18n)
app.directive('auth', vAuth)

app.provide(PRO_TABLE_DEFAULTS, createProTableDefaults({ labels: computed(...) }))
setupIcons()
setupMarkdown()
app.mount('#app')
```

Each step and its ordering requirement:

1. **Install Pinia and the persistence plugin**: Must run before `router`, because navigation guards read from the `user` and `auth` stores on the very first navigation.
2. **Install Router and i18n**: Enables routing and localization across the app.
3. **Register the global `v-auth` directive**: Lets business pages control button visibility using permission codes.
4. **Provide ProTable default labels**: Supplies `computed` localized labels via `PRO_TABLE_DEFAULTS` (search, reset, refresh, density, column settings, etc.). Switching locales recalculates them automatically so list pages do not need to pass `:labels` manually.
5. **Run `setupIcons()`**: Synchronously registers common offline icons and local SVGs, while loading remaining icon sets offline on demand without making runtime CDN requests.
6. **Run `setupMarkdown()`**: Installs XSS sanitization before notification rich text renders and disables unnecessary online extensions.
7. **Mount to `#app`**: Renders the root component `App.vue`.

The root component `web/src/App.vue` hosts global UI providers and runtime synchronization:

- Wraps the app in `n-config-provider`, binding the theme and overrides from `useTheme()`, and switching Naive UI's Chinese/English locale and date locale based on `app.locale`.
- Nests `n-loading-bar-provider` (containing `<LoadingBarBridge />` so router guards can drive the top loading bar), `n-message-provider`, and `n-dialog-provider`.
- Renders `<router-view />` and the global `<ReauthModal />` inside the dialog provider (opened by the request middleware when a sensitive operation returns HTTP 403 with business code `40024`).
- Calls `useSite().loadSite()` on mount to load anonymous site branding and updates `document.title` when `site.title` is configured.
- Watches `app.locale` with `immediate: true` and keeps `i18n.global.locale.value` synchronized so language switches take effect immediately.

## Dev proxy and environment variables

`web/vite.config.ts` configures proxy forwarding for both the dev server and the preview server:

```ts
const apiTarget = process.env.TENON_API_TARGET ?? 'http://localhost:5100'

export default defineConfig({
  server: {
    host: true,
    port: 5175,
    strictPort: true,
    proxy: {
      '/api': { target: apiTarget, changeOrigin: true },
      '/openapi': { target: apiTarget, changeOrigin: true },
      '/hub': { target: apiTarget, changeOrigin: true, ws: true },
    },
  },
  preview: {
    port: 5175,
    strictPort: true,
    proxy: {
      '/api': { target: apiTarget, changeOrigin: true },
      '/openapi': { target: apiTarget, changeOrigin: true },
      '/hub': { target: apiTarget, changeOrigin: true, ws: true },
    },
  },
})
```

Four details matter here:

- **Fixed port without silent fallback**: Both `server` and `preview` set `strictPort: true`. If `5175` is already in use, Vite exits with an error instead of silently moving to another port and colliding with the React template (`:5174`).
- **Three proxied paths**: Browser traffic to `/api` (business APIs), `/openapi` (OpenAPI documents), and `/hub` (SignalR real-time notification WebSockets with `ws: true`) is forwarded same-origin to the backend, satisfying the backend's default deny-all CORS policy.
- **Switching the backend target**: Setting `TENON_API_TARGET` updates both the Vite proxy target and the URL used by `npm run gen:api`. Both default to `http://localhost:5100`.
- **Build-time app version**: `vite.config.ts` reads `version` from `package.json` at build time and injects `__APP_VERSION__`, displayed in the login footer. It is baked into the bundle and does not depend on any backend endpoint.

::: tip Developing sibling component packages locally
If you are modifying `tenon-naive-iconify-picker` or `tenon-naive-pro-table` locally alongside this repo, set `NIP_LOCAL=1` or `NPT_LOCAL=1` before running `npm run dev`. Vite will alias those package names to the sibling source directories with HMR enabled. Ordinary feature work does not need these flags.
:::

## Confirming a healthy startup

Three quick checks show that the local environment is healthy: after signing in and opening any menu page, `/api/...` requests in the Network panel target the frontend's own origin and return data normally; toggling the theme or language persists across a browser refresh; and the `/hub` connection used for notifications establishes without CORS errors.

Once you are familiar with the layout and startup sequence, continue with [Routing & Dynamic Menus](/frontend/routing) and [HTTP Request Layer](/frontend/request).
