# React 单页快速上手

不修改任何后端代码，直接复用现有的岗位分页接口，就能在 `web-react/` 里跑通一个带动态菜单和权限控制的 React 页面。通过这个轻量示例，你可以快速熟悉页面文件、API 封装、生成类型、菜单配置和角色授权五个环节。

::: tip 需要完整的增删改查教程？
如果你要结合后端从零开发一个完整的业务模块（包含列表查询、新增、编辑、删除与弹窗表单），请直接查看[开发 React 业务页](/zh/guide/frontend-page-react)。
:::

## 1. 启动前后端服务

在仓库根目录分别启动后端示例宿主与 React 前端开发服务器：

```bash
dotnet run --project backend/samples/MinimalHost
```

```bash
npm --prefix web-react install
npm --prefix web-react run dev
```

React 前端默认运行在 `http://localhost:5174`。打开浏览器，使用后端首次启动时在控制台输出的管理员账号登录后台：

[![React 管理后台界面](/screenshots/react-admin.png)](/screenshots/react-admin.png)

进入**岗位管理**确认列表里至少有一条岗位记录。如果列表为空，先随手新建一条测试岗位，方便稍后验证新页面是否正确拉到了后端数据。

## 2. 了解涉及的四个位置

新增一个复用现有接口的页面，只需要接触以下四个位置：

| 位置 | 作用 | 本次操作 |
|---|---|---|
| `web-react/src/views/` | 存放业务页面组件 | 新建页面文件 |
| `web-react/src/api/index.ts` | 按业务领域封装好的接口函数 | 直接调用 `positionApi.page` |
| `web-react/src/api/schema.d.ts` | 从后端 OpenAPI 自动生成的类型定义 | 只读，禁止手动修改 |
| 后台「系统管理 → 菜单管理」 | 把页面组件注册成侧边栏菜单和路由 | 新增一条菜单记录 |

动态路由直接根据后台返回的菜单树生成，新增业务页面时不需要手动编辑路由表。

## 3. 新建静态页面组件

创建文件 `web-react/src/views/example/position-preview/index.tsx`：

```tsx
import { Card } from 'antd'

export default function PositionPreviewPage() {
  return (
    <Card title="岗位预览">页面组件已经成功加载。</Card>
  )
}
```

先保持纯静态内容，把「菜单 → 路由 → 页面文件」这条链路跑通后再接接口。

## 4. 在菜单管理里注册路由

打开后台的**系统管理 → 菜单管理**，在当前应用下新增一条菜单：

| 字段 | 填写内容 |
|---|---|
| 类型 | 菜单 |
| 名称 | 岗位预览 |
| 路由路径 | `/example/position-preview` |
| 组件路径 | `example/position-preview/index` |

组件路径相对于 `web-react/src/views/`，不需要带目录前缀，也不需要带 `.tsx` 后缀，直接从「组件路径」下拉列表里选择即可。保存后刷新浏览器，点击侧边栏的「岗位预览」，页面会显示刚才写好的文字。

如果页面提示找不到组件，对照检查三项路径是否完全一致：

```text
菜单组件路径：example/position-preview/index
本地文件路径：web-react/src/views/example/position-preview/index.tsx
浏览器访问路径：/example/position-preview
```

## 5. 接入真实接口和类型

路由通了以后，把 `web-react/src/views/example/position-preview/index.tsx` 替换为完整代码：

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
      title="岗位预览"
      extra={<Button loading={loading} onClick={() => void load()}>刷新</Button>}
    >
      {error && <Alert type="error" title={error} showIcon />}
      <List
        loading={loading}
        dataSource={rows}
        renderItem={(row) => (
          <List.Item>
            {row.name}（{row.code || '无编码'}）
          </List.Item>
        )}
      />
    </Card>
  )
}
```

刷新浏览器，列表会展示后端返回的岗位数据。页面代码只需要调用 `positionApi.page()`，令牌附加、401 自动刷新、CSRF 防护、响应解包和错误提示翻译全部由请求层统一处理。

### 后端接口变更后如何同步类型

`positionApi.page()` 内部通过 `openapi-fetch` 客户端发起请求，路径、查询参数和响应类型全部来自 `web-react/src/api/schema.d.ts`。后端新增或修改接口后，保持后端运行，在仓库根目录执行：

```bash
npm --prefix web-react run gen:api
```

命令会自动从后端拉取 `/openapi/v1.json` 并重新生成 `src/api/schema.d.ts`。如果后端运行在非默认地址，可以通过环境变量 `TENON_API_TARGET` 指定目标地址。切勿手动编辑 `schema.d.ts`，下次生成时会直接覆盖。

## 6. 为普通角色分配权限

超级管理员默认跳过权限检查。要让普通角色也能看到并使用这个页面，打开**系统管理 → 角色管理**，给对应角色同时勾选两项权限：

1. 新增的「岗位预览」菜单权限；
2. 岗位分页查询接口权限 `GET:/api/v1/sys/position/page`。

[![角色权限配置界面](/screenshots/role-permissions.png)](/screenshots/role-permissions.png)

只勾菜单不勾接口权限时，侧边栏能看到入口，但打开页面拉取数据时后端会返回 403。两项都勾选后，退出登录并换该普通角色账号重新登录，菜单和岗位列表就能正常显示。

## 7. 验证与收尾

逐项核对以下结果：

- 从侧边栏点击「岗位预览」能看到岗位列表，网络面板中的请求地址为 `/api/v1/sys/position/page`；
- 复制当前 URL 后直接刷新页面，页面能正常恢复，不会跳到 404；
- 撤掉普通角色的岗位查询接口权限后重新登录，直接请求接口会返回 403；
- 在仓库根目录执行代码检查与类型检查均通过：

```bash
npm --prefix web-react run lint
npm --prefix web-react run typecheck
```

## 延伸阅读

按实际需要查阅其余参考文档：

| 关注主题 | 参考文档 |
|---|---|
| 目录结构、入口装配与开发代理 | [项目结构与启动](/zh/frontend-react/structure) |
| 动态菜单、详情页约定路由与页面缓存 | [路由与动态菜单](/zh/frontend-react/routing) |
| 多应用门户选择、登录守卫与刷新恢复 | [多应用门户与路由守卫](/zh/frontend-react/portal-guards) |
| 请求客户端、401 自动刷新与敏感操作再认证 | [HTTP 请求层](/zh/frontend-react/request) |
| 响应解包、分页转换、长整型 ID 与错误码翻译 | [响应契约与错误码](/zh/frontend-react/api-contract) |
| 按钮权限组件 `<Can>` 与 `useHasPerm()` | [前端权限](/zh/frontend-react/permission) |
| 多语言配置、扩展目录与 Ant Design 日期本地化 | [国际化](/zh/frontend-react/i18n) |
| 主题变量、离线图标机制与常用内置组件速查 | [主题、图标与常用组件](/zh/frontend-react/appearance) |
| 从零搭建完整业务 CRUD 页面 | [开发 React 业务页](/zh/guide/frontend-page-react) |
