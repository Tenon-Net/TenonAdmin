# Vue Single-Page Quickstart

Without touching backend code, you can reuse the existing position paging endpoint to build a read-only **Position Preview** page in the Vue template in a few minutes. Working through this small page introduces how view files, dynamic menus, API wrappers, and role permissions fit together. For the complete workflow from database table and backend API to full CRUD, see [Add a Vue Business Page](/guide/frontend-page).

## Prepare the environment

From the repository root, start the sample backend host and the Vue template in separate terminals:

```bash
dotnet run --project backend/samples/MinimalHost
```

```bash
npm --prefix web install
npm --prefix web run dev
```

The Vue dev server listens on `http://localhost:5175` by default (use the URL printed in your terminal if it differs). Sign in with the administrator credentials printed to the console on first backend startup. Once signed in, the workspace shows the top application bar, left sidebar menu, and main content area:

[![Vue admin workspace](/screenshots/vue-admin.png)](/screenshots/vue-admin.png)

Open **Position Management** in the sidebar first. If the list is empty, create one test position and remember its name—you will use it shortly to confirm that the new page is pulling real data from the backend.

## Four places you will touch

This walkthrough involves only four locations:

| Location | Role | What you do here |
| --- | --- | --- |
| `web/src/views/` | Stores business page components | Create a new page file |
| `web/src/api/index.ts` | Wraps backend endpoints by domain | Reuse `positionApi.page` |
| `web/src/api/schema.d.ts` | Types auto-generated from backend OpenAPI | Read-only; never edit by hand |
| System Management → Menu Management | Binds a page file to an accessible dynamic route | Add a new menu entry |

TenonAdmin does not require hand-written static routes for every business page. After login, the component path saved on a menu record automatically resolves to the matching `.vue` file under `web/src/views/`.

## Step 1: Create a static page

Create `web/src/views/example/position-preview/index.vue`:

```vue
<script setup lang="ts">
import { NCard } from 'naive-ui'
</script>

<template>
  <n-card title="Position Preview">
    Vue has loaded the page file.
  </n-card>
</template>
```

Leave the API call out for now. This minimal component lets you verify that the dynamic menu and component path are wired up before adding data fetching.

## Step 2: Configure the route in Menu Management

Open **System Management → Menu Management** and add a menu entry under the current application:

| Field | Value |
| --- | --- |
| Type | Menu |
| Name | Position Preview |
| Route path | `/example/position-preview` |
| Component path | `example/position-preview/index` |

Omit both the `web/src/views/` prefix and the `.vue` suffix from the component path. Save the record and refresh the browser so the frontend reloads the menu tree and registers dynamic routes. Click **Position Preview** in the sidebar; the card should display "Vue has loaded the page file."

If the page reports a missing view component, verify that these three paths match:

```text
Menu component path: example/position-preview/index
Actual file path:    web/src/views/example/position-preview/index.vue
Browser route:       /example/position-preview
```

## Step 3: Connect the position paging endpoint

Once the static page loads, replace `web/src/views/example/position-preview/index.vue` with the full component below:

```vue
<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { NAlert, NButton, NCard, NList, NListItem, NSpin } from 'naive-ui'
import { positionApi } from '@/api'
import type { SysPosition } from '@/types/api'
import { translateError } from '@/utils/error'

const rows = ref<SysPosition[]>([])
const loading = ref(false)
const error = ref('')

async function load() {
  loading.value = true
  error.value = ''
  try {
    const page = await positionApi.page({ page: 1, pageSize: 20 })
    rows.value = page.items
  } catch (e) {
    error.value = translateError(e)
  } finally {
    loading.value = false
  }
}

onMounted(load)
</script>

<template>
  <n-card title="Position Preview">
    <template #header-extra>
      <n-button :loading="loading" @click="load">Refresh</n-button>
    </template>
    <n-alert v-if="error" type="error">{{ error }}</n-alert>
    <n-spin v-else :show="loading">
      <n-list bordered>
        <n-list-item v-for="row in rows" :key="row.id">
          {{ row.name }} · {{ row.code || '-' }}
        </n-list-item>
      </n-list>
    </n-spin>
  </n-card>
</template>
```

Reload the page to see the positions you prepared earlier. The component never calls `fetch` manually, attaches tokens, or unwraps envelopes—calling `positionApi.page()` returns a normalized `{ items, total }` object while the underlying request layer handles authorization headers, automatic token refresh, CSRF checks, and localized error messages.

### Where the endpoint types come from

Open `web/src/api/index.ts` and search for `positionApi`. Internally, the paging function calls the typed client:

```ts
client.GET('/api/v1/sys/position/page', {
  params: { query: { Current, Size, Name, SortField, SortOrder } },
})
```

The path, query parameters, and response types all come from `web/src/api/schema.d.ts`. Whenever backend endpoints or DTOs change, make sure the backend is running and regenerate the types:

```bash
npm --prefix web run gen:api
```

By default, the command fetches the schema from `http://localhost:5100/openapi/v1.json` (set `TENON_API_TARGET` to target a different backend URL). Run type checking afterward to catch any mismatched callers right away, and never edit `schema.d.ts` by hand.

## Step 4: Grant permissions to a regular role

The super administrator has full access automatically. To let a regular role open and use this page, select both items in role authorization:

1. The new **Position Preview** menu;
2. The existing position query endpoint permission, `GET:/api/v1/sys/position/page`.

[![Role permission configuration](/screenshots/role-permissions.png)](/screenshots/role-permissions.png)

If you grant only the menu without the endpoint permission, the user will see the sidebar entry, but opening the page will still fail with HTTP 403 from the backend. Sign out and sign back in as that regular role to confirm both menu visibility and data loading, then revoke the endpoint permission and verify that the API returns 403. Hiding menus and buttons in the frontend improves UX, while backend enforcement remains the actual security boundary.

## Verification checklist

After finishing the steps above, verify each item:

- Clicking **Position Preview** in the sidebar displays the position list;
- Copying the current browser URL and pressing F5 reloads **Position Preview** instead of returning a 404;
- The browser Network panel shows a request to `/api/v1/sys/position/page`;
- A regular role loads the list when granted the query permission and receives HTTP 403 once that permission is revoked;
- Both linting and type checking pass from the repository root:

```bash
npm --prefix web run lint
npm --prefix web run typecheck
```

## Next steps

| What you want to learn | Recommended page |
| --- | --- |
| Complete end-to-end CRUD workflow from backend API to Vue page | [Add a Vue Business Page](/guide/frontend-page) |
| Directory layout, bootstrap order, and dev proxy setup | [Project Structure & Startup](/frontend/structure) |
| How the menu tree maps to dynamic routes and page caching | [Routing & Dynamic Menus](/frontend/routing) |
| Multi-app portal selection and router guard interception | [Multi-App Portal & Router Guards](/frontend/portal-guards) |
| Request interception, 401 token refresh, and 403 reauthentication | [HTTP Request Layer](/frontend/request) |
| Response unwrapping, 64-bit IDs, and localized error codes | [Response Contract & Error Codes](/frontend/api-contract) |
| Button-level permissions and the `v-auth` directive | [Frontend Permissions](/frontend/permission) |
| Locale dictionaries and UI copy internationalization | [Internationalization](/frontend/i18n) |
| Accent colors, dark mode, and offline icons | [Theme & Icons](/frontend/appearance) |
