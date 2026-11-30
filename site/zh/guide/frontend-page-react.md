# 开发 React 页面

后端的 `SampleDoc` 接口就绪后，可以给它开发一个完整的 React 19 + Ant Design 管理页面：展示文档标题列表，并支持新增、编辑、删除、按钮权限控制和中英文切换。

开始前，请先完成[开发后端模块](/zh/guide/business-module)，确认后端正在运行、`/openapi/v1.json` 中已出现 `/api/v1/sample/doc`，且 `web-react/` 前端模板能正常启动。

## 第一步：从 OpenAPI 生成接口类型

前端不手写后端接口路径和请求体类型，而是直接从运行中的后端 OpenAPI 文档生成。确保后端处于启动状态，然后在 `web-react/` 目录下执行：

```bash
npm run gen:api
```

脚本 `web-react/scripts/gen-api.mjs` 会调用 `openapi-typescript`，默认从 `http://localhost:5100/openapi/v1.json` 拉取接口定义并输出到 `web-react/src/api/schema.d.ts`。如果后端运行在其他地址或端口，可通过环境变量 `TENON_API_TARGET` 指定：

```bash
TENON_API_TARGET=http://localhost:5200 npm run gen:api
```

生成完成后，在 `web-react/src/api/schema.d.ts` 中搜索 `/api/v1/sample/doc`，确认新增接口已出现在类型定义里。如果后端未启动，该命令会报错退出。

::: warning 不要手工修改 `schema.d.ts`
`src/api/schema.d.ts` 是自动生成的文件。后端接口有任何变更时重新运行 `npm run gen:api` 即可，手动修改的内容会在下次生成时被覆盖。
:::

想了解请求客户端与 OpenAPI 契约的底层工作方式，可以查阅[后端接口契约与错误码](/zh/frontend-react/api-contract)。

## 第二步：定义类型与封装 API

::: tip 把业务代码放在独立新文件中
新建模块时，建议把类型定义、API 封装和国际化文案放在自己模块的新文件里，尽量不要往模板原有的 `src/types/api.ts`、`src/api/index.ts`、`src/locales/zh-CN.ts` 中追加业务代码。这样日后同步上游模板更新时能大幅减少合并冲突，详见[同步上游更新（Fork）](/zh/guide/sync-fork)。
:::

### 1. 创建领域类型

新建 `web-react/src/types/sample.ts`（后端默认采用驼峰 JSON 序列化，主键使用公共 `ApiId` 类型以兼容大整数雪花 ID）：

```ts
import type { ApiId } from '@/types/api'

/** 示例文档（对应后端 SampleDoc） */
export interface SampleDoc {
  id: ApiId
  title: string
}
```

### 2. 封装业务 API

新建 `web-react/src/api/sample.ts`，直接复用模板导出的请求客户端 `client` 和响应解包函数 `unwrap`：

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

`unwrap` 会统一解包后端返回结果：业务失败（`code !== 0`）或 HTTP 校验异常（如 `ProblemDetails`）都会统一抛出 `ApiError`，页面层捕获后交给 `translateError` 展示提示即可，详见[HTTP 请求与错误处理](/zh/frontend-react/request)。

这里的 `list` 接口返回普通数组，直接使用 `unwrap` 即可。如果你的真实业务接口返回分页对象 `PagedList<T>`，可以直接复用 `src/api/index.ts` 导出的 `pageParams` 和 `toPage`（写法可参考内置的 `positionApi.page`）。

## 第三步：编写列表与增删改弹窗

写页面前，建议先查看 `web-react/COMPONENTS.md`，里面列出了模板内置的所有共享组件和 Hooks（如 `DataTable`、`FormContainer`、`Can`、`useConfirm`、`useBatchDelete` 等）。

由于 `SampleDoc` 是不分页的简单列表，直接使用 Ant Design 的 `Table` 搭配模板内置的 `FormContainer`（支持弹窗与抽屉切换）即可；如果业务需要分页查询和顶部筛选表单，可改用内置的 `<DataTable>` 组件（参考 `web-react/src/views/system/position/index.tsx`）。

新建 `web-react/src/views/sample/doc/index.tsx`：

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

代码中有四处模板约定值得注意：

1. **表单容器自动管理提交态与关闭**：`FormContainer` 接收 `onConfirm={save}`，点击确认后自动为确认按钮开启 loading，并在提交期间锁定遮罩、关闭按钮、取消按钮和 Esc 键，防止中途关闭导致状态错乱。在 `save` 开头执行 `form.validateFields()`，校验失败抛出错误或业务失败 `return false` 时，容器不会关闭，方便用户修正后重试。
2. **确认提示与消息提示**：
   - 统一通过 `App.useApp()` 获取 `message`，确保提示跟随应用主题和语言设置。
   - `useConfirm()` 提供三个常用方法：`run(action, successMsg)` 搭配 `Popconfirm` 内联确认使用，自动处理成功和失败提示并返回执行是否成功；对于较重的操作（如批量删除），可以使用 `confirm({ content, action, successMsg })` 弹出确认对话框。
3. **按钮级权限控制**：
   - 在 JSX 中用 `<Can code="POST:/api/v1/sample/doc">` 包裹受控按钮，无权限时不渲染子节点。`code` 也支持传入数组（默认满足任一权限码即可，加上 `every` 属性表示需同时满足全部权限码）。
   - 在表格列 `render` 或逻辑判断中调用 `useHasPerm()` 返回的函数，它按权限字段细粒度订阅 Zustand 状态，避免无关状态变化触发重渲染。
   - 两种方式共用同一套判定规则（超级管理员全放行、权限未加载完成时拒绝、普通用户按权限码精确匹配）。前端控制只影响界面显隐，真正拦截越权请求依靠后端 `[RolePermission]`，详见[权限控制](/zh/frontend-react/permission)。
4. **错误提示留在页面层**：在页面 `catch` 中统一调用 `message.error(translateError(e))`，不在 API 文件中直接弹出提示。

## 第四步：补充中英文文案

页面使用了 `sampleDoc.*` 这一组新文案（`common.*` 为模板内置通用文案，可直接复用）。

模板在 `web-react/src/locales/ext/<locale>/` 目录下提供了自动加载机制：只要把新文件放进对应语言目录并默认导出普通对象（`export default { ... }`），`locales/index.ts` 会自动扫描并合并进 i18next，无需手动注册。**文件名就是顶层命名空间**，例如 `sampleDoc.ts` 对应 `t('sampleDoc.*')`。

模板中的插值占位符统一使用单花括号（如 `{title}`），无需写成双花括号。

新建中文文案 `web-react/src/locales/ext/zh-CN/sampleDoc.ts`：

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

新建英文文案 `web-react/src/locales/ext/en-US/sampleDoc.ts`：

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

如果后端接口返回了自定义的错误消息键（`msgKey`），例如 `error.doc.titleDuplicated`，可以在 `web-react/src/locales/ext/zh-CN/error.ts` 和 `en-US/error.ts` 中按嵌套结构补充对应翻译（去掉最外层的 `error.` 前缀）：

```ts
// web-react/src/locales/ext/zh-CN/error.ts
export default {
  doc: {
    titleDuplicated: '文档标题重复',
  },
}
```

扩展目录采用递归深合并：你补充的键只会并入内置的 `error` 对象，修改其中某一条内置文案也不会影响同级的其他错误文案。如果某个错误键未配置翻译，前端会自动回退显示后端返回的 `message`，再回退到通用错误提示 `error._fallback`。

## 第五步：配置菜单并验证页面

不需要手动修改 `src/router/`。登录后，`web-react/src/router/buildRoutes.tsx` 会通过 `import.meta.glob` 扫描 `/src/views/**/*.tsx`，按后端返回的菜单树自动生成动态路由并懒加载页面组件。

使用管理员账号登录后台，进入**菜单管理**新增节点：

| 字段 | 填写值 | 说明 |
|---|---|---|
| 类型 | 菜单 | 目录只用于分组，按钮用于绑定操作权限 |
| 路由路径（Path） | `/sample/doc` | 浏览器访问路径 |
| 组件路径（Component） | `sample/doc/index` | 映射到 `/src/views/sample/doc/index.tsx`（不带前缀和 `.tsx` 后缀） |
| 所属应用 | 选择对应应用 | 顶级目录需要归属某个应用 |

接着在该菜单下配置增删改按钮权限码，并在**角色管理**中勾选授权给测试角色。保存后刷新页面或重新登录，左侧菜单就会出现新页面。

如果打开页面时看到组件缺失提示，且浏览器控制台打印 `[menu] 缺少视图组件:`，说明菜单配置的 `Component` 与实际文件路径不匹配，核对大小写和相对路径即可。动态路由和权限守卫机制见[路由与动态菜单](/zh/frontend-react/routing)。

::: tip 注意检查布尔返回值
`SampleDoc` 的修改和删除接口用返回 `false` 表示「记录不存在或无权操作」，此时 HTTP 状态码仍是 `200`。因此页面必须检查返回值是否为 `false`，不能仅依赖 `catch` 判断成功。
:::

## 第六步：本地检查与自检清单

在 `web-react/` 目录下运行代码检查和类型检查：

```bash
npm run lint       # 代码规范检查（可用 npm run lint:fix 自动修复）
npm run typecheck  # TypeScript 类型检查（tsc --noEmit）
```

最后用普通测试账号走一遍完整流程：

- [ ] 用普通用户新增一条文档、修改标题、删除记录，确认每次操作后列表同步刷新
- [ ] 在角色管理中撤销该角色的删除权限，刷新后确认删除按钮已隐藏，且直接请求删除接口会返回 `403`
- [ ] 在右上角切换中英文，确认表头、弹窗标题、表单校验提示和删除确认文案均正常切换
- [ ] 检查 `git diff`，确认业务类型、API 和文案都在新建的独立文件中（`src/api/schema.d.ts` 随 `gen:api` 更新属于正常变更）

前后端都验证通过后，下一步可以准备上线部署，请查看[生产配置与安全基线](/zh/guide/deployment/)。
