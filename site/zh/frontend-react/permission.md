# 前端权限

TenonAdmin 的权限码直接使用规范化后的后端路由（形如 `POST:/api/v1/sys/user`），前后端共享同一套标识，无需维护额外的权限编码映射。在 `web-react/` 中，按钮和区域级的权限控制通过 `<Can>` 组件和 `useHasPerm()` Hook 完成：有权限才渲染对应内容，无权限则返回 `null`，元素不会进入 DOM。

::: warning 前端权限只负责交互体验
`<Can>` 和 `useHasPerm()` 只用来隐藏或禁用无权操作的界面元素，避免误点。真正的权限校验始终在服务端由 `[RolePermission]` 过滤器强制执行，未授权请求即使绕过前端也会收到 HTTP 403。
:::

## 快速用法：`<Can>` 与 `useHasPerm()`

### 1. 用 `<Can>` 包裹受控按钮

最常见的场景是在工具栏中按权限码控制按钮显隐（源码见 `web-react/src/components/Can.tsx`）：

```tsx
import { Button } from 'antd'
import { Can } from '@/components/Can'

// 单个权限码
<Can code="POST:/api/v1/sys/user">
  <Button type="primary" onClick={openAdd}>新增</Button>
</Can>

// 多个权限码，默认满足任意一个即显示（OR）
<Can code={['PUT:/api/v1/sys/user/{id}', 'DELETE:/api/v1/sys/user/{id}']}>
  <Button>管理操作</Button>
</Can>

// 传入 every，全部满足才显示（AND）
<Can code={['GET:/api/v1/sys/user/page', 'POST:/api/v1/sys/user/export']} every>
  <Button>导出用户</Button>
</Can>
```

`<Can>` 的实现非常精简：

```tsx
export function Can({
  code,
  every = false,
  children,
}: {
  code: string | string[]
  every?: boolean
  children: ReactNode
}) {
  const has = useHasPerm()
  const codes = Array.isArray(code) ? code : [code]
  const ok = every ? codes.every(has) : codes.some(has)
  return ok ? <>{children}</> : null
}
```

权限未命中时直接返回 `null`，React 不会创建对应的 DOM 节点。

### 2. 用 `useHasPerm()` 处理复杂条件或禁用态

在表格操作列、下拉菜单或状态开关中，往往需要把接口权限码和业务数据状态叠加判断（例如超级管理员行不允许删除或停用）。这时在组件顶部调用一次 `useHasPerm()` 拿到判断函数即可：

```tsx
import { Button, Dropdown, Space, type MenuProps } from 'antd'
import { useHasPerm } from '@/stores/auth'
import { StatusSwitch } from '@/components/StatusSwitch'

const has = useHasPerm()

// 1. 组合业务条件（如超级管理员行不可删除）
const canEdit = has('PUT:/api/v1/sys/user/{id}')
const canDelete = !record.isSuperAdmin && has('DELETE:/api/v1/sys/user/{id}')

// 操作列渲染
<Space size={4}>
  {canEdit && <Button type="link" size="small" onClick={() => openEdit(record)}>编辑</Button>}
  {canDelete && <Button type="link" size="small" danger onClick={() => handleDelete(record)}>删除</Button>}
</Space>

// 2. 下拉菜单按权限动态过滤，若一项都没有则隐藏整个「更多」按钮
const moreItems = ([
  has('POST:/api/v1/sys/org/add') ? { key: 'addChild', label: '新增下级' } : null,
  has('DELETE:/api/v1/sys/org/{id}') ? { key: 'delete', label: '删除', danger: true } : null,
] as MenuProps['items'])!.filter(Boolean)

{moreItems.length > 0 && (
  <Dropdown menu={{ items: moreItems, onClick: onMore }} trigger={['click']}>
    <Button type="link" size="small">更多</Button>
  </Dropdown>
)}

// 3. 状态开关更适合置灰而非隐藏，将权限接到 disabled
<StatusSwitch
  value={record.enabled}
  disabled={record.isSuperAdmin || !has('PUT:/api/v1/sys/user/{id}/enabled')}
  request={(next) => userApi.setEnabled(record.id, next)}
  onChange={reload}
/>
```

如果在组件之外（例如普通工具函数）需要判断权限，直接调用纯函数 `hasPerm(useAuthStore.getState(), code)` 即可。

## 权限判断规则：`hasPerm`

`<Can>`、`useHasPerm()` 和组件外调用共用 `web-react/src/stores/auth.ts` 里的纯函数 `hasPerm`：

```ts
export function hasPerm(
  s: Pick<AuthState, 'isSuperAdmin' | 'permissionsLoaded' | 'permissionCodes'>,
  code: string,
): boolean {
  return s.isSuperAdmin ? true : s.permissionsLoaded && s.permissionCodes.includes(code)
}
```

判定逻辑分为三种状态：

1. **超级管理员（`isSuperAdmin === true`）**：直接放行，与后端超级管理员声明绕过规则一致。
2. **权限码尚未成功加载（`permissionsLoaded === false`）**：对普通用户一律返回 `false`（安全收紧，隐藏受控按钮），避免权限接口异常时误把未授权按钮显示出来。
3. **已加载权限的普通用户**：检查 `permissionCodes` 是否精确包含目标 `code`。当 `permissionCodes` 为空数组时，所有受控按钮均保持隐藏；因为超管身份由独立的 `isSuperAdmin` 字段表示，空权限数组永远不会被误判为超管。

### 为什么拆分 `hasPerm` 和 `useHasPerm()`

Zustand 选择器每次渲染都会用 `Object.is` 对比返回值。如果在选择器里直接返回新闭包，会导致组件无限重渲染。因此 `auth.ts` 把判定逻辑抽成纯函数 `hasPerm`，再由 `useHasPerm()` 只订阅 `isSuperAdmin`、`permissionsLoaded`、`permissionCodes` 三个字段并用 `useCallback` 包装。这样 `menuTree`、`routesReady` 等无关字段变化时，页面里大量的权限按钮不会跟着无效重渲染。

## 权限数据的来源与持久化策略

身份认证与授权状态按生命周期拆在两个 Zustand store 中：

| Store | 位置 | 职责 | 持久化策略 |
|---|---|---|---|
| `user` store | `src/stores/user.ts` | 令牌、会话模式（`body` / `cookie`）、CSRF 标记、用户基本信息（含登录快照 `isSuperAdmin`） | 普通令牌模式持久化令牌和用户信息；Cookie 会话模式只持久化会话模式、CSRF 标记与用户信息，`accessToken` 仅存内存，`refreshToken` 由 HttpOnly Cookie 托管 |
| `auth` store | `src/stores/auth.ts` | 应用列表、当前应用 ID、默认应用 ID、菜单树、`permissionCodes`、`permissionsLoaded`、`isSuperAdmin`、`routesReady` | 仅持久化 `currentModuleId` 一项，其余全部只存内存 |

只持久化 `currentModuleId` 是刻意的设计：动态路由和权限码每次刷新页面都必须向后端重新拉取，既能防止权限变更后前端长期使用过期缓存，也能避免把 `routesReady: true` 写进 `localStorage` 后跳过路由重建导致页面 404。

### 门户初始化如何加载权限数据

登录或硬刷新后，`Protected` 守卫会触发 `web-react/src/composables/useModule.ts` 里的 `enterInitial()`。它会并行发出 **3 个请求**，随后按选路规则确定应用后再发 **第 4 个请求**拉取菜单树：

1. **`personalApi.modules()`**：拉取可用应用列表和默认应用 ID。若失败，门户初始化整体失败并清空登录态返回登录页。
2. **`personalApi.permissions()`**：拉取权限码数组。成功时写入 `permissionCodes` 并把 `permissionsLoaded` 设为 `true`；失败时局部降级（不阻断进入后台），`permissionsLoaded` 保持 `false`，普通用户的受控按钮默认隐藏。
3. **`personalApi.profile()`**：拉取最新个人资料与 `isSuperAdmin` 标记。失败时局部降级，沿用登录响应中保存的 `userInfo.isSuperAdmin` 快照（无快照时按普通用户 `false` 处理）。
4. **`personalApi.menu(moduleId)`**：自动命中唯一应用、上次记住的应用或默认应用后，由 `enter(moduleId)` 拉取该应用的菜单树并写入 `menuTree` 与 `routesReady: true`。

门户选路与路由守卫的完整细节见[多应用门户与路由守卫](/zh/frontend-react/portal-guards)。

## 权限码格式与双端验证

接口权限码与后端路由模板一一对应，格式为 `{HTTP方法}:/{路由模板}`，例如：

- 分页查询：`GET:/api/v1/sys/user/page`
- 新增记录：`POST:/api/v1/sys/user`
- 按 ID 更新：`PUT:/api/v1/sys/user/{id}`
- 按 ID 删除：`DELETE:/api/v1/sys/user/{id}`

[![角色权限配置界面](/screenshots/role-permissions.png)](/screenshots/role-permissions.png)

跨角色并排对比、双向反查权限持有用户以及异常配置巡检，可在权限视图（`/system/permission-insight`）和角色对比矩阵中完成，详情见[权限视图与角色对比矩阵](/zh/guide/permission-insight)。

开发完新功能后，建议用两个普通测试角色（一个授予该菜单与接口权限，一个不授予）完成验收：

1. 有权限的账号登录后能看到菜单、工具栏按钮和行内操作，操作成功；
2. 无权限的账号看不到普通受控按钮，受保护的状态开关处于禁用状态；
3. 使用无权限账号的令牌直接请求后端接口，服务端稳定返回 HTTP 403。

后端权限码自动收集与 `[RolePermission]` 校验原理见[请求管线](/zh/backend/request-pipeline)和[可替换性模型](/zh/backend/replaceability)。
