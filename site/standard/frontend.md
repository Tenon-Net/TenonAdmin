# Frontend Standards (Vue / React)

TenonAdmin ships two independently maintained frontend templates: `web/` (Vue 3 + Naive UI) and `web-react/` (React 19 + Ant Design 6). Both templates consume the same backend OpenAPI contract without sharing source code. Before building a new business page, start with the shared API, localization, and permission conventions below, then follow the rules for your chosen template. See [Choosing a Frontend Template](/guide/frontend-templates) for template selection guidance.

## Shared Frontend Standards (Vue and React)

The rules in this section apply identically to both templates:

### Generate API Types from OpenAPI — Never Hand-Edit `schema.d.ts`

::: warning Do Not Hand-Edit `src/api/schema.d.ts`
`src/api/schema.d.ts` is generated from the backend OpenAPI document, and manual edits are overwritten on the next generation. After changing backend endpoints or DTOs, start the backend service and run `npm run gen:api` in the target frontend directory (which fetches `/openapi/v1.json`). See the [FAQ](/faq) for why OpenAPI endpoints are disabled by default in production.
:::

### Keep Business APIs and Domain Types in Separate Files

- **Do not append business code to built-in files**: Built-in APIs live in `src/api/index.ts` (`authApi`, `userApi`, `moduleApi`, `menuApi`, and so on) and built-in domain types live in `src/types/api.ts`. Put business modules in dedicated `src/api/<domain>.ts` and `src/types/<module>.ts` files, importing `unwrap`, `pageParams`, and `toPage` from `src/api/index.ts` and `client` from `src/api/client.ts`. This avoids merge conflicts when syncing upstream updates; see [Syncing Upstream Updates (Fork)](/guide/sync-fork).
- **Never call `client` directly from views**: Wrap every HTTP request inside `src/api/`, returning `client.GET/POST(...).then(unwrap<T>)` or `.then(toPage<T>)`.
- **Standardize pagination parameters and responses**: Use PascalCase for query parameter names (`Current`, `Size`, and so on) to match ASP.NET Core model binding and generated types. `pageParams({ page, pageSize })` converts request parameters, and `toPage<T>` maps the backend `PagedList<T>` into the `{ items, total }` shape expected by table components.

### Keep Error Handling in the View Layer

`unwrap` normalizes any non-zero business error code or non-2xx HTTP response into a thrown `ApiError` carrying `code`, `msgKey`, and `args`. Do not swallow exceptions in the API layer—catch them in views or interaction handlers and display the localized message with `translateError(e)`.

### Put Business Copy and Error Messages in `locales/ext/`

- Route all visible UI text through the `t('...')` localization function; never hardcode Chinese or English strings.
- Place business module copy in `src/locales/ext/<locale>/<module>.ts` (for example `src/locales/ext/zh-CN/product.ts` and `en-US/product.ts`). The filename automatically becomes the top-level namespace and is deep-merged by `locales/index.ts` without manual registration.
- Place custom error code messages in `src/locales/ext/<locale>/error.ts`. After stripping the `error.` prefix, keys must match the backend `[MsgKey]` string verbatim. `translateError(e)` resolves messages strictly by `msgKey` and never reads the numeric `code`.

```ts
// src/locales/ext/en-US/error.ts
// Matches backend [MsgKey("error.product.codeDuplicated")]
export default {
  product: {
    codeDuplicated: 'Product code already exists',
  },
}
```

### Treat Frontend Authorization as UI Control Only

Button and menu permission codes come from the exact same source as backend `[RolePermission]`: use normalized routes directly (such as `POST:/api/v1/sys/user`) instead of inventing custom strings. Both templates follow the same client-side evaluation rules: super administrators see all gated elements, while regular users keep gated buttons hidden until their permission list finishes loading. Frontend checks only improve UI clarity and never replace backend endpoint authorization.

### Use `ApiId` for 64-Bit Primary Keys

Backend snowflake primary keys are 64-bit integers. When a value exceeds JavaScript's safe integer range (`Number.MAX_SAFE_INTEGER`), the backend serializes it as a decimal string. Always type entity IDs as `ApiId` (`number | string`) on the frontend, avoid arithmetic or forced `Number(id)` conversions, and keep types consistent when comparing IDs.

### Cross-Origin Requests and Style Tokens

- Set `VITE_API_BASE` at build time only when the frontend and backend are deployed on different origins, and whitelist that origin in `TenonAdmin:Api:Cors:AllowedOrigins` on the backend.
- Use role-level CSS variables in business styles (such as `var(--color-text-primary)` and `var(--gap-card)`) rather than hardcoded colors, spacing values, or low-level grayscale primitives, so light and dark themes switch cleanly.

## Vue Template Standards (`web/`)

The Vue template uses Vue 3, TypeScript, Naive UI, Pinia, Vue Router, vue-i18n, and VueUse, with `@` aliased to `src/`. See [`web/COMPONENTS.md`](https://github.com/Tenon-Net/TenonAdmin/blob/main/web/COMPONENTS.md) for component docs, [`web/DESIGN.md`](https://github.com/Tenon-Net/TenonAdmin/blob/main/web/DESIGN.md) for visual rules, and [Build a Vue Page](/guide/frontend-page) for a complete walkthrough.

- **Components and syntax**: Write all pages and components with `<script setup lang="ts">`. The repository includes the `vuejs-ai/skills` rule set under `.agents/skills/` (covering `vue-best-practices` along with Router, Pinia, testing, and debugging conventions). Follow its Composition API, reactivity boundary, and composable design rules when writing or reviewing Vue code.
- **Directory layout and page shapes**: Place business pages at `views/<module>/<entity>/index.vue`. Reference `views/system/menu/index.vue` for a standard CRUD page (`ProTable` + `FormContainer` + `useConfirm`). Detail pages follow the conventional path `views/**/detail.vue` paired with `DetailPage` and `useTabTitle()`. Extract reusable logic into `composables/use*.ts` decoupled from UI components by default; helpers that genuinely require Naive UI providers (such as `useConfirm` and `useTheme`) are the only exceptions and must be called inside `setup`.
- **Dynamic routes and Pinia state**: `router/routes.ts` defines static routes only. After login, the menu tree is injected into memory as dynamic routes, and logout or app switching updates routes precisely via `registerDynamic` and `resetRouter`. Persist Pinia stores selectively with `pick` (`auth` persists only `currentModuleId`, `tabs` persists to `sessionStorage`, `dict` stays in memory only, and `user` persists in full).

::: danger Never Persist `routesReady` or `menuTree`
Writing `routesReady` or `menuTree` to browser storage skips dynamic route reconstruction after a page refresh, sending users straight to a 404 page. Both values must stay in memory only. See [Routing & Dynamic Menus](/frontend/routing).
:::

- **Button-level permissions (`v-auth`)**: Control button visibility with the `v-auth` directive. Pass a string for a single permission code or an array for multiple codes (OR by default; add the `.and` modifier for AND). When a check fails, `v-auth` hides the element with `display: none` and reacts to permission updates through `watchEffect` instead of removing the DOM node, so buttons reappear automatically when user permissions change. See [Frontend Permissions](/frontend/permission).

```vue
<n-button v-auth="'POST:/api/v1/sys/user'">Add</n-button>
<n-button v-auth.and="['PUT:/api/v1/sys/user', 'POST:/api/v1/sys/role']">Assign</n-button>
```

- **Shared components and styling**: Reuse built-in components such as `ProTable`, `FormContainer`, `StatusSwitch`, `DictSelect`, `DictTag`, `OrgTreeSelect`, `FileUpload`, `UserSelect`, `UserPicker`, `DetailPage`, and `IconPicker` whenever possible. Write component styles with `<style scoped>` and CSS variables; light and dark themes toggle via `<html data-theme="dark">`. See [Themes, Icons & Shared Components](/frontend/appearance).
- **Pre-commit verification (run in `web/`)**:

```bash
npm run lint        # oxlint static check (npm run lint:fix to autofix)
npm run typecheck   # vue-tsc --noEmit type check
npm test            # vitest run unit tests
npm run build       # vue-tsc --noEmit && vite build production build
```

## React Template Standards (`web-react/`)

The React template uses React 19, TypeScript, Ant Design 6, `@ant-design/pro-components`, Zustand, React Router 7, and react-i18next, with `@` aliased to `src/`. See [`web-react/COMPONENTS.md`](https://github.com/Tenon-Net/TenonAdmin/blob/main/web-react/COMPONENTS.md) for component contracts and [Build a React Page](/guide/frontend-page-react) for a complete walkthrough.

- **Function components and table wrappers**: Use function components with strict TypeScript types. Use the project's `<DataTable>` for list pages and `<TreeTable>` for tree tables rather than calling low-level `@ant-design/pro-components` APIs directly in business pages. Pages without search filters must pass `search={false}` to `<DataTable>`. When enabling column persistence, format `persistKey` as `{module}-{page}` (for example `sys-user`) so pages do not overwrite each other's column preferences.
- **Forms, confirmations, and batch actions**: Use `<FormContainer>` for modal and drawer forms (it follows the global form layout preference and locks dismissal while submitting). Use `useConfirm()` for confirmation dialogs and feedback (it relies on `App.useApp()` and must be called inside a component). Use `useBatchDelete()` together with `rowSelection` for batch table deletions.
- **Zustand state and stable selectors**: Subscribe to Zustand stores with granular field selectors (such as `useAuthStore((s) => s.currentModuleId)`) and avoid returning a fresh object or function from a selector on every render. Use `partialize` to persist only specific fields (and, as in Vue, never persist `routesReady` or `menuTree`).
- **Button-level permissions (`<Can>` and `useHasPerm()`)**: Wrap UI elements in `<Can>`, passing a string for one code or an array for multiple codes (OR by default; pass `every` for AND). When checking permissions inside table action columns or conditional logic, use the `useHasPerm()` hook, which subscribes to permission fields selectively so unrelated auth state updates do not trigger re-renders. See [Frontend Permissions](/frontend-react/permission).

```tsx
<Can code="POST:/api/v1/sys/user">
  <Button type="primary">Add</Button>
</Can>

<Can code={['PUT:/api/v1/sys/user', 'POST:/api/v1/sys/role']} every>
  <Button>Assign</Button>
</Can>
```

- **Internationalization caveat**: The React template uses `react-i18next` (`const { t } = useTranslation()`), configured with single-brace interpolation `{name}` and `escapeValue: false` to prevent double escaping. Render the return value of `t(...)` only as JSX text—never pass it into `dangerouslySetInnerHTML`. See [Internationalization (i18n)](/frontend-react/i18n).
- **Pre-commit verification (run in `web-react/`)**:

```bash
npm run lint        # oxlint static check (npm run lint:fix to autofix)
npm run typecheck   # tsc --noEmit type check
npm test            # vitest run unit tests
npm run build       # tsc --noEmit && vite build production build
```
