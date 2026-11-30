# 路由与动态菜单

`web-react/` 的路由表由静态壳与动态菜单两部分组合而成，直接交给 React Router 的 `useRoutes` 渲染。登录、切换应用或刷新页面后，只要 Zustand 中的 `menuTree` 更新，`useRoutes` 就会自动重新计算并匹配当前 URL，无需手工维护业务路由表。

```text
顶层路由（App.tsx）
  ├─ /login              登录页（公开）
  ├─ /oauth/callback     第三方登录回调（公开）
  ├─ /mfa/bind           多因素认证绑定（公开）
  └─ /*  → <Protected>
        ├─ /module       应用选择页（全屏，不进布局壳）
        └─ <LayoutShell>
              ├─ ...buildRoutes(menuTree)   菜单派生的动态路由
              ├─ ...buildDetailRoutes()     约定式详情页路由
              ├─ <PersonalLayout>           个人中心二级布局（5 个子页）
              ├─ /personal/notice           消息通知页
              ├─ /  → <Navigate to={home}>  应用首页重定向
              └─ *  → <NotFoundPage>        壳内 404
```

## 静态路由结构

公开路由定义在 `web-react/src/App.tsx`，受保护区内的静态路由定义在 `web-react/src/router/Protected.tsx` 的 `DynamicRoutes` 中：

```tsx
const routes = useMemo(
  () => [
    { path: '/module', element: <ModuleChooser /> },
    {
      element: <LayoutShell />,
      children: [
        ...buildRoutes(menuTree),
        ...buildDetailRoutes(),
        {
          element: lazyEl(PersonalLayout),
          children: [
            { path: '/personal', element: <Navigate to="/personal/profile" replace /> },
            { path: '/personal/profile', element: lazyEl(ProfilePage) },
            { path: '/personal/password', element: lazyEl(PasswordPage) },
            { path: '/personal/security', element: lazyEl(SecurityPage) },
            { path: '/personal/sessions', element: lazyEl(SessionsPage) },
            { path: '/personal/bindings', element: lazyEl(BindingsPage) },
          ],
        },
        { path: '/personal/notice', element: lazyEl(NoticePage) },
        { path: '/', element: <Navigate to={home} replace /> },
        { path: '*', element: lazyEl(NotFoundPage) },
      ],
    },
  ],
  [menuTree, home],
)
return useRoutes(routes)
```

几处关键约定：

- **根路径 `/` 动态重定向**：目标 `home` 由 `homePath()` 根据当前应用和 `menuTree` 实时计算。菜单尚未加载或应用没有配置任何菜单时回退到 `/module`，加载完成后自动跳转到当前应用首页。
- **404 留在布局壳内**：通配路由 `*` 挂在 `<LayoutShell>` 之下。用户输入错误地址时，顶栏、侧边栏和标签页仍然保留，方便直接切回正常页面。
- **静态段 `/module` 优先于通配 `*`**：React Router 按路由特异性匹配，精确路径 `/module` 始终优先于通配符 `*`，不会误落入布局壳的 404 页面。
- **个人中心不走菜单配置**：个人资料、修改密码、安全设置、登录会话、第三方绑定和消息通知这 6 个页面对所有已登录用户开放（后端使用 `[ActiveSession]` 校验），通过顶栏头像菜单和通知铃铛进入，不需要在菜单管理中配置和逐角色授权。

## 动态路由：从菜单树生成页面路由

`buildRoutes(menuTree)` 会把后端返回的菜单树拍平，只为类型为 `MenuType.Menu` 且带有 `path` 的节点生成路由。目录（`Catalog`）只负责侧边栏层级分组，按钮（`Button`）只用于权限控制，两者都不会生成路由。

路由构建拆为两层：

- **决策层（`web-react/src/router/menuRoutes.ts`）**：`menuToRouteDescriptors(tree, hasView)` 判断每个菜单节点应该生成普通页面（`view`）、内嵌页面（`iframe`）、缺失提示（`missing`）还是直接跳过（如外链）。决策逻辑不直接依赖文件系统或全局对象，便于单元测试。
- **渲染层（`web-react/src/router/buildRoutes.tsx`）**：`buildRoutes` 将描述符转换成 React Router 的 `RouteObject`，普通页面用 `React.lazy` 和 `Suspense` 按需加载，并缓存懒加载组件实例避免重复创建；`handle` 中保留路由名、标题和图标供布局壳读取。

### 组件路径映射规则

`buildRoutes.tsx` 使用 Vite 的 `import.meta.glob` 扫描 `src/views/**/*.tsx` 建立组件映射表。菜单的 `component` 字段只需填相对于 `src/views/` 的路径并去掉 `.tsx` 后缀，例如：

```text
菜单 component：system/user/index
对应本地文件：  web-react/src/views/system/user/index.tsx
```

`buildRoutes.tsx` 同时导出 `viewComponentPaths`，把扫描到的合法页面路径直接提供给「菜单管理」表单的组件路径下拉框，减少手写路径出错的概率。

如果菜单配置了不存在的 `component`，路由仍然会注册，但页面会渲染 `MissingRoute` 告警组件，并在控制台输出 `console.warn` 指出缺失的路径，比直接显示 404 更容易排查问题。

### 扫描排除清单

`import.meta.glob` 显式排除了几类不应作为菜单目标的文件：

```ts
const views = import.meta.glob<ViewModule>([
  '/src/views/**/*.tsx',
  '!/src/views/**/*.spec.tsx',
  '!/src/views/**/components/**',
  '!/src/views/login/**',
  '!/src/views/module/**',
  '!/src/views/oauth/**',
  '!/src/views/error/**',
  '!/src/views/embed/**',
  '!/src/views/personal/**',
  '!/src/views/_placeholder/**',
  '!/src/views/**/detail.tsx',
])
```

- 测试文件（`*.spec.tsx`）和页面内部子组件目录（`**/components/**`）不能作为独立菜单页。
- `login/`、`module/`、`oauth/`、`error/`、`embed/`、`personal/` 均已通过静态路由或专用入口引入；如果再被动态 `glob` 扫进异步分包，既会影响打包拆包，也会让管理员在菜单下拉里选到缺少上下文的内部页。
- `**/detail.tsx` 交由独立的详情路由机制处理。

新增静态路由页面时，记得同步把对应目录加入上述排除清单。

## 外链与内嵌 iframe 菜单

菜单类型只有 `Catalog`、`Menu`、`Button` 三种。外链跳转与内嵌 iframe 不需要新增菜单类型，而是通过 `isHttpUrl()` 判断 `path` 或 `component` 是否以 `http://` 或 `https://` 开头来区分：

| 使用场景 | 菜单配置方式 | 运行时行为 |
|---|---|---|
| 新标签页打开外部链接 | `path` 填完整 `http(s)://...` URL，`component` 留空 | `buildRoutes` 跳过不建内部路由；侧边栏照常展示菜单项，点击后调用 `window.open` 在新标签打开 |
| 在后台布局内嵌入外部页面 | `path` 填内部路由路径（如 `/docs/help`），`component` 填完整 `http(s)://...` URL | 自动生成一条内部路由，渲染通用 `IframeView` 组件并将 `component` 作为 `src` 传入 |

## 约定式详情页路由

如果某个业务需要独立 URL、支持刷新深链或同时在标签栏打开多条记录的详情页，可以在模块目录下直接新建 `detail.tsx`。`web-react/src/router/detailRoutes.tsx` 会自动扫描 `src/views/**/detail.tsx` 并注册为 `/<目录路径>/:id/detail`：

```text
文件路径：web-react/src/views/system/user/detail.tsx
自动路由：/system/user/:id/detail
```

详情页遵循以下规则：

- 路由参数名固定为 `id`，组件内通过 `useParams()` 读取；
- 无需在后台「菜单管理」里新增菜单记录，硬刷新和直接访问链接都能正常匹配；
- 标签页按完整 `pathname` 区分，因此可以同时打开多条不同 ID 的详情标签；
- 默认标签标题取 `common.detail`，拉到记录详情后可调用 `useTabsStore.getState().setTitle(pathname, record.name)` 更新为具体名称；
- 详情路由默认标记为 `noCache`，切换离开即卸载，再次访问重新拉取最新数据。

不需要独立地址的轻量详情，优先使用抽屉或弹窗即可；只有需要可分享链接或多记录并行查看时，再新增 `detail.tsx`。如果需要自定义参数名或同目录多个详情页，改用显式静态路由。

## 多标签页与页面缓存

后台内容区使用 `web-react/src/layouts/KeepAliveOutlet.tsx` 实现多标签页缓存。它通过 `Map<path, ReactNode>` 保存已打开且允许缓存的标签页元素：

- **切换保留状态**：非当前激活的缓存页使用 `display: none` 隐藏而不卸载，切走再切回时，表单草稿、筛选条件与组件内部状态都会保留。
- **滚动位置恢复**：隐藏时自动移除隐藏页内的输入焦点，并记录 `.shell-page` 容器的滚动位置；重新切回该标签时恢复原滚动位置。
- **不缓存页面**：标记为 `noCache` 的页面（如详情页）不进入缓存 `Map`，离开即卸载，再次打开重新挂载取数。
- **关闭标签释放内存**：关闭标签页后，对应路由的缓存节点、滚动位置和刷新版本号会被一并清理。
- **刷新当前标签**：点击标签栏刷新（`refreshTab`）时，`KeepAliveOutlet` 会递增该路径对应的版本号并删除缓存条目，通过变更容器 `key` 触发 React 彻底卸载并重新挂载组件。
- **感知激活状态**：如果缓存页里有定时器、轮询或自定义动画，希望切到其他标签时暂停，可以使用 `useCachedPageActive()` 读取当前页面是否处于激活状态。

::: tip 页面标题与进度条说明
路由跳转时不启用顶部进度条；浏览器标签页的 `document.title` 仅在应用启动读取站点配置以及系统配置保存标题时更新，不随每次路由切换变化。
:::

## 常见问题排查

- **菜单点开后显示「缺少视图组件」**：核对菜单的 `component` 是否与 `src/views/` 下的相对路径（不含 `.tsx`）一致，并检查该文件是否位于 `components/` 等被排除目录中。
- **直接刷新动态页面变成 404**：检查菜单是否已授予当前角色，且 `enterInitial()` 成功加载了该应用的菜单树；路由守卫与门户恢复流程见[多应用门户与路由守卫](/zh/frontend-react/portal-guards)。
- **外链点击没反应或打成内部页面**：确认外链把完整 URL 填在 `path` 且 `component` 留空；内嵌 iframe 则把内部路径填在 `path`、完整 URL 填在 `component`。
