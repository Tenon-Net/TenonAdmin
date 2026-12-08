# Permission Control

Permission control in the Vue template hides or disables buttons based on the current user's API permissions, so users without access do not see actions they cannot run. Real security enforcement lives on the backend in the `[RolePermission]` filter—hiding elements in the UI never replaces server-side authorization.

## Quick Start: Two Common Patterns

Every button permission check in the template uses the same underlying rule, with two ways to write it depending on where the control lives:

| Scenario | Recommended Approach | Behavior Without Permission |
| --- | --- | --- |
| Toolbar buttons and section triggers inside `<template>` | `v-auth` directive | Hides the element via `display: none` |
| Table action column `render` functions and dropdown items | `authStore.hasPerm(code)` | Returns `null` to skip rendering, or filters out menu items |
| Status switches (such as enable / disable) | `:disabled="!authStore.hasPerm(code)"` | Stays visible but disabled |

## The `v-auth` Directive in Templates

`web/src/main.ts` registers the `v-auth` directive globally (implemented in `web/src/directives/auth.ts`), so you can use it directly in any component template.

### Single Code and Multi-Code Combinations

- **Single permission code**: pass one API permission code string; the element renders when matched.
- **Array (default OR logic)**: the element renders if the user holds any code in the array.
- **Array + `.and` modifier (AND logic)**: the element renders only when the user holds every code in the array.

```vue
<template>
  <!-- Single code: shown when the user can create users -->
  <n-button v-auth="'POST:/api/v1/sys/user'" type="primary" @click="openAdd">
    {{ t('common.add') }}
  </n-button>

  <!-- Multi-code OR: shown when the user can create OR edit users -->
  <n-button v-auth="['POST:/api/v1/sys/user', 'PUT:/api/v1/sys/user/{id}']">
    {{ t('common.manage') }}
  </n-button>

  <!-- Multi-code AND: shown only when the user can both list AND export users -->
  <n-button v-auth.and="['GET:/api/v1/sys/user/page', 'GET:/api/v1/sys/user/export']">
    {{ t('common.export') }}
  </n-button>
</template>
```

### Why Hide Instead of Removing from the DOM

When `v-auth` mounts, it creates a `watchEffect` that reacts to `authStore.hasPerm()`:

```ts
export const vAuth: Directive<HTMLElement, string | string[]> = {
  mounted(el, binding) {
    const auth = useAuthStore()
    const need = binding.value
    const mode = binding.modifiers.and ? 'every' : 'some'
    const stop = watchEffect(() => {
      const ok = Array.isArray(need) ? need[mode]((c) => auth.hasPerm(c)) : auth.hasPerm(need)
      el.style.display = ok ? '' : 'none'
    })
    stopHandles.set(el, stop)
  },
  unmounted(el) {
    stopHandles.get(el)?.()
    stopHandles.delete(el)
  },
}
```

When permission is missing, the directive sets `display: none` instead of removing the node from the DOM tree. If the user's permissions refresh or their role changes at runtime, previously hidden buttons reappear immediately. Because the element stays in the DOM and remains visible in browser DevTools, frontend checks control UI presentation only—unauthorized calls are always blocked on the server by `[RolePermission]`.

## `authStore.hasPerm()` in Scripts and Render Functions

Template directives cannot be used inside `ProTable` column `render` functions or plain TypeScript logic. Call `useAuthStore().hasPerm(code)` directly instead.

### Inline Table Row Actions

In the user management page (`web/src/views/system/user/index.vue`), the action column creates a button only when permitted and returns `null` otherwise:

```ts
const authStore = useAuthStore()

render: (r) =>
  h(NSpace, { size: 4, wrap: false }, () => [
    authStore.hasPerm('PUT:/api/v1/sys/user/{id}')
      ? h(NButton, { size: 'small', quaternary: true, onClick: () => openEdit(r) }, () => t('common.edit'))
      : null,
    // Super-admin rows cannot be deleted; regular rows follow the delete permission
    r.isSuperAdmin || !authStore.hasPerm('DELETE:/api/v1/sys/user/{id}')
      ? null
      : h(
          NPopconfirm,
          { onPositiveClick: () => remove(r) },
          {
            trigger: () => h(NButton, { size: 'small', quaternary: true, type: 'error' }, () => t('common.delete')),
            default: () => t('user.deleteConfirm', { name: r.name }),
          },
        ),
  ])
```

### Filtering Dropdown Menu Items

When multiple actions are grouped into a "More" dropdown (as in `web/src/views/system/org/index.vue`), filter each item by permission first. If nothing remains after filtering, skip rendering the dropdown altogether:

```ts
const dropdownOptions = [
  authStore.hasPerm('POST:/api/v1/sys/org/add') ? { key: 'addChild', label: t('org.addChild') } : null,
  authStore.hasPerm('POST:/api/v1/sys/org/{id}/copy') ? { key: 'copy', label: t('org.copy') } : null,
  authStore.hasPerm('DELETE:/api/v1/sys/org/{id}') ? { key: 'delete', label: t('common.delete') } : null,
].filter((item) => item !== null)

// Render the dropdown trigger only when at least one option is available
dropdownOptions.length ? h(NDropdown, { options: dropdownOptions, onSelect }) : null
```

### Prefer Disabling Status Switches

Even without edit access, users usually still need to see whether a record is enabled or disabled. Bind the permission check to `disabled` so the state stays visible while preventing changes:

```ts
h(StatusSwitch, {
  value: r.enabled,
  // Super admins cannot be disabled to avoid self-lockout; disable as well when lacking permission
  disabled: r.isSuperAdmin || !authStore.hasPerm('PUT:/api/v1/sys/user/{id}/enabled'),
  request: (next: boolean) => userApi.setEnabled(r.id, next),
})
```

### The Three Evaluation Rules of `hasPerm()`

Both `v-auth` and application scripts share the same getter (see `web/src/stores/auth.ts`):

```ts
hasPerm(state): (code: string) => boolean {
  return (code) => (state.isSuperAdmin ? true : state.permissionsLoaded && state.permissionCodes.includes(code))
}
```

Evaluation proceeds in this order:

1. **Super admin (`isSuperAdmin === true`)**: immediately returns `true`, matching the backend super-admin claim (`sadm`) bypass.
2. **Permissions not loaded (`permissionsLoaded === false`)**: always returns `false`. The router guard waits for permissions to finish loading before entering business pages; even during initialization or after a store reset, gated buttons stay hidden by default so unauthorized controls never flicker on screen.
3. **Loaded regular user**: performs an exact match against `permissionCodes`. An empty array means no API permissions and is never treated as super admin.

## Permission Code Format and State Storage

### Permission Code Format

TenonAdmin does not maintain a separate abstract permission vocabulary. Each permission code is the normalized backend route template itself in the form `{HTTP_METHOD}:/{route-template}`, for example:

- `GET:/api/v1/sys/user/page`
- `POST:/api/v1/sys/user`
- `PUT:/api/v1/sys/user/{id}`
- `DELETE:/api/v1/sys/user/{id}`

Route parameter placeholders such as `{id}` must match the backend controller route template verbatim, or the check will not match. Permissions are assigned through the permission tree under role management:

[![Check both menu and API permissions in the role permission tree](/screenshots/role-permissions.png)](/screenshots/role-permissions.png)

For three-way lookup across users, roles, and permissions, or side-by-side matrix editing, see [Permission Insight & Role Matrix](/guide/permission-insight).

### Separating Auth Session from Permission State

The template splits authentication state and authorization state into two Pinia stores with different persistence policies:

- **`user` store (`web/src/stores/user.ts`)**: holds tokens, session mode, and user profile. Body sessions persist tokens and profile data; Cookie sessions persist only the `cookieSession` flag, keeping the access token in memory and the refresh token in an HttpOnly cookie.
- **`auth` store (`web/src/stores/auth.ts`)**: holds the module list (`modules`), active module (`currentModuleId`), menu tree (`menuTree`), permission code list (`permissionCodes`), load flag (`permissionsLoaded`), super-admin flag (`isSuperAdmin`), and dynamic-route readiness flag (`routesReady`).

The `auth` store persists only `currentModuleId` so a page reload restores the last active module. On every boot, `useModule().enterInitial()` refetches permission codes and the menu tree and rebuilds dynamic routes. This prevents stale cached permissions after role changes and prevents 404 errors caused by skipping dynamic route registration after a reload. If any critical initialization call fails, a valid session redirects to an error page with a retry button rather than rendering a partially authorized page.

For backend route normalization rules and the `[RolePermission]` filter, see [Request Pipeline](/backend/request-pipeline); to customize permission evaluation or session checks, see [Replaceability Model](/backend/replaceability).

## Pre-Release Verification

Before shipping a new page, test its permission gates with two accounts—one granted the target permission and one without it:

1. The permitted account sees toolbar buttons and inline row actions and can submit changes cleanly.
2. The unprivileged account does not see unauthorized buttons, protected status switches are disabled, and no empty "More" button appears when all dropdown items are filtered out.
3. Calling the backend endpoint directly with the unprivileged account's credentials returns HTTP 403, confirming that enforcement happens on the server.
