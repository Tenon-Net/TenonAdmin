# Build a React Page

Once the backend `SampleDoc` endpoints are ready, you can build a complete React 19 + Ant Design management page that displays the document list with create, edit, delete, button-level permission control, and Chinese/English language switching.

Before starting, finish [Build a Backend Module](/guide/business-module) and confirm that the backend is running, `/api/v1/sample/doc` appears in `/openapi/v1.json`, and the `web-react/` template starts normally.

## Step 1: Generate API types from OpenAPI

Instead of hand-writing backend route paths and request/response shapes, generate them directly from the running backend's OpenAPI document. With the backend running, execute this in `web-react/`:

```bash
npm run gen:api
```

The script `web-react/scripts/gen-api.mjs` invokes `openapi-typescript`, fetching definitions from `http://localhost:5100/openapi/v1.json` by default and writing them to `web-react/src/api/schema.d.ts`. If your backend runs on a different host or port, pass `TENON_API_TARGET`:

```bash
TENON_API_TARGET=http://localhost:5200 npm run gen:api
```

After generation finishes, search `web-react/src/api/schema.d.ts` for `/api/v1/sample/doc` to confirm the new endpoints are present. If the backend is not running, the command exits with an error.

::: warning Do not edit `schema.d.ts` by hand
`src/api/schema.d.ts` is auto-generated. Re-run `npm run gen:api` whenever backend endpoints change—manual edits will be overwritten on the next run.
:::

To learn how the request client and OpenAPI contract work under the hood, see [API Contract & Error Codes](/frontend-react/api-contract).

## Step 2: Define types and wrap the API

::: tip Keep business code in dedicated new files
When adding a module, place its types, API wrappers, and locale copy in new module-specific files rather than appending to the template's built-in `src/types/api.ts`, `src/api/index.ts`, or `src/locales/zh-CN.ts`. Doing so sharply reduces merge conflicts when syncing upstream template updates. See [Syncing Upstream Updates (Fork)](/guide/sync-fork).
:::

### 1. Create domain types

Create `web-react/src/types/sample.ts` (the backend serializes JSON in camelCase by default, and primary keys use the shared `ApiId` type to safely handle large Snowflake IDs):

```ts
import type { ApiId } from '@/types/api'

/** Sample document (maps to backend SampleDoc) */
export interface SampleDoc {
  id: ApiId
  title: string
}
```

### 2. Wrap the business API

Create `web-react/src/api/sample.ts`, reusing the template's exported `client` and response unwrapper `unwrap`:

```ts
import { client } from './client'
import { unwrap } from './index'
import type { ApiId } from '@/types/api'
import type { SampleDoc } from '@/types/sample'

export const sampleDocApi = {
  list: () =>
    client.GET('/api/v1/sample/doc', {}).then((r) => unwrap<SampleDoc[]>(r)),
  create: (title: string) =>
    client.POST('/api/v1/sample/doc', { body: { title } }).then((r) => unwrap<ApiId>(r)),
  rename: (id: ApiId, title: string) =>
    client
      .PUT('/api/v1/sample/doc/{id}', { params: { path: { id } }, body: { title } })
      .then((r) => unwrap<boolean>(r)),
  remove: (id: ApiId) =>
    client
      .DELETE('/api/v1/sample/doc/{id}', { params: { path: { id } } })
      .then((r) => unwrap<boolean>(r)),
}
```

`unwrap` normalizes backend responses: both business errors (`code !== 0`) and HTTP validation errors (such as `ProblemDetails`) throw an `ApiError`, which the page catches and displays via `translateError`. See [HTTP Requests & Error Handling](/frontend-react/request).

Because `list` returns a plain array here, `unwrap` is all you need. If your real endpoint returns a paginated `PagedList<T>`, reuse `pageParams` and `toPage` exported from `src/api/index.ts` (see the built-in `positionApi.page` for reference).

## Step 3: Build the list and create/edit dialog

Before writing a page, check `web-react/COMPONENTS.md` for the shared components and hooks built into the template (`DataTable`, `FormContainer`, `Can`, `useConfirm`, `useBatchDelete`, and more).

Since `SampleDoc` is a simple unpaginated list, Ant Design's `Table` paired with the built-in `FormContainer` (which supports switching between modal and drawer modes) is enough. When your page needs pagination and a top filter form, use the built-in `<DataTable>` component instead (see `web-react/src/views/system/position/index.tsx`).

Create `web-react/src/views/sample/doc/index.tsx`:

```tsx
import { useCallback, useEffect, useMemo, useState } from 'react'
import { App, Button, Card, Form, Input, Popconfirm, Space, Table, type TableColumnsType } from 'antd'
import { useTranslation } from 'react-i18next'
import { Can } from '@/components/Can'
import { FormContainer } from '@/components/FormContainer'
import { useConfirm } from '@/hooks/useConfirm'
import { useHasPerm } from '@/stores/auth'
import { translateError } from '@/utils/error'
import { sampleDocApi } from '@/api/sample'
import type { ApiId } from '@/types/api'
import type { SampleDoc } from '@/types/sample'

export default function SampleDocPage() {
  const { t } = useTranslation()
  const { message } = App.useApp()
  const { run } = useConfirm()
  const hasPerm = useHasPerm()

  const [rows, setRows] = useState<SampleDoc[]>([])
  const [loading, setLoading] = useState(false)

  const load = useCallback(async () => {
    setLoading(true)
    try {
      setRows(await sampleDocApi.list())
    } catch (e) {
      message.error(translateError(e))
    } finally {
      setLoading(false)
    }
  }, [message])

  useEffect(() => {
    void load()
  }, [load])

  const [form] = Form.useForm<{ title: string }>()
  const [open, setOpen] = useState(false)
  const [editingId, setEditingId] = useState<ApiId | null>(null)

  const openAdd = () => {
    setEditingId(null)
    form.setFieldsValue({ title: '' })
    setOpen(true)
  }

  const openEdit = useCallback(
    (row: SampleDoc) => {
      setEditingId(row.id)
      form.setFieldsValue({ title: row.title })
      setOpen(true)
    },
    [form],
  )

  const save = async () => {
    const values = await form.validateFields()
    try {
      if (editingId === null) {
        await sampleDocApi.create(values.title)
      } else if (!(await sampleDocApi.rename(editingId, values.title))) {
        message.error(t('sampleDoc.unavailable'))
        return false
      }
      message.success(t('common.success'))
      await load()
    } catch (e) {
      message.error(translateError(e))
      return false
    }
  }

  const handleDelete = useCallback(
    (row: SampleDoc) => {
      void run(async () => {
        const ok = await sampleDocApi.remove(row.id)
        if (!ok) throw new Error(t('sampleDoc.unavailable'))
      }, t('sampleDoc.deleted')).then((ok) => {
        if (ok) void load()
      })
    },
    [run, t, load],
  )

  const columns = useMemo<TableColumnsType<SampleDoc>>(
    () => [
      { title: t('sampleDoc.title'), dataIndex: 'title' },
      {
        title: t('common.operation'),
        key: 'op',
        width: 140,
        render: (_, row) => (
          <Space size={4}>
            {hasPerm('PUT:/api/v1/sample/doc/{id}') && (
              <Button type="link" size="small" onClick={() => openEdit(row)}>
                {t('common.edit')}
              </Button>
            )}
            {hasPerm('DELETE:/api/v1/sample/doc/{id}') && (
              <Popconfirm
                title={t('sampleDoc.deleteConfirm', { title: row.title })}
                onConfirm={() => handleDelete(row)}
              >
                <Button type="link" size="small" danger>
                  {t('common.delete')}
                </Button>
              </Popconfirm>
            )}
          </Space>
        ),
      },
    ],
    [t, hasPerm, openEdit, handleDelete],
  )

  return (
    <>
      <Card
        extra={
          <Can code="POST:/api/v1/sample/doc">
            <Button type="primary" size="small" onClick={openAdd}>
              {t('common.add')}
            </Button>
          </Can>
        }
      >
        <Table<SampleDoc>
          rowKey="id"
          columns={columns}
          dataSource={rows}
          loading={loading}
          pagination={false}
        />
      </Card>

      <FormContainer
        open={open}
        onOpenChange={setOpen}
        title={editingId === null ? t('sampleDoc.addTitle') : t('sampleDoc.editTitle')}
        width={420}
        confirmText={t('common.save')}
        onConfirm={save}
      >
        <Form form={form} labelCol={{ span: 5 }} wrapperCol={{ span: 19 }} style={{ marginTop: 12 }}>
          <Form.Item
            name="title"
            label={t('sampleDoc.title')}
            rules={[{ required: true, whitespace: true, message: t('sampleDoc.titleRequired') }]}
          >
            <Input placeholder={t('sampleDoc.title')} />
          </Form.Item>
        </Form>
      </FormContainer>
    </>
  )
}
```

Four template conventions in this file are worth noting:

1. **Automatic submit state and closing in `FormContainer`**: pass `onConfirm={save}` and `FormContainer` turns on the confirm button's loading state automatically while locking the mask, close button, cancel button, and Esc key during submission so the dialog cannot be dismissed mid-request. Running `form.validateFields()` at the top of `save` keeps the container open if validation throws or business logic returns `false`, letting the user fix input and retry.
2. **Confirmations and toast notifications**:
   - Always retrieve `message` via `App.useApp()` so notifications respect the active theme and locale.
   - `useConfirm()` exposes helpers for both inline and modal confirmations: pair `run(action, successMsg)` with `Popconfirm` to handle success/error toasts and return whether the action succeeded, or use `confirm({ content, action, successMsg })` for heavier actions like batch deletes.
3. **Button-level permissions**:
   - Wrap controlled buttons in JSX with `<Can code="POST:/api/v1/sample/doc">`, which omits its children when unauthorized. `code` also accepts an array (matching any code by default, or requiring all codes when `every` is set).
   - Inside table column `render` functions or conditional logic, call the checker returned by `useHasPerm()`. It subscribes selectively to permission slices in Zustand so unrelated store updates do not trigger re-renders.
   - Both follow the exact same rules (super administrators always pass, access is denied while permissions are still loading, regular users match exact permission codes). Frontend checks only control UI visibility; real enforcement happens on the backend via `[RolePermission]`. See [Frontend Permissions](/frontend-react/permission).
4. **Keep error toasts in the page layer**: call `message.error(translateError(e))` in page-level `catch` blocks rather than inside API wrappers.

## Step 4: Add localized copy

The page introduces a new `sampleDoc.*` message namespace (`common.*` is already provided by the template).

Files dropped into `web-react/src/locales/ext/<locale>/` exporting a plain object (`export default { ... }`) are automatically scanned and merged into i18next by `locales/index.ts`—no manual registration needed. **The filename becomes the top-level namespace**, so `sampleDoc.ts` maps to `t('sampleDoc.*')`.

Interpolation placeholders across the template use single braces (e.g., `{title}`), not double braces.

Create the Chinese locale file `web-react/src/locales/ext/zh-CN/sampleDoc.ts`:

```ts
export default {
  title: '标题',
  titleRequired: '请输入标题',
  addTitle: '新增文档',
  editTitle: '编辑文档',
  deleteConfirm: '确认删除「{title}」？',
  deleted: '已删除',
  unavailable: '记录不存在或无权操作，请刷新列表后重试',
}
```

Create the English locale file `web-react/src/locales/ext/en-US/sampleDoc.ts`:

```ts
export default {
  title: 'Title',
  titleRequired: 'Please enter a title',
  addTitle: 'Add Document',
  editTitle: 'Edit Document',
  deleteConfirm: 'Confirm deleting "{title}"?',
  deleted: 'Deleted',
  unavailable: 'Record unavailable or access denied. Refresh the list and try again.',
}
```

If a backend endpoint returns a custom error message key (`msgKey`), such as `error.doc.titleDuplicated`, add the nested translation under `web-react/src/locales/ext/zh-CN/error.ts` and `en-US/error.ts` (omitting the leading `error.` prefix):

```ts
// web-react/src/locales/ext/zh-CN/error.ts
export default {
  doc: {
    titleDuplicated: '文档标题重复',
  },
}
```

Extension locale files are deep-merged recursively: your keys merge into the built-in `error` object, and overriding a single built-in message leaves its sibling entries intact. If an error key has no translation, the frontend falls back to the backend's `message`, and finally to the generic `error._fallback` message.

## Step 5: Configure the menu and verify the page

You do not need to edit `src/router/` manually. After sign-in, `web-react/src/router/buildRoutes.tsx` scans `/src/views/**/*.tsx` with `import.meta.glob` and dynamically creates lazy-loaded routes from the backend menu tree.

Sign in as an administrator, open **Menu Management**, and add a node:

| Field | Value | Notes |
|---|---|---|
| Type | Menu | Directories group items; buttons bind action permissions |
| Path | `/sample/doc` | Browser route path |
| Component | `sample/doc/index` | Maps to `/src/views/sample/doc/index.tsx` (no leading slash or `.tsx` suffix) |
| Application | Select target app | Top-level directories belong to an application |

Add the create, edit, and delete button permission codes under this menu and assign them to your test role in **Role Management**. Save, refresh the page or sign in again, and the new page appears in the sidebar.

If opening the page shows a missing-component notice and the browser console logs `[menu] 缺少视图组件:`, the configured `Component` path does not match the file path—double-check casing and relative path spelling. See [Routing & Dynamic Menus](/frontend-react/routing) for details on dynamic routes and permission guards.

::: tip Check boolean return values
`SampleDoc`'s rename and delete endpoints return `false` with HTTP `200` to signal "record not found or access denied." Always check for `false` explicitly instead of relying only on `catch`.
:::

## Step 6: Local checks and verification checklist

Run linting and type checks inside `web-react/`:

```bash
npm run lint       # Lint check (run npm run lint:fix to auto-fix)
npm run typecheck  # TypeScript check (tsc --noEmit)
```

Finish by walking through the full flow with a regular test account:

- [ ] Create a document, rename it, and delete it as a regular user, verifying the table refreshes after each action
- [ ] Revoke delete permission from the role in Role Management, refresh, and verify the Delete button disappears and direct delete requests return `403`
- [ ] Switch between Chinese and English in the top-right corner and confirm table headers, dialog titles, validation messages, and delete prompts all update
- [ ] Inspect `git diff` to confirm business types, API wrappers, and locale messages live in dedicated new files (`src/api/schema.d.ts` updating via `gen:api` is expected)

Once both backend and frontend pass verification, continue to [Production Config & Security Baseline](/guide/deployment/) to prepare for deployment.
