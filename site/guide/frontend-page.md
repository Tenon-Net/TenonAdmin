# Build a Vue Page

Once the backend `SampleDoc` endpoints are ready, you can build a complete Vue 3 + Naive UI management page that displays the document list with create, edit, delete, button-level permission control, and Chinese/English language switching.

Before starting, finish [Build a Backend Module](/guide/business-module) and confirm that the backend is running, `/api/v1/sample/doc` appears in `/openapi/v1.json`, and the `web/` template starts normally.

> If you are using the React template (`web-react/`), jump directly to [Build a React Page](/guide/frontend-page-react).

## Step 1: Generate API types from OpenAPI

Instead of hand-writing backend route paths and request/response shapes, generate them directly from the running backend's OpenAPI document. With the backend running, execute this in `web/`:

```bash
npm run gen:api
```

The script `web/scripts/gen-api.mjs` invokes `openapi-typescript`, fetching definitions from `http://localhost:5100/openapi/v1.json` by default and writing them to `web/src/api/schema.d.ts`. If your backend runs on a different host or port, pass `TENON_API_TARGET`:

```bash
TENON_API_TARGET=http://localhost:5200 npm run gen:api
```

After generation finishes, search `web/src/api/schema.d.ts` for `/api/v1/sample/doc` to confirm the new endpoints are present. If the backend is not running, the command exits with an error.

::: warning Do not edit `schema.d.ts` by hand
`src/api/schema.d.ts` is auto-generated. Re-run `npm run gen:api` whenever backend endpoints change—manual edits will be overwritten on the next run.
:::

To learn how the request client and OpenAPI contract work under the hood, see [API Contract & Error Codes](/frontend/api-contract).

## Step 2: Define types and wrap the API

::: tip Keep business code in dedicated new files
When adding a module, place its types, API wrappers, and locale copy in new module-specific files rather than appending to the template's built-in `src/types/api.ts`, `src/api/index.ts`, or `src/locales/zh-CN.ts`. Doing so sharply reduces merge conflicts when syncing upstream template updates. See [Syncing Upstream Updates (Fork)](/guide/sync-fork).
:::

### 1. Create domain types

Create `web/src/types/sample.ts` (the backend serializes JSON in camelCase by default, and primary keys use the shared `ApiId` type to safely handle large Snowflake IDs):

```ts
import type { ApiId } from '@/types/api'

/** Sample document (maps to backend SampleDoc) */
export interface SampleDoc {
  id: ApiId
  title: string
}
```

### 2. Wrap the business API

Create `web/src/api/sample.ts`, reusing the template's exported `client` and response unwrapper `unwrap`:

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

`unwrap` normalizes backend responses: both business errors (`code !== 0`) and HTTP validation errors (such as `ProblemDetails`) throw an `ApiError`, which the page catches and displays via `translateError`. See [HTTP Requests & Error Handling](/frontend/request).

Because `list` returns a plain array here, `unwrap` is all you need. If your real endpoint returns a paginated `PagedList<T>`, reuse `pageParams` and `toPage` exported from `src/api/index.ts` (see the built-in `userApi.page` for reference).

## Step 3: Build the list and create/edit dialog

Before writing a page, skim `web/COMPONENTS.md` to see all shared components and composables built into the template (`FormContainer`, `useConfirm`, `ProTable`, and more).

Since `SampleDoc` is a simple unpaginated list, Naive UI's `NDataTable` paired with the built-in `FormContainer` (which supports switching between modal and drawer modes) is enough. When you need pagination and a search bar, switch to `ProTable`.

Create `web/src/views/sample/doc/index.vue`:

```vue
<script setup lang="ts">
import { h, onMounted, reactive, ref } from 'vue'
import {
  NButton,
  NCard,
  NDataTable,
  NForm,
  NFormItem,
  NInput,
  NPopconfirm,
  NSpace,
  useMessage,
  type DataTableColumns,
  type FormInst,
  type FormRules,
} from 'naive-ui'
import { useI18n } from 'vue-i18n'
import FormContainer from '@/components/FormContainer/index.vue'
import { useConfirm } from '@/composables/useConfirm'
import { useAuthStore } from '@/stores/auth'
import { translateError } from '@/utils/error'
import { sampleDocApi } from '@/api/sample'
import type { ApiId } from '@/types/api'
import type { SampleDoc } from '@/types/sample'

const { t } = useI18n()
const message = useMessage()
const { run } = useConfirm()
const authStore = useAuthStore()

const rows = ref<SampleDoc[]>([])
const loading = ref(false)

async function load() {
  loading.value = true
  try {
    rows.value = await sampleDocApi.list()
  } catch (e) {
    message.error(translateError(e))
  } finally {
    loading.value = false
  }
}

onMounted(load)

const columns: DataTableColumns<SampleDoc> = [
  { title: () => t('sampleDoc.title'), key: 'title' },
  {
    title: () => t('common.operation'),
    key: 'op',
    width: 130,
    render: (row) =>
      h(NSpace, { size: 4 }, () => [
        authStore.hasPerm('PUT:/api/v1/sample/doc/{id}')
          ? h(
              NButton,
              { size: 'small', quaternary: true, type: 'primary', onClick: () => openEdit(row) },
              () => t('common.edit'),
            )
          : null,
        authStore.hasPerm('DELETE:/api/v1/sample/doc/{id}')
          ? h(
              NPopconfirm,
              {
                onPositiveClick: () =>
                  run(async () => {
                    const ok = await sampleDocApi.remove(row.id)
                    if (!ok) throw new Error(t('sampleDoc.unavailable'))
                  }, t('sampleDoc.deleted')).then((ok) => {
                    if (ok) load()
                  }),
              },
              {
                trigger: () =>
                  h(NButton, { size: 'small', quaternary: true, type: 'error' }, () => t('common.delete')),
                default: () => t('sampleDoc.deleteConfirm', { title: row.title }),
              },
            )
          : null,
      ]),
  },
]

const show = ref(false)
const formRef = ref<FormInst | null>(null)
const editingId = ref<ApiId | null>(null)
const form = reactive({ title: '' })

const rules: FormRules = {
  title: {
    required: true,
    whitespace: true,
    message: () => t('sampleDoc.titleRequired'),
    trigger: ['input', 'blur'],
  },
}

function openAdd() {
  editingId.value = null
  form.title = ''
  show.value = true
}

function openEdit(row: SampleDoc) {
  editingId.value = row.id
  form.title = row.title
  show.value = true
}

async function save() {
  await formRef.value?.validate()
  try {
    if (editingId.value === null) {
      await sampleDocApi.create(form.title)
    } else if (!(await sampleDocApi.rename(editingId.value, form.title))) {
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
</script>

<template>
  <n-card :bordered="true">
    <template #header-extra>
      <n-button v-auth="'POST:/api/v1/sample/doc'" type="primary" size="small" @click="openAdd">
        {{ t('common.add') }}
      </n-button>
    </template>
    <n-data-table :columns="columns" :data="rows" :loading="loading" :row-key="(row: SampleDoc) => row.id" />
  </n-card>

  <FormContainer
    v-model:show="show"
    :title="editingId === null ? t('sampleDoc.addTitle') : t('sampleDoc.editTitle')"
    :width="420"
    :on-confirm="save"
    :confirm-text="t('common.save')"
  >
    <n-form ref="formRef" :model="form" :rules="rules" label-placement="left" :label-width="60">
      <n-form-item :label="t('sampleDoc.title')" path="title">
        <n-input v-model:value="form.title" :placeholder="t('sampleDoc.title')" />
      </n-form-item>
    </n-form>
  </FormContainer>
</template>
```

Four template conventions in this file are worth noting:

1. **Automatic submit state and closing in `FormContainer`**: pass `:on-confirm="save"` and `FormContainer` enters loading automatically on submit—no manual `saving` ref required. Running `formRef.value?.validate()` at the top of `save()` keeps the dialog open if validation fails, an exception is thrown, or `save()` returns `false`; otherwise it closes automatically when the promise resolves.
2. **Consistent delete confirmations via `useConfirm().run`**: `n-popconfirm` triggers confirmation while `run(action, successMsg)` executes the request, shows the success or error message, and resolves to `true` when the list should reload.
3. **Button-level permissions**:
   - In `<template>`, use the `v-auth` directive with the backend route permission code (e.g., `'POST:/api/v1/sample/doc'`). When unauthorized, the directive hides the button with `display: none` (keeping the DOM node in place) and updates automatically if permissions change.
   - Inside table column `h()` render functions where directives cannot be used, check `authStore.hasPerm(...)` instead.
   - Both follow the exact same rules (super administrators always pass, buttons stay hidden before permissions finish loading, regular users match exact permission codes). Hiding UI controls is only cosmetic; real enforcement happens on the backend via `[RolePermission]`. See [Frontend Permissions](/frontend/permission).
4. **Keep error toasts in the page layer**: call `message.error(translateError(e))` in page-level `catch` blocks rather than inside API wrappers. Writing column titles as functions (`title: () => t('...')`) ensures headers update immediately when switching languages.

## Step 4: Add localized copy

The page introduces a new `sampleDoc.*` message namespace (`common.*` is already provided by the template).

Files dropped into `web/src/locales/ext/<locale>/` with a default object export are automatically discovered and merged by `locales/index.ts`—no manual registration needed. **The filename becomes the top-level namespace**, so `sampleDoc.ts` maps to `t('sampleDoc.*')`.

Create the Chinese locale file `web/src/locales/ext/zh-CN/sampleDoc.ts`:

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

Create the English locale file `web/src/locales/ext/en-US/sampleDoc.ts`:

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

If a backend endpoint returns a custom error message key (`msgKey`), such as `error.doc.titleDuplicated`, add the nested translation under `web/src/locales/ext/zh-CN/error.ts` and `en-US/error.ts` (omitting the leading `error.` prefix):

```ts
// web/src/locales/ext/zh-CN/error.ts
export default {
  doc: {
    titleDuplicated: '文档标题重复',
  },
}
```

Extension locale files are deep-merged recursively: your keys merge into the built-in `error` object, and overriding a single built-in message leaves its sibling entries intact. If an error key has no translation, the frontend falls back to the backend's `message`, and finally to the generic `error._fallback` message.

## Step 5: Configure the menu and verify the page

You do not need to edit `src/router/` manually. After sign-in, `web/src/composables/useAuthMenu.ts` builds dynamic routes from the backend menu tree and maps each menu's `Component` field to its `.vue` file via `import.meta.glob('/src/views/**/*.vue')`.

Sign in as an administrator, open **Menu Management**, and add a node:

| Field | Value | Notes |
|---|---|---|
| Type | Menu | Directories group items; buttons bind action permissions |
| Path | `/sample/doc` | Browser route path |
| Component | `sample/doc/index` | Maps to `/src/views/sample/doc/index.vue` (no leading slash or `.vue` suffix) |
| Application | Select target app | Top-level directories belong to an application |

Add the create, edit, and delete button permission codes under this menu and assign them to your test role in **Role Management**. Save, refresh the page or sign in again, and the new page appears in the sidebar.

If opening the page shows a missing-component notice and the browser console logs `[menu] 缺少视图组件`, the configured `Component` path does not match the file path—double-check casing and relative path spelling. See [Routing & Dynamic Menus](/frontend/routing) for details on dynamic routes and refresh recovery.

::: tip Check boolean return values
`SampleDoc`'s rename and delete endpoints return `false` with HTTP `200` to signal "record not found or access denied." Always check for `false` explicitly instead of relying only on `catch`.
:::

## Step 6: Local checks and verification checklist

Run linting and type checks inside `web/`:

```bash
npm run lint       # Lint check (run npm run lint:fix to auto-fix)
npm run typecheck  # TypeScript check (vue-tsc --noEmit)
```

Finish by walking through the full flow with a regular test account:

- [ ] Create a document, rename it, and delete it as a regular user, verifying the table refreshes after each action
- [ ] Revoke delete permission from the role in Role Management, refresh, and verify the Delete button disappears and direct delete requests return `403`
- [ ] Switch between Chinese and English in the top-right corner and confirm table headers, dialog titles, validation messages, and delete prompts all update
- [ ] Inspect `git diff` to confirm business types, API wrappers, and locale messages live in dedicated new files (`src/api/schema.d.ts` updating via `gen:api` is expected)

Once both backend and frontend pass verification, continue to [Production Config & Security Baseline](/guide/deployment/) to prepare for deployment.
