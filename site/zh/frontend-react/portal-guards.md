# 多应用门户与路由守卫

TenonAdmin 支持多应用门户：一个账号可以同时拥有多个后台应用（Module），每个应用有各自独立的菜单树与首页。在 `web-react/` 中，所有受保护路由都由常驻组件 `Protected`（`web-react/src/router/Protected.tsx`）统一守卫，门户初始化与应用切换则由模块级函数 `web-react/src/composables/useModule.ts` 负责。

## 路由守卫如何工作

`App.tsx` 只把 `/login`、`/oauth/callback`、`/mfa/bind` 设为公开路由，其余全部路径 `/*` 都交给 `<Protected />`。每次渲染时，`Protected` 按固定顺序检查四个条件，命中任意一条就立即短路返回：

```tsx
if (!sessionChecked) return <Spin size="large" />
if (!loggedIn) return <Navigate to="/login" replace />
if (mustChange) {
  return location.pathname === '/personal/password'
    ? lazyEl(PasswordPage)
    : <Navigate to="/personal/password" replace />
}
if (!routesReady && !booted) return <Spin size="large" />
return <DynamicRoutes />
```

四道关卡的职责依次为：

1. **Cookie 会话恢复（`!sessionChecked`）**：当后端启用 Cookie 会话模式时，`accessToken` 只保存在内存中，刷新页面后会清空。`Protected` 会先调用 `tryRestoreCookieSession()`，借助 HttpOnly refresh Cookie 静默换取新的访问令牌，避免已登录用户在刷新时被误踢回登录页。等待期间显示全屏加载图标。
2. **未登录拦截（`!loggedIn`）**：确认无有效 `accessToken` 后，直接重定向到 `/login`。
3. **强制改密拦截（`mustChange`）**：新建账号或密码被重置后，后端会返回 `mustChangePassword: true`。此时守卫会把用户锁定在 `/personal/password`（独立渲染，不展示布局壳和个人中心侧边导航），访问任何其他路径都会弹回改密页。把这一步放在门户初始化之前，可以避免先加载菜单、进入应用后再被弹回改密页。
4. **门户引导与动态路由重建（`!routesReady && !booted`）**：动态路由和菜单树只存在内存中，硬刷新或直接打开深链时 `routesReady` 为 `false`。`Protected` 的 `useEffect` 会触发一次 `enterInitial()` 重建门户状态与菜单树，期间显示加载状态。

### 为什么需要独立的 `booted` 标记

`routesReady` 只在成功进入某个具体应用并拉取到菜单树后才变为 `true`。如果账号停留在应用选择页 `/module`（例如拥有多个应用且没有默认应用），`routesReady` 会一直保持 `false`。因此组件内部维护一个本地状态 `booted` 来记录「本次会话已经执行过门户引导」，防止应用选择页反复触发 `enterInitial()`。当用户登出或切换账号（`loggedIn` 变为 `false`）时，`booted` 会自动重置为 `false`。

如果 `enterInitial()` 执行失败（例如获取应用列表接口异常），`Protected` 会捕获错误并清空 `auth` store 和 `user` store，随后的重渲染会自动把用户送回 `/login`。

## 门户初始化流程：`enterInitial()`

`web-react/src/composables/useModule.ts` 把门户进入逻辑写成模块级异步函数，方便路由守卫、登录页和应用选择页共同调用，不绑定任何组件的生命周期。

### 第一阶段：并行发送 3 个初始化请求

`doEnterInitial()` 进入门户时会通过 `Promise.all` 并行发出 **3 个请求**：

```ts
const [{ modules, defaultModuleId }, perm, profile] = await Promise.all([
  personalApi.modules(),
  personalApi
    .permissions()
    .then((codes) => ({ ok: true, codes }))
    .catch(() => ({ ok: false, codes: [] as string[] })),
  personalApi
    .profile()
    .then((p) => ({ sadm: p.isSuperAdmin, avatar: p.avatar ?? null }))
    .catch(() => ({
      sadm: useUserStore.getState().userInfo?.isSuperAdmin ?? false,
      avatar: null,
    })),
])
```

三个请求的失败处理策略各不相同，与权限控制保持一致：

| 请求接口 | 作用 | 失败时的处理方式 |
|---|---|---|
| `personalApi.modules()` | 拉取当前用户有权限的应用列表与默认应用 ID | **阻断并抛错**：`Protected` 捕获后清空登录态与授权态，返回 `/login` |
| `personalApi.permissions()` | 拉取当前用户的接口权限码集合 | **局部降级**：不阻断进门户，`permissionsLoaded` 保持 `false`，普通用户的所有受控按钮默认隐藏 |
| `personalApi.profile()` | 拉取最新个人资料（含 `isSuperAdmin` 与头像） | **局部降级**：不阻断进门户，`isSuperAdmin` 沿用登录响应中保存的用户快照（若无快照则按普通用户 `false` 处理），头像回退为 `null` |

### 第二阶段：自动选路并发送第 4 个请求拉取菜单

拿到应用列表后，`doEnterInitial()` 按从高到低的优先级决定直接进入哪个应用，或者停留在应用选择页：

```ts
if (modules.length === 0) return { chooser: true }
const remembered = useAuthStore.getState().currentModuleId
if (remembered && modules.some((m) => m.id === remembered)) return enter(remembered)
if (modules.length === 1) return enter(modules[0]!.id)
if (defaultModuleId && modules.some((m) => m.id === defaultModuleId)) return enter(defaultModuleId)
return { chooser: true }
```

决策顺序如下：

1. **未分配任何应用**：返回 `{ chooser: true }`，进入应用选择页显示空状态提示。
2. **恢复上次访问的应用**：`currentModuleId` 是 `auth` store 中唯一持久化到 `localStorage` 的字段。如果它仍在当前有权限的应用列表中，直接进入该应用（确保刷新页面或打开深链时回到原应用）。
3. **只有一个可用应用**：无需让用户选择，直接进入。
4. **命中默认应用**：后端返回的 `defaultModuleId`（可在应用选择页通过 `setDefault` 设定）仍在可用列表中，直接进入。
5. **以上都不满足**：返回 `{ chooser: true }`，停留在应用选择页 `/module` 等待用户手动选择。

一旦确定目标应用，`enter(moduleId)` 会发出**第 4 个请求** `personalApi.menu(moduleId)` 拉取该应用的菜单树，并把 `menuTree`、`currentModuleId` 和 `routesReady: true` 写入 `auth` store：

```ts
export async function enter(moduleId: ApiId): Promise<EnterResult> {
  const tree = await personalApi.menu(moduleId)
  useAuthStore.setState({ menuTree: tree, currentModuleId: moduleId, routesReady: true })
  return { chooser: false, moduleId }
}
```

当 `menuTree` 写入后，`DynamicRoutes` 自动重算动态路由并匹配当前 URL。若停留在选择页，`menuTree` 保持为空，`homePath` 自动回退到 `/module`，因此无需为选择页单独编写复杂的守卫分支。

### 首页计算规则：`homePath()`

访问根路径 `/` 或切换应用后，系统通过 `homePath()` 计算落点，优先级依次为：

1. 当前应用配置的 `defaultRoute`；
2. 菜单树中的第一个叶子菜单路径；
3. 如果以上都为空，回退到 `/module`（避免跳入无权限的页面导致 404）。

### 并发请求合并

开发模式下 React `<StrictMode>` 会触发 `useEffect` 重复挂载，多个入口也可能同时调用 `enterInitial()`。模块内通过共享正在进行的 Promise 避免重复拉取，请求结束后立即清理引用，保证下次硬刷新仍会重新向后端取数：

```ts
let inflight: Promise<EnterResult> | null = null

export function enterInitial(): Promise<EnterResult> {
  inflight ??= doEnterInitial().finally(() => {
    inflight = null
  })
  return inflight
}
```

## 切换应用与标签页清理

在后台顶栏切换应用时，调用的是 `switchModule(moduleId)`：

```ts
export async function switchModule(moduleId: ApiId): Promise<string> {
  await enter(moduleId)
  useTabsStore.getState().clearTabs()
  return homePath(useAuthStore.getState())
}
```

它依次完成三步：拉取新应用的菜单树并更新 `auth` store、清空旧应用残留的标签页（防止旧标签变成死链）、返回新应用首页路径交由页面组件执行路由跳转。

标签页只在切换应用（`switchModule`）和登出或换号（`useAuthStore.getState().reset()`）时清空。普通路由跳转时的标签追加由 `web-react/src/layouts/useTabSync.ts` 监听 `location.pathname` 自动完成；布局壳外的 `/module` 和 404 页面不会生成标签。

## 常见场景检查清单

修改门户、登录或路由守卫相关代码后，建议逐一核对以下入口行为：

- **未登录访问业务深链**：直接跳转到 `/login`；
- **强制改密账号登录**：只能停留在 `/personal/password`，手动修改地址栏仍会跳回改密页；
- **单应用账号登录**：跳过选择页，直接进入应用首页；
- **多应用且无默认应用账号登录**：停留在 `/module` 选择页，选中后进入对应应用；
- **业务页硬刷新**：恢复会话与菜单后停留在原 URL，且网络面板中不会因 `StrictMode` 并发重复发出初始化请求；
- **切换应用**：旧应用标签全部清空，新应用首页自动成为第一个标签。

关于前端按钮权限如何消费 `enterInitial()` 拉回来的权限码与超管标记，请继续查看[前端权限](/zh/frontend-react/permission)。
