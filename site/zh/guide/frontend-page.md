# 开发 Vue 页面

后端的 `SampleDoc` 接口就绪后，可以给它开发一个完整的 Vue 3 + Naive UI 管理页面：展示文档标题列表，并支持新增、编辑、删除、按钮权限控制和中英文切换。

开始前，请先完成[开发后端模块](/zh/guide/business-module)，确认后端正在运行、`/openapi/v1.json` 中已出现 `/api/v1/sample/doc`，且 `web/` 前端模板能正常启动。

> 如果你使用的是 React 模板（`web-react/`），请直接查看[开发 React 页面](/zh/guide/frontend-page-react)。

## 第一步：从 OpenAPI 生成接口类型

前端不手写后端接口路径和请求体类型，而是直接从运行中的后端 OpenAPI 文档生成。确保后端处于启动状态，然后在 `web/` 目录下执行：

```bash
npm run gen:api
```

脚本 `web/scripts/gen-api.mjs` 会调用 `openapi-typescript`，默认从 `http://localhost:5100/openapi/v1.json` 拉取接口定义并输出到 `web/src/api/schema.d.ts`。如果后端运行在其他地址或端口，可通过环境变量 `TENON_API_TARGET` 指定：

```bash
TENON_API_TARGET=http://localhost:5200 npm run gen:api
```

生成完成后，在 `web/src/api/schema.d.ts` 中搜索 `/api/v1/sample/doc`，确认新增接口已出现在类型定义里。如果后端未启动，该命令会报错退出。

::: warning 不要手工修改 `schema.d.ts`
`src/api/schema.d.ts` 是自动生成的文件。后端接口有任何变更时重新运行 `npm run gen:api` 即可，手动修改的内容会在下次生成时被覆盖。
:::

想了解请求客户端与 OpenAPI 契约的底层工作方式，可以查阅[后端接口契约与错误码](/zh/frontend/api-contract)。

## 第二步：定义类型与封装 API

::: tip 把业务代码放在独立新文件中
新建模块时，建议把类型定义、API 封装和国际化文案放在自己模块的新文件里，尽量不要往模板原有的 `src/types/api.ts`、`src/api/index.ts`、`src/locales/zh-CN.ts` 中追加业务代码。这样日后同步上游模板更新时能大幅减少合并冲突，详见[同步上游更新（Fork）](/zh/guide/sync-fork)。
:::

### 1. 创建领域类型

新建 `web/src/types/sample.ts`（后端默认采用驼峰 JSON 序列化，主键使用公共 `ApiId` 类型以兼容大整数雪花 ID）：

```ts
import type { ApiId } from '@/types/api'

/** 示例文档（对应后端 SampleDoc） */
export interface SampleDoc {
  id: ApiId
  title: string
}
```

### 2. 封装业务 API

新建 `web/src/api/sample.ts`，直接复用模板导出的请求客户端 `client` 和响应解包函数 `unwrap`：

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

`unwrap` 会统一解包后端返回结果：业务失败（`code !== 0`）或 HTTP 校验异常（如 `ProblemDetails`）都会统一抛出 `ApiError`，页面层捕获后交给 `translateError` 展示提示即可，详见[HTTP 请求与错误处理](/zh/frontend/request)。

这里的 `list` 接口返回普通数组，直接使用 `unwrap` 即可。如果你的真实业务接口返回分页对象 `PagedList<T>`，可以直接复用 `src/api/index.ts` 导出的 `pageParams` 和 `toPage`（写法可参考内置的 `userApi.page`）。

## 第三步：编写列表与增删改弹窗

写页面前，建议先翻一眼 `web/COMPONENTS.md`，里面列出了模板内置的所有共享组件和组合函数（如 `FormContainer`、`useConfirm`、`ProTable` 等）。

由于 `SampleDoc` 是不分页的简单列表，直接使用 Naive UI 的 `NDataTable` 搭配模板内置的 `FormContainer`（支持弹窗与抽屉切换）即可；如果需要分页与顶部搜索区，可以改用 `ProTable`。

新建 `web/src/views/sample/doc/index.vue`：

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

代码中有四处模板约定值得注意：

1. **表单容器自动管理提交态与关闭**：`FormContainer` 接收 `:on-confirm="save"`，点击确认时自动进入 loading 状态，无需手写 `saving` 变量。在 `save()` 开头执行 `formRef.value?.validate()`，校验失败或接口失败返回 `false`（或抛出异常）时弹窗不会关闭，方便用户修改后重试；正常执行完毕则自动关闭。
2. **删除确认统一走 `useConfirm().run`**：`n-popconfirm` 负责确认触发，`run(action, successMsg)` 负责执行请求并统一弹出成功或失败提示，返回 `true` 时再刷新列表。
3. **按钮级权限控制**：
   - 在 `<template>` 中使用 `v-auth` 指令（传入后端路由权限码，如 `'POST:/api/v1/sample/doc'`）。无权限时指令通过设置 `display: none` 隐藏按钮（不移除 DOM 节点），当权限变化时会自动更新显隐状态。
   - 在表格操作列的 `h()` 渲染函数中无法使用指令，改用 `authStore.hasPerm(...)` 判断是否渲染按钮。
   - 两种方式共用同一套判定规则（超级管理员全放行、权限未加载完成时隐藏、普通用户按权限码精确匹配）。前端隐藏按钮只是界面控制，真正拦截越权请求依靠后端 `[RolePermission]`，详见[权限控制](/zh/frontend/permission)。
4. **错误提示留在页面层**：在页面 `catch` 中统一调用 `message.error(translateError(e))`，不在 API 文件里直接弹提示框。列标题写成 `title: () => t('...')` 函数形式，切换语言时才能即时更新。

## 第四步：补充中英文文案

页面使用了 `sampleDoc.*` 这一组新文案（`common.*` 为模板内置通用文案，可直接复用）。

模板在 `web/src/locales/ext/<locale>/` 目录下提供了自动加载机制：只要把新文件放进对应语言目录并默认导出对象，`locales/index.ts` 会自动扫描并合并，无需手动注册。**文件名就是顶层命名空间**，例如 `sampleDoc.ts` 对应 `t('sampleDoc.*')`。

新建中文文案 `web/src/locales/ext/zh-CN/sampleDoc.ts`：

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

新建英文文案 `web/src/locales/ext/en-US/sampleDoc.ts`：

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

如果后端接口返回了自定义的错误消息键（`msgKey`），例如 `error.doc.titleDuplicated`，可以在 `web/src/locales/ext/zh-CN/error.ts` 和 `en-US/error.ts` 中按嵌套结构补充对应翻译（去掉最外层的 `error.` 前缀）：

```ts
// web/src/locales/ext/zh-CN/error.ts
export default {
  doc: {
    titleDuplicated: '文档标题重复',
  },
}
```

扩展目录采用递归深合并：你补充的键只会并入内置的 `error` 对象，修改其中某一条内置文案也不会影响同级的其他错误文案。如果某个错误键未配置翻译，前端会自动回退显示后端返回的 `message`，再回退到通用错误提示 `error._fallback`。

## 第五步：配置菜单并验证页面

不需要手动修改 `src/router/`。登录后，`web/src/composables/useAuthMenu.ts` 会根据后端返回的菜单树自动注册动态路由，并通过 `import.meta.glob('/src/views/**/*.vue')` 把菜单的 `Component` 字段映射到对应的 `.vue` 文件。

使用管理员账号登录后台，进入**菜单管理**新增节点：

| 字段 | 填写值 | 说明 |
|---|---|---|
| 类型 | 菜单 | 目录只用于分组，按钮用于绑定操作权限 |
| 路由路径（Path） | `/sample/doc` | 浏览器访问路径 |
| 组件路径（Component） | `sample/doc/index` | 映射到 `/src/views/sample/doc/index.vue`（不带前缀和 `.vue` 后缀） |
| 所属应用 | 选择对应应用 | 顶级目录需要归属某个应用 |

接着在该菜单下配置增删改按钮权限码，并在**角色管理**中勾选授权给测试角色。保存后刷新页面或重新登录，左侧菜单就会出现新页面。

如果打开页面时看到组件缺失提示，且浏览器控制台打印 `[menu] 缺少视图组件`，说明菜单配置的 `Component` 与实际文件路径不匹配，核对大小写和相对路径即可。动态路由和刷新恢复原理见[路由与动态菜单](/zh/frontend/routing)。

::: tip 注意检查布尔返回值
`SampleDoc` 的修改和删除接口用返回 `false` 表示「记录不存在或无权操作」，此时 HTTP 状态码仍是 `200`。因此页面必须检查返回值是否为 `false`，不能仅依赖 `catch` 判断成功。
:::

## 第六步：本地检查与自检清单

在 `web/` 目录下运行代码检查和类型检查：

```bash
npm run lint       # 代码规范检查（可用 npm run lint:fix 自动修复）
npm run typecheck  # TypeScript 类型检查（vue-tsc --noEmit）
```

最后用普通测试账号走一遍完整流程：

- [ ] 用普通用户新增一条文档、修改标题、删除记录，确认每次操作后列表同步刷新
- [ ] 在角色管理中撤销该角色的删除权限，刷新后确认删除按钮已隐藏，且直接请求删除接口会返回 `403`
- [ ] 在右上角切换中英文，确认表头、弹窗标题、表单校验提示和删除确认文案均正常切换
- [ ] 检查 `git diff`，确认业务类型、API 和文案都在新建的独立文件中（`src/api/schema.d.ts` 随 `gen:api` 更新属于正常变更）

前后端都验证通过后，下一步可以准备上线部署，请查看[生产配置与安全基线](/zh/guide/deployment/)。
