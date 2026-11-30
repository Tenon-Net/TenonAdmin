# React Single-Page Quick Start

Reuse the existing position paging endpoint to wire up a React page in `web-react/` with a dynamic menu and permission checks, without modifying any backend code. Walking through this lightweight example introduces five moving parts: page files, API wrappers, generated types, menu configuration, and role permissions.

::: tip Looking for a full CRUD walkthrough?
To build a complete business module from scratch alongside the backend—covering list queries, creation, editing, deletion, and modal forms—see [Building a React Business Page](/guide/frontend-page-react).
:::

## 1. Start the Backend and Frontend Services

Start the sample backend host and the React dev server from the repository root:

```bash
dotnet run --project backend/samples/MinimalHost
```

```bash
npm --prefix web-react install
npm --prefix web-react run dev
```

The React frontend runs on `http://localhost:5174` by default. Open it in your browser and sign in with the administrator account printed to the console on first backend startup:

[![React admin interface](/screenshots/react-admin.png)](/screenshots/react-admin.png)

Open **Position Management** and verify that at least one position record exists. If the list is empty, create a quick test position so you can confirm later that the new page fetches live data from the backend.

## 2. Know the Four Locations Involved

Adding a page that reuses an existing endpoint touches only four locations:

| Location | Role | Action here |
|---|---|---|
| `web-react/src/views/` | Stores business page components | Create a new page file |
| `web-react/src/api/index.ts` | API functions grouped by business domain | Call `positionApi.page` directly |
| `web-react/src/api/schema.d.ts` | Types auto-generated from backend OpenAPI | Read-only; never edit manually |
| Admin **System Management → Menu Management** | Registers a page component as a sidebar menu and route | Add one menu record |

Dynamic routes are generated directly from the menu tree returned by the backend, so adding a business page does not require editing a route table by hand.

## 3. Create a Static Page Component

Create `web-react/src/views/example/position-preview/index.tsx`:

```tsx
import { Card } from 'antd'

export default function PositionPreviewPage() {
  return (
    <Card title="Position Preview">The page component loaded successfully.</Card>
  )
}
```

Keep the content static at first so you can verify the menu → route → page file chain before wiring up the API.

## 4. Register the Route in Menu Management

Open **System Management → Menu Management** in the admin UI and add a menu under the current application:

| Field | Value |
|---|---|
| Type | Menu |
| Name | Position Preview |
| Route path | `/example/position-preview` |
| Component path | `example/position-preview/index` |

The component path is relative to `web-react/src/views/`, without a directory prefix or `.tsx` suffix—you can select it directly from the **Component Path** dropdown. Save, refresh the browser, and click **Position Preview** in the sidebar to see the static text you just wrote.

If the page reports a missing component, verify that all three paths match:

```text
Menu component path: example/position-preview/index
Local file path:     web-react/src/views/example/position-preview/index.tsx
Browser URL path:    /example/position-preview
```

## 5. Connect the Real Endpoint and Types

Once the route works, replace `web-react/src/views/example/position-preview/index.tsx` with the complete implementation:

```tsx
import { useEffect, useState } from 'react'
import { Alert, Button, Card, List } from 'antd'
import { positionApi } from '@/api'
import type { SysPosition } from '@/types/api'
import { translateError } from '@/utils/error'

export default function PositionPreviewPage() {
  const [rows, setRows] = useState<SysPosition[]>([])
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState('')

  const load = async () => {
    setLoading(true)
    setError('')
    try {
      const page = await positionApi.page({ page: 1, pageSize: 20 })
      setRows(page.items)
    } catch (e) {
      setError(translateError(e))
    } finally {
      setLoading(false)
    }
  }

  useEffect(() => {
    void load()
  }, [])

  return (
    <Card
      title="Position Preview"
      extra={<Button loading={loading} onClick={() => void load()}>Refresh</Button>}
    >
      {error && <Alert type="error" title={error} showIcon />}
      <List
        loading={loading}
        dataSource={rows}
        renderItem={(row) => (
          <List.Item>
            {row.name} ({row.code || 'No code'})
          </List.Item>
        )}
      />
    </Card>
  )
}
```

Refresh the browser and the list displays positions returned by the backend. The page only calls `positionApi.page()`; token attachment, 401 auto-refresh, CSRF protection, response unwrapping, and error translation are all handled by the request layer.

### Syncing Types After Backend API Changes

`positionApi.page()` sends requests through the `openapi-fetch` client, pulling path, query parameter, and response types from `web-react/src/api/schema.d.ts`. After adding or changing backend endpoints, keep the backend running and execute from the repository root:

```bash
npm --prefix web-react run gen:api
```

The command fetches `/openapi/v1.json` from the backend and regenerates `src/api/schema.d.ts`. If your backend runs on a non-default address, pass the target via the `TENON_API_TARGET` environment variable. Never edit `schema.d.ts` by hand, as the next generation run overwrites it.

## 6. Assign Permissions to a Regular Role

Super administrators skip permission checks by default. To let a regular role view and use this page, open **System Management → Role Management** and check both permissions for that role:

1. The new **Position Preview** menu permission;
2. The position paging API permission `GET:/api/v1/sys/position/page`.

[![Role permission configuration interface](/screenshots/role-permissions.png)](/screenshots/role-permissions.png)

If you grant only the menu without the API permission, the sidebar entry appears, but opening the page yields a 403 from the backend when loading data. Once both are checked, sign out and log back in as that regular role to see both the menu and the position list.

## 7. Verify and Wrap Up

Confirm each of the following results:

- Clicking **Position Preview** in the sidebar displays the position list, and the network panel shows requests hitting `/api/v1/sys/position/page`;
- Copying the current URL and refreshing restores the page cleanly instead of falling back to 404;
- Revoking the position query API permission from the regular role and signing back in causes direct API requests to return 403;
- Both lint and typecheck pass from the repository root:

```bash
npm --prefix web-react run lint
npm --prefix web-react run typecheck
```

## Further Reading

Explore the remaining reference pages as needed:

| Topic | Reference |
|---|---|
| Directory structure, entry assembly, and dev proxy | [Project Structure and Startup](/frontend-react/structure) |
| Dynamic menus, convention-based detail routes, and page caching | [Routing and Dynamic Menus](/frontend-react/routing) |
| Multi-app portal selection, login guards, and refresh recovery | [Multi-App Portal and Router Guards](/frontend-react/portal-guards) |
| Request client, 401 auto-refresh, and sensitive-operation reauth | [HTTP Request Layer](/frontend-react/request) |
| Response unwrapping, paging conversion, long IDs, and error codes | [Response Contract and Error Codes](/frontend-react/api-contract) |
| Button permission component `<Can>` and `useHasPerm()` | [Frontend Permissions](/frontend-react/permission) |
| Multi-language setup, extension directory, and Ant Design date localization | [Internationalization](/frontend-react/i18n) |
| Theme tokens, offline icons, and built-in component reference | [Theme, Icons, and Common Components](/frontend-react/appearance) |
| Building a complete business CRUD page from scratch | [Building a React Business Page](/guide/frontend-page-react) |
