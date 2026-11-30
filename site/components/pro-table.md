# ProTable

`ProTable` (`tenon-naive-pro-table`) is the default column-driven table component in the Vue template. Maintain a single `columns` definition array and a `fetcher` function, and the component automatically generates the data table, top search bar, pagination bar, and column visibility panel.

## Quick Start: Minimal Paginated List

Taking the position management page (`web/src/views/system/position/index.vue`) as an example, a working paginated list needs only `columns`, `fetcher`, `storage-key`, and `@error`:

```vue
<script setup lang="ts">
import { useMessage } from 'naive-ui'
import { useI18n } from 'vue-i18n'
import { ProTable, type ProTableColumn } from 'tenon-naive-pro-table'
import { positionApi } from '@/api'
import { translateError } from '@/utils/error'
import type { SysPosition } from '@/types/api'

const { t } = useI18n()
const message = useMessage()

const columns: ProTableColumn<SysPosition>[] = [
  { key: 'name', title: () => t('position.name'), search: true },
  { key: 'code', title: () => t('position.code') },
  { key: 'createTime', title: () => t('common.createTime'), format: 'datetime', sorter: true },
]
</script>

<template>
  <ProTable
    :columns="columns"
    :fetcher="positionApi.page"
    storage-key="sys-position"
    @error="(e) => message.error(translateError(e))"
  />
</template>
```

### Common Column Options

| Option | Description |
| --- | --- |
| `key` | Field name; also used as the parameter name in search requests |
| `title` | Column header; **must be a function `() => t('...')`** so it updates on language switches |
| `search` | Set to `true` to generate a search input automatically, or pass an object to configure search control props (e.g. `{ props: { clearable: true } }`) |
| `options` | Static array or Vue `Ref` of options; automatically turns the search control into a select dropdown and can also map cell values |
| `format` | Built-in formatter, such as `format: 'datetime'` for local date-time formatting |
| `sorter` | Set to `true` to enable server-side sorting, passing `sortField` and `sortOrder` to `fetcher` when headers are clicked |
| `hideInTable` | Set to `true` to hide the column by default (can still be toggled on in column settings, or paired with `search: true` as a filter-only field) |
| `hideInSetting` | Set to `true` to omit the column from the column settings panel; commonly used for action columns |
| `fixed` | Pin direction (`'left'` or `'right'`); recommended to pin action columns to `'right'` |

## Adapting Backend Pagination and Sorting (`fetcher`)

`ProTable` has only one backend contract: `fetcher(params)` receives `{ page, pageSize, sortField, sortOrder, ...filters }` and returns `Promise<{ items, total }>`.

TenonAdmin's backend returns `PagedList<T>` (`{ current, size, total, items }`) and expects `Current`, `Size`, `SortField`, and `SortOrder` query parameters. The template provides two shared adapters—`pageParams` and `toPage`—in `web/src/api/index.ts` so business pages do not repeat this conversion:

```ts
// Convert frontend { page, pageSize } to backend { Current, Size }
const pageParams = (p: { page: number; pageSize: number }) => ({ Current: p.page, Size: p.pageSize })

// Convert backend PagedList<T> to ProTable's { items, total } contract
function toPage<T>(res): { items: T[]; total: number } {
  const p = unwrap<PagedList<T>>(res)
  return { items: p.items, total: p.total }
}

export const positionApi = {
  page: (params: { page: number; pageSize: number; name?: string; sortField?: string; sortOrder?: string }) =>
    client
      .GET('/api/v1/sys/position/page', {
        params: {
          query: {
            ...pageParams(params),
            Name: params.name,
            SortField: params.sortField,
            SortOrder: params.sortOrder,
          },
        },
      })
      .then((r) => toPage<SysPosition>(r)),
}
```

When adding new business pages, put your API wrappers in a dedicated file (such as `web/src/api/order.ts`) and import `pageParams`, `toPage`, and `unwrap` from `./index`. Backend sorting validates against an entity-property allowlist (case-insensitive; unrecognized fields fall back to default ordering).

## Search Bar, Slots, and Persisted Column Settings

### Search Bar Layouts

- **Standard grid layout (default)**: when there are many search fields, pass `:search="{ collapsible: true }"` to collapse overflow fields automatically.
- **Inline single-row layout**: in narrower spaces such as the right pane of a master-detail view, pass `:search="{ layout: 'inline' }"` to drop the outer card and render filters in a single row (see `web/src/views/system/dict/index.vue`).
- **External linked filters**: pass external filter state—such as the organization tree selection on the user page—via `:params="tableParams"`. Whenever `:params` changes, `ProTable` resets to page 1 and refetches automatically.

### Common Slots

| Slot | Purpose |
| --- | --- |
| `#toolbar` | Left side of the toolbar, typically for Add, Batch Delete, Import, and Export buttons (paired with `v-auth`) |
| `#toolbar-right` | Right-side toolbar extension area |
| `#header-{key}` | Custom header content for a specific column |
| `#empty` | Custom empty-state placeholder |
| `#pagination-prefix` | Custom content to the left of the pagination controls |

For permission checks on toolbar buttons and row actions, see [Permission Control](/frontend/permission).

### Persisted Column Settings and Native Pass-Through

- **Persisted column settings**: pass a unique `storage-key` (recommended format `{module}-{page}`, such as `sys-user` or `sys-position`). Column visibility, pinned direction, and density are saved automatically to `localStorage` with a `protable:` prefix.
- **Naive UI pass-through**: any prop or column option not intercepted by `ProTable`—including resizable columns (`resizable`), virtual scrolling (`:virtual-scroll` with `max-height`), summary rows (`:summary`), and cell merging (`rowSpan`, `colSpan`)—is forwarded directly to the underlying `n-data-table`.

## Localization and Error Handling

### Global Labels and Function-Based Column Titles

Built-in `ProTable` labels ("Search", "Reset", "Refresh", "Column Settings", "Density", and so on) are injected globally via `PRO_TABLE_DEFAULTS` in `web/src/main.ts` and bound to `vue-i18n`, so business pages do not need to pass `:labels`:

```ts
app.provide(
  PRO_TABLE_DEFAULTS,
  createProTableDefaults({
    labels: computed(() => {
      void i18n.global.locale.value
      const t = i18n.global.t
      return {
        search: t('common.search'),
        reset: t('common.reset'),
        refresh: t('proTable.refresh'),
        columnSettings: t('proTable.columnSettings'),
        // Remaining density, pinned-column, and expand/collapse labels
      }
    }),
  }),
)
```

Pass `:labels` on `<ProTable>` only when overriding copy for a specific page.

::: warning Column titles must be functions
Inside `columns`, always write `title: () => t('user.account')`. Writing `title: t('user.account')` evaluates the translation only once during component setup, so column headers will not update when the user switches languages.
:::

### Unified Error Notifications

`ProTable` does not show its own error dialogs or toasts. When `fetcher` throws, the component emits `@error`, which pages uniformly pass to `translateError` to translate backend numeric error codes:

```vue
<ProTable
  :columns="columns"
  :fetcher="userApi.page"
  @error="(e) => message.error(translateError(e))"
/>
```

## Filtered Exports with `ExportColumnsModal`

To export the table's current filtered result set, combine the built-in `ExportColumnsModal` with `tableRef.value?.params` to read active search inputs, sorting fields, and external `:params` (full example in `web/src/views/system/user/index.vue`):

```ts
import { useTemplateRef } from 'vue'
import type { ProTableInst } from 'tenon-naive-pro-table'
import { triggerBlobDownload } from '@/utils/download'
import type { ExportColumnDef, UserItem } from '@/types/api'

const tableRef = useTemplateRef<ProTableInst<UserItem>>('tableRef')

// Column keys must match the backend export profile definition
const exportColumns: ExportColumnDef[] = [
  { key: 'Account', title: 'Account' },
  { key: 'Name', title: 'Name' },
  { key: 'Phone', title: 'Phone' },
  { key: 'IsSuperAdmin', title: 'Super Admin', defaultSelected: false },
]

async function onExport(selectedKeys: string[]) {
  const p = tableRef.value?.params ?? {}
  const blob = await userApi.export({
    account: p.account || undefined,
    name: p.name || undefined,
    orgId: p.orgId || undefined,
    sortField: p.sortField || undefined,
    sortOrder: p.sortOrder || undefined,
    columns: selectedKeys.join(','),
  })
  triggerBlobDownload(blob, 'users-export.xlsx')
}
```

For backend export profiles and the complete Excel workflow, see [Excel Import & Export](/guide/import-export).

## Tree Tables and Master-Detail Layouts

### Tree Tables (Static Data Mode)

Pages that fetch an entire hierarchy at once without pagination—such as organization management (`org/index.vue`) and menu management (`menu/index.vue`)—use static `:data` mode:

```vue
<ProTable
  :columns="columns"
  :data="visibleTree"
  row-key="id"
  :pagination="false"
  :expanded-row-keys="expandedKeys"
  @update:expanded-row-keys="(keys) => (expandedKeys = keys)"
/>
```

Keep four caveats in mind when using static tree mode:

1. **Column widths and action grouping**: give the tree name column `minWidth: 220` and `fixed: 'left'`, and set `ellipsis: { tooltip: true }` on long text columns so rows do not wrap to uneven heights. When a row has more than two actions, group overflow actions into an `n-dropdown` ("More") and handle delete confirmation with `useConfirm().confirm` instead of nesting `n-popconfirm` inside a dropdown.
2. **Handle keyword filtering yourself**: in static `:data` mode, `ProTable` does not filter data client-side. Place the search input in `#toolbar` and filter via `computed` with `filterTree` from `web/src/utils/tree.ts` (preserving matching nodes, their subtrees, and ancestor paths).
3. **Do not mix controlled expansion with `default-expand-all`**: once `:expanded-row-keys` is passed, Naive UI treats the controlled array as the source of truth, and an initial `[]` overrides `default-expand-all` into an all-collapsed state. Initialize `expandedKeys` with `expandableIds(tree)` when you want the tree expanded by default, and recompute it after search results change so matches are not hidden inside collapsed parents.
4. **Refetch after inline status updates**: `filterTree` shallow-copies ancestor nodes when pruning. Mutating a row object directly during a search (such as `row.enabled = next`) writes to the copy and snaps back. Call `load()` to refetch the tree after an inline update succeeds.

### Active Row Selection in Master-Detail Pages

On master-detail pages such as dictionary management (`web/src/views/system/dict/index.vue`), use `:active-row-key` and `@row-click` to highlight the selected row. Call `e.stopPropagation()` inside inline buttons and `StatusSwitch` click handlers so interacting with row controls does not switch the selected row.

## Standalone Installation and Further Reference

You can install `ProTable` directly in any Vue 3 + Naive UI project outside TenonAdmin:

```bash
npm i tenon-naive-pro-table
```

For the full list of props, events, slots, and standalone setup details, see the [tenon-naive-pro-table README](https://github.com/Tenon-Net/tenon-naive-pro-table/blob/main/README.zh-CN.md).
