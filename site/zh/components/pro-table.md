# ProTable 列驱动表格

`ProTable`（`tenon-naive-pro-table`）是 Vue 模板默认使用的列驱动表格组件。开发者只需维护一份 `columns` 列定义数组和一个 `fetcher` 查询函数，组件就会自动生成数据表格、顶部搜索栏、分页栏以及列显隐设置面板。

## 快速上手：最小分页列表

以岗位管理页（`web/src/views/system/position/index.vue`）为例，一个可运行的分页列表最少只需传入 `columns`、`fetcher`、`storage-key` 和 `@error`：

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

### 常用列配置项

| 属性 | 说明 |
| --- | --- |
| `key` | 字段名；同时作为搜索请求里的参数名 |
| `title` | 列标题，**必须写成函数 `() => t('...')`**，以便响应语言切换 |
| `search` | 设为 `true` 自动在搜索栏生成输入框；也可传对象配置搜索控件属性（如 `{ props: { clearable: true } }`） |
| `options` | 静态数组或 Vue `Ref` 选项列表；配置后搜索控件自动变为下拉选择框，单元格也可配合做值映射 |
| `format` | 内置格式化器，例如 `format: 'datetime'` 按本地时间格式化 |
| `sorter` | 设为 `true` 开启服务端排序，点击表头后把 `sortField`、`sortOrder` 传给 `fetcher` |
| `hideInTable` | 设为 `true` 时默认不在表格显示（仍可在列设置里打开，或搭配 `search: true` 仅作搜索条件） |
| `hideInSetting` | 设为 `true` 时不在列设置面板中展示，常用于操作列 |
| `fixed` | 固定列方向（`'left'` 或 `'right'`），操作列建议固定在右侧 |

## 适配后端分页与排序（`fetcher`）

`ProTable` 对后端接口的唯一约定是：`fetcher(params)` 接收 `{ page, pageSize, sortField, sortOrder, ...搜索条件 }`，返回 `Promise<{ items, total }>`。

TenonAdmin 后端返回的是 `PagedList<T>`（`{ current, size, total, items }`），查询参数使用 `Current`、`Size`、`SortField`、`SortOrder`。模板在 `web/src/api/index.ts` 中提供了 `pageParams` 和 `toPage` 两个通用适配器，不需要在业务页面里重复转换：

```ts
// 前端 { page, pageSize } 转换为后端 { Current, Size }
const pageParams = (p: { page: number; pageSize: number }) => ({ Current: p.page, Size: p.pageSize })

// 后端 PagedList<T> 转换为 ProTable 约定的 { items, total }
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

业务项目新增页面时，建议将自己的接口封装放在独立文件（如 `web/src/api/order.ts`）中，从 `./index` 导入 `pageParams`、`toPage`、`unwrap` 复用即可。后端排序基于实体属性白名单校验（大小写不敏感，非法字段会自动回退默认排序）。

## 搜索栏、插槽与列设置持久化

### 搜索栏布局

- **标准网格布局（默认）**：当搜索项较多时，可设置 `:search="{ collapsible: true }"` 自动折叠多余搜索项。
- **单行窄栏布局**：在主从分栏右侧这类较窄空间里，设置 `:search="{ layout: 'inline' }"` 去掉外层卡片并以单行排列搜索项（参考 `web/src/views/system/dict/index.vue`）。
- **外部联动条件**：例如用户管理页左侧的机构树筛选，把额外条件通过 `:params="tableParams"` 传入 `ProTable`，参数变化时会自动回到第 1 页重新查询。

### 常用插槽

| 插槽名 | 用途 |
| --- | --- |
| `#toolbar` | 工具栏左侧区域，常放新增、批量删除、导入、导出等按钮（配合 `v-auth` 控制显隐） |
| `#toolbar-right` | 工具栏右侧扩展区域 |
| `#header-{key}` | 自定义指定列的表头内容 |
| `#empty` | 自定义空数据占位状态 |
| `#pagination-prefix` | 分页栏左侧自定义内容 |

工具栏按钮与行内操作列的权限写法详见[权限控制](/zh/frontend/permission)。

### 列设置持久化与底层透传

- **列设置持久化**：传入唯一的 `storage-key`（推荐按 `{模块}-{页面}` 命名，例如 `sys-user`、`sys-position`），表格会自动把列显隐、固定方向与密度保存到 `localStorage`（带 `protable:` 前缀）。
- **透传 Naive UI 能力**：列宽拖拽（列配置 `resizable`）、虚拟滚动（`:virtual-scroll` 与 `max-height`）、合计行（`:summary`）、合并单元格（列配置 `rowSpan`、`colSpan`）等未拦截的属性都会原样透传给底层的 `n-data-table`。

## 国际化文案与错误处理

### 全局标签与函数式列标题

`ProTable` 内置的「搜索」「重置」「刷新」「列设置」「密度」等界面文案已在 `web/src/main.ts` 通过 `PRO_TABLE_DEFAULTS` 全局注入，并与 `vue-i18n` 绑定，业务页面无需再手动传 `:labels`：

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
        // 其余密度、固定列与展开折叠文案
      }
    }),
  }),
)
```

只有需要单独覆盖某一页的按钮文案时，才给该页的 `<ProTable>` 传 `:labels`。

::: warning 列标题一定要写成函数
在 `columns` 数组中，列标题必须写成 `title: () => t('user.account')`。如果写成 `title: t('user.account')`，翻译函数只会在组件初始化时执行一次，切换中英文后表头不会跟着变化。
:::

### 统一错误提示

`ProTable` 内部不会主动弹出提示框。当 `fetcher` 抛错时，组件会触发 `@error` 事件，全站统一交给视图层的 `translateError` 翻译后端数字错误码后提示：

```vue
<ProTable
  :columns="columns"
  :fetcher="userApi.page"
  @error="(e) => message.error(translateError(e))"
/>
```

## 结合 `ExportColumnsModal` 实现带筛选导出

需要导出表格当前筛选结果时，可以通过模板内置的 `ExportColumnsModal` 选列弹窗，配合 `tableRef.value?.params` 读取表格当前的搜索条件、排序字段和外部 `:params` 参数（完整示例见 `web/src/views/system/user/index.vue`）：

```ts
import { useTemplateRef } from 'vue'
import type { ProTableInst } from 'tenon-naive-pro-table'
import { triggerBlobDownload } from '@/utils/download'
import type { ExportColumnDef, UserItem } from '@/types/api'

const tableRef = useTemplateRef<ProTableInst<UserItem>>('tableRef')

// 列 key 需与后端导出配置里的列定义保持一致
const exportColumns: ExportColumnDef[] = [
  { key: 'Account', title: '登录账号' },
  { key: 'Name', title: '姓名' },
  { key: 'Phone', title: '手机号' },
  { key: 'IsSuperAdmin', title: '超级管理员', defaultSelected: false },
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
  triggerBlobDownload(blob, '用户导出.xlsx')
}
```

后端导出配置与 Excel 导入导出全流程详见 [Excel 导入与导出](/zh/guide/import-export)。

## 树形表格与主从分栏

### 树形表格（静态数据模式）

组织机构（`org/index.vue`）、菜单管理（`menu/index.vue`）这类一次性拉取完整层级树、不需要分页的页面，使用静态 `:data` 模式：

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

使用静态树表模式时，注意以下四点：

1. **列宽与操作收口**：树形名称列建议设置 `minWidth: 220` 与 `fixed: 'left'`，长文本列配置 `ellipsis: { tooltip: true }` 防止换行撑高行高。操作按钮超过 2 个时收进 `n-dropdown`（「更多」），下拉里的删除确认使用 `useConfirm().confirm`（不要在下拉菜单内嵌套 `n-popconfirm`）。
2. **自行过滤关键字**：静态 `:data` 模式下，ProTable 不会自动做前端过滤。建议把搜索框放在 `#toolbar` 插槽里，结合 `computed` 与 `web/src/utils/tree.ts` 的 `filterTree` 自行过滤（保留命中节点及其子树和祖先路径）。
3. **受控展开不要混用 `default-expand-all`**：传入 `:expanded-row-keys` 后，Naive UI 以受控数组为准，初始的 `[]` 会覆盖 `default-expand-all` 导致全折叠。需要默认全展开时，用 `expandableIds(tree)` 初始化 `expandedKeys`，并在搜索结果变化后重新计算，避免命中节点藏在折叠的父节点里。
4. **行内状态修改后重新拉取数据**：`filterTree` 过滤时会对祖先节点做浅拷贝。如果在搜索状态下直接给行对象赋值（如 `row.enabled = next`），改的是副本，状态会回弹。树表行内变更成功后请直接调用 `load()` 重新拉取整棵树。

### 主从分栏选中行

在字典管理等主从页面（参考 `web/src/views/system/dict/index.vue`）中，使用 `:active-row-key` 与 `@row-click` 高亮当前选中行。行内按钮或 `StatusSwitch` 的点击事件记得调用 `e.stopPropagation()`，避免操作行内控件时意外触发行切换。

## 独立安装与更多文档

在非 TenonAdmin 的 Vue 3 + Naive UI 项目中可以直接安装使用：

```bash
npm i tenon-naive-pro-table
```

完整的 Props、事件、插槽和独立接入说明见 [tenon-naive-pro-table README](https://github.com/Tenon-Net/tenon-naive-pro-table/blob/main/README.zh-CN.md)。
