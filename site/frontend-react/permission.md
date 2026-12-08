# Frontend Permissions

TenonAdmin uses normalized backend routes—such as `POST:/api/v1/sys/user`—directly as permission codes, so the frontend and backend share one vocabulary without maintaining an extra mapping table. In `web-react/`, button- and section-level access control runs through the `<Can>` component and the `useHasPerm()` hook: authorized content renders normally, while unauthorized content returns `null` and never enters the DOM.

::: warning Frontend permissions only control the UI
`<Can>` and `useHasPerm()` only hide or disable controls that the current user cannot invoke. Authoritative access checks always run on the server via the `[RolePermission]` filter, and unauthorized requests receive HTTP 403 even if the UI is bypassed.
:::

## Quick Usage: `<Can>` and `useHasPerm()`

### 1. Wrapping Gated Buttons with `<Can>`

The most common pattern is showing or hiding toolbar buttons by permission code (implementation in `web-react/src/components/Can.tsx`):

```tsx
import { Button } from 'antd'
import { Can } from '@/components/Can'

// Single permission code
<Can code="POST:/api/v1/sys/user">
  <Button type="primary" onClick={openAdd}>Add</Button>
</Can>

// Multiple codes: renders if any code matches (OR by default)
<Can code={['PUT:/api/v1/sys/user/{id}', 'DELETE:/api/v1/sys/user/{id}']}>
  <Button>Manage</Button>
</Can>

// Pass `every` to require all codes to match (AND)
<Can code={['GET:/api/v1/sys/user/page', 'POST:/api/v1/sys/user/export']} every>
  <Button>Export Users</Button>
</Can>
```

The implementation of `<Can>` is minimal:

```tsx
export function Can({
  code,
  every = false,
  children,
}: {
  code: string | string[]
  every?: boolean
  children: ReactNode
}) {
  const has = useHasPerm()
  const codes = Array.isArray(code) ? code : [code]
  const ok = every ? codes.every(has) : codes.some(has)
  return ok ? <>{children}</> : null
}
```

When the check fails, `<Can>` returns `null`, so React does not create DOM nodes for the gated elements.

### 2. Handling Complex Conditions and Disabled States with `useHasPerm()`

In table action columns, dropdown menus, or status switches, you often need to combine permission codes with row-level business state (for example, disallowing deletion or disabling of a super-admin row). Call `useHasPerm()` once at the top of the component to get the predicate function:

```tsx
import { Button, Dropdown, Space, type MenuProps } from 'antd'
import { useHasPerm } from '@/stores/auth'
import { StatusSwitch } from '@/components/StatusSwitch'

const has = useHasPerm()

// 1. Combine permission codes with business conditions (e.g., super-admin rows cannot be deleted)
const canEdit = has('PUT:/api/v1/sys/user/{id}')
const canDelete = !record.isSuperAdmin && has('DELETE:/api/v1/sys/user/{id}')

// Action column rendering
<Space size={4}>
  {canEdit && <Button type="link" size="small" onClick={() => openEdit(record)}>Edit</Button>}
  {canDelete && <Button type="link" size="small" danger onClick={() => handleDelete(record)}>Delete</Button>}
</Space>

// 2. Filter dropdown items by permission; hide the "More" button when empty
const moreItems = ([
  has('POST:/api/v1/sys/org/add') ? { key: 'addChild', label: 'Add Child' } : null,
  has('DELETE:/api/v1/sys/org/{id}') ? { key: 'delete', label: 'Delete', danger: true } : null,
] as MenuProps['items'])!.filter(Boolean)

{moreItems.length > 0 && (
  <Dropdown menu={{ items: moreItems, onClick: onMore }} trigger={['click']}>
    <Button type="link" size="small">More</Button>
  </Dropdown>
)}

// 3. Disable status switches instead of hiding them by wiring the check into `disabled`
<StatusSwitch
  value={record.enabled}
  disabled={record.isSuperAdmin || !has('PUT:/api/v1/sys/user/{id}/enabled')}
  request={(next) => userApi.setEnabled(record.id, next)}
  onChange={reload}
/>
```

To check permissions outside a React component (such as in a plain utility function), call the pure function `hasPerm(useAuthStore.getState(), code)` directly.

## Permission Evaluation Rules: `hasPerm`

`<Can>`, `useHasPerm()`, and out-of-component checks all share the pure `hasPerm` function in `web-react/src/stores/auth.ts`:

```ts
export function hasPerm(
  s: Pick<AuthState, 'isSuperAdmin' | 'permissionsLoaded' | 'permissionCodes'>,
  code: string,
): boolean {
  return s.isSuperAdmin ? true : s.permissionsLoaded && s.permissionCodes.includes(code)
}
```

The rule covers three states:

1. **Super admin (`isSuperAdmin === true`)**: always allowed, matching the backend super-admin claim bypass.
2. **Permissions not yet loaded (`permissionsLoaded === false`)**: always returns `false` for regular users (fail-closed, hiding gated buttons) so a failed permission request never exposes unauthorized controls.
3. **Loaded regular user**: checks whether `permissionCodes` contains the exact `code`. When `permissionCodes` is empty, all gated buttons stay hidden; because super-admin status is tracked by the separate `isSuperAdmin` flag, an empty permission list is never mistaken for a super admin.

### Why `hasPerm` and `useHasPerm()` Are Separate

Zustand compares selector return values with `Object.is` on every render. Returning a newly created closure from a selector triggers infinite re-renders. `auth.ts` therefore keeps the logic in the pure `hasPerm` function, while `useHasPerm()` subscribes only to `isSuperAdmin`, `permissionsLoaded`, and `permissionCodes` and wraps the lookup in `useCallback`. Changes to unrelated fields such as `menuTree` or `routesReady` will not cause permission-gated buttons across the page to re-render unnecessarily.

## Where Permission Data Comes From and How It Persists

Authentication and authorization state are split across two Zustand stores by lifetime:

| Store | Path | Responsibilities | Persistence |
|---|---|---|---|
| `user` store | `src/stores/user.ts` | Tokens, session mode (`body` / `cookie`), CSRF flag, and user profile info (including the login snapshot `isSuperAdmin`) | Body token mode persists tokens and user info; cookie session mode persists only session mode, CSRF flag, and user info—`accessToken` stays in memory and `refreshToken` is held in an HttpOnly cookie |
| `auth` store | `src/stores/auth.ts` | App list, current app ID, default app ID, menu tree, `permissionCodes`, `permissionsLoaded`, `isSuperAdmin`, `routesReady` | Persists only `currentModuleId`; all other fields live in memory |

Persisting only `currentModuleId` is deliberate: dynamic routes and permission codes must be re-fetched on every page reload so permission changes take effect promptly and `routesReady: true` is never restored from `localStorage` without rebuilding routes (which would cause 404s).

### How Portal Initialization Loads Permission Data

After sign-in or a hard refresh, the `Protected` guard invokes `enterInitial()` in `web-react/src/composables/useModule.ts`. It fires **3 requests** in parallel, then resolves the target app and sends a **4th request** for the menu tree:

1. **`personalApi.modules()`**: fetches available apps and the default app ID. If this fails, portal initialization aborts, clears session state, and redirects to the login page.
2. **`personalApi.permissions()`**: fetches the permission code list. On success, writes `permissionCodes` and sets `permissionsLoaded` to `true`; on failure, degrades locally without blocking entry—`permissionsLoaded` stays `false`, keeping gated buttons hidden for regular users.
3. **`personalApi.profile()`**: fetches the latest profile and `isSuperAdmin` flag. On failure, degrades locally and reuses the `userInfo.isSuperAdmin` snapshot from login (defaulting to `false` if no snapshot exists).
4. **`personalApi.menu(moduleId)`**: once app selection resolves to the sole app, the last remembered app, or the default app, `enter(moduleId)` fetches its menu tree and sets `menuTree` and `routesReady: true`.

For complete portal selection and route-guard behavior, see [Multi-App Portal and Route Guards](/frontend-react/portal-guards).

## Permission Code Format and End-to-End Verification

Endpoint permission codes map one-to-one to backend route templates using `{HTTP_METHOD}:/{route_template}`, for example:

- Paginated query: `GET:/api/v1/sys/user/page`
- Create record: `POST:/api/v1/sys/user`
- Update by ID: `PUT:/api/v1/sys/user/{id}`
- Delete by ID: `DELETE:/api/v1/sys/user/{id}`

[![Role permissions configuration UI](/screenshots/role-permissions.png)](/screenshots/role-permissions.png)

For three-way permission tracing, anomaly checks, and side-by-side matrix updates, see [Permission Insight & Role Matrix](/guide/permission-insight).

After implementing a new feature, verify it with two regular test roles—one granted the menu and endpoint permissions, and one without them:

1. Sign in with the authorized account and confirm that the menu, toolbar buttons, and row actions appear and work.
2. Sign in with the unauthorized account and confirm that regular gated buttons are hidden and protected status switches are disabled.
3. Call the backend endpoint directly with the unauthorized account's token and confirm the server returns HTTP 403.

For backend permission discovery and `[RolePermission]` enforcement details, see [Request Pipeline](/backend/request-pipeline) and [Replaceability Model](/backend/replaceability).
