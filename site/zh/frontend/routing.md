# 路由与动态菜单

TenonAdmin 的业务页面不需要逐个手写路由表。前端路由由两部分组成：构建时写死的**静态路由**，以及登录后根据当前应用菜单树在运行时注册的**动态路由**。不同用户、不同角色、不同应用看到的可访问路由都由各自的菜单树动态生成。

关于多应用选择和每次导航的守卫拦截逻辑，请参见 [多应用门户与路由守卫](/zh/frontend/portal-guards)。

```text
staticRoutes (router/routes.ts)            buildRoutesForModule (useAuthMenu.ts)
  ├─ /login                                  拉取 personalApi.menu(moduleId)
  ├─ /oauth/callback                         拍平菜单树
  ├─ /mfa/bind                               遍历每个 Menu 类型节点：
  ├─ /module (应用选择器)                       component 字符串 → /src/views/**/*.vue
  ├─ /initialization-error (初始化失败重试页)    router.addRoute('layout', { name: 'menu-{id}', ... })
  └─ / → layout (layouts/default.vue)        并调用 registerDetailRoutes() 注册 detail.vue
        ├─ /personal (PersonalLayout)
        │    ├─ profile / password / security
        │    └─ sessions / bindings
        ├─ /personal/notice
        └─ /:pathMatch(.*)* (404)

构建期固定不变                               登录、切换应用、刷新页面时重新构建
```

## 静态路由

`web/src/router/routes.ts` 定义登录认证、应用选择、初始化重试页、个人中心和 404 兜底等与具体业务模块无关的页面：

```ts
export const staticRoutes: RouteRecordRaw[] = [
  { path: '/login', name: 'login', component: () => import('@/views/login/index.vue'), meta: { public: true } },
  { path: '/oauth/callback', name: 'oauth-callback', component: () => import('@/views/oauth/callback.vue'), meta: { public: true } },
  { path: '/mfa/bind', name: 'mfa-bind', component: () => import('@/views/mfa/index.vue'), meta: { public: true } },
  { path: '/module', name: 'module', component: () => import('@/views/module/index.vue'), meta: { title: 'module.choose' } },
  { path: '/initialization-error', name: 'initialization-error', component: () => import('./InitializationError.vue') },
  {
    path: '/',
    name: 'layout',
    component: () => import('@/layouts/default.vue'),
    children: [
      {
        path: '/personal',
        name: 'personal',
        component: () => import('@/layouts/PersonalLayout.vue'),
        redirect: '/personal/profile',
        children: [/* profile, password, security, sessions, bindings */],
      },
      { path: '/personal/notice', name: 'personal-notice', component: namedPage('personal-notice', () => import('@/views/personal/notice.vue')) },
      { path: '/:pathMatch(.*)*', name: 'not-found', component: namedPage('not-found', () => import('@/views/error/404.vue')), meta: { public: true } },
    ],
  },
]
```

这里有四处关键设计：

- **根路径 `/` 不设静态 `redirect`**：`redirect` 在路由匹配阶段就会执行，早于全局前置守卫。此时菜单树尚未加载，无法知道当前应用的首页在哪里，因此 `/` 的落点统一交由 `beforeEach` 守卫跳转到 `auth.homePath`。
- **`/initialization-error` 独立于菜单树**：当刷新页面或深链进入时，如果拉取模块或权限接口遇到网络错误或 5xx，前端会保留已登录会话并展示这个静态重试页，避免把临时故障当成登出。
- **404 挂在 `layout` 下而非顶层**：输错地址时依然保留侧边栏、标签栏和退出入口，不会跳出一个光秃秃的空白页。同时 `afterEach` 会跳过 `not-found`，不在标签栏留下记录。
- **个人中心与 `/personal/notice` 走静态路由**：个人资料、改密、安全设置、在线会话、账号绑定和我的通知都属于每个已登录用户的通用能力，后端通过有效会话鉴权，不需要作为菜单项重复给每个角色授权。

## 动态路由：从菜单树到页面组件

`layout` 下的所有业务页都由 `web/src/composables/useAuthMenu.ts` 中的 `buildRoutesForModule(moduleId)` 负责构建：

```ts
const views = import.meta.glob([
  '/src/views/**/*.vue',
  '!/src/views/**/components/**',
]) as Record<string, () => Promise<Component>>
const viewKeys = new Set(Object.keys(views))

export async function buildRoutesForModule(moduleId: ApiId): Promise<void> {
  const auth = useAuthStore()
  const tree = await personalApi.menu(moduleId)
  auth.menuTree = tree
  auth.currentModuleId = moduleId

  resetRouter()
  for (const node of flatten(tree)) {
    const route = describeMenuRoute(node, viewKeys)
    if (!route) continue

    if (router.hasRoute(route.name)) router.removeRoute(route.name)
    if (route.kind === 'iframe') {
      router.addRoute('layout', {
        path: route.path,
        name: route.name,
        component: namedPage(route.name, () => import('@/views/embed/iframe.vue')),
        meta: { title: route.title, icon: route.icon, keepAlive: true, iframeSrc: route.iframeSrc },
      })
      registerDynamic(route.name)
      continue
    }

    if (route.kind === 'missing') {
      console.warn('[menu] 缺少视图组件:', route.component)
      router.addRoute('layout', {
        path: route.path,
        name: route.name,
        component: namedPage(route.name, () => import('@/views/error/MissingRoute.vue')),
        meta: { title: route.title, icon: route.icon, keepAlive: true, missingComponent: route.component },
      })
      registerDynamic(route.name)
      continue
    }

    router.addRoute('layout', {
      path: route.path,
      name: route.name,
      component: namedPage(route.name, views[route.viewKey]),
      meta: { title: route.title, icon: route.icon, keepAlive: true },
    })
    registerDynamic(route.name)
  }
  registerDetailRoutes()
  auth.routesReady = true
}
```

整条映射规则非常明确：

1. **扫描页面组件**：构建期通过 `import.meta.glob` 扫描 `/src/views/**/*.vue`，并自动排除各业务目录下的 `components/**` 子组件目录。
2. **解析菜单节点**：`describeMenuRoute()`（位于 `composables/authMenuRoute.ts`）只处理 `MenuType.Menu` 类型的节点，目录（`Catalog`）和按钮（`Button`）不注册路由。菜单的 `component` 字段约定为相对于 `src/views/` 的路径且不含 `.vue` 后缀，例如 `system/user/index` 对应 `/src/views/system/user/index.vue`。
3. **组件缺失容错**：如果菜单里填写的 `component` 在 `views` 映射表中找不到对应文件，系统不会静默丢弃该菜单，也不会跳到无上下文的 404，而是保留原路由路径、在控制台打印警告，并渲染诊断页 `views/error/MissingRoute.vue` 直接提示缺失的组件路径。另外，`useAuthMenu.ts` 导出的 `viewComponentPaths` 直接提供给菜单管理表单的「组件路径」下拉框，减少手填拼写错误。
4. **登记与清理**：每条动态路由统一命名为 `menu-{id}`，注册后经 `registerDynamic()` 登记。切换应用或退出登录时，调用 `resetRouter()` 按登记列表精确卸载旧路由，不影响静态路由。

## 外链与内嵌页配置

`MenuType` 只有目录（`Catalog`）、菜单（`Menu`）和按钮（`Button`）三种，外链和内嵌 iframe 不需要新增菜单类型，而是复用现有的「路由路径（`Path`）」与「组件路径（`Component`）」两个字段，由 `isHttpUrl()` 判断是否以 `http://` 或 `https://` 开头：

| 预期效果 | 菜单配置方式 | 运行时处理 |
| --- | --- | --- |
| 新窗口打开外链 | `Path` 填写完整 URL，`Component` 留空 | `describeMenuRoute()` 跳过，不注册前端路由；点击菜单时由侧边栏或全局搜索调用 `window.open` 打开 |
| 应用内 iframe 嵌入 | `Path` 填写站内路径，`Component` 填写完整 URL | 注册通用组件 `views/embed/iframe.vue`，将 URL 存入 `route.meta.iframeSrc` |

`views/embed/iframe.vue` 在 `setup` 中仅读取一次 `useRoute().meta.iframeSrc` 保存为常量，而不与当前全局路由做响应式绑定。因为内嵌页面会进入 `keep-alive` 缓存，如果 `src` 跟随全局路由响应式变化，切换到其他标签页时已缓存的 iframe 会把 `src` 错算为 `undefined` 或另一个内嵌页的地址，导致页面空白或后台重载。

## 详情页的约定路由

除了菜单树驱动的列表页，系统还支持一种免配置详情页约定，实现在 `web/src/router/detailRoutes.ts` 的 `registerDetailRoutes()` 中。

只要在 `web/src/views/` 下的任意业务目录放置一个 `detail.vue`，例如 `src/views/system/user/detail.vue`，构建动态路由时就会自动注册为：

- 路径：`/system/user/:id/detail`
- 路由名：`detail-system-user`
- 元信息：`meta: { title: 'common.detail', noCache: true }`

因为 `registerDetailRoutes()` 在 `buildRoutesForModule()` 末尾随菜单路由一并注册，所以登录、切换应用或按 F5 刷新详情页深链时，详情路由都会同步恢复，不会出现列表页能打开但刷新详情页变成 404 的问题。

使用详情页约定时有两点注意：

- 详情页默认不缓存（`meta.noCache: true`），每次进入都会重新加载最新记录。初始标签标题显示通用的「详情」，数据加载后可调用 `useTabTitle()` 更新为具体记录名称（例如用户名或工单号）。注意只在独立详情标签页中调用 `useTabTitle()`，不要在列表页内嵌展开详情时调用，以免改写列表页的标签标题。
- 该约定固定使用 `:id` 作为路径参数。如果某个页面需要多个路径参数或自定义参数名，改为在 `router/routes.ts` 中显式声明静态路由即可。

## 页面缓存与具名包装

多标签页缓存定义在 `web/src/layouts/default.vue` 中：

```vue
<keep-alive :include="tabs.cachedNames" :exclude="tabs.excludeName">
  <component :is="Component" v-if="rvShow" :key="activeKey" />
</keep-alive>
```

`<keep-alive>` 的 `:include` 按组件实例的 `name` 匹配，而 Vue 对 `<script setup>` 组件默认按文件名推导 `name`。项目里有大量同名的 `index.vue`，不仅彼此冲突，也无法匹配路由名 `menu-{id}`。`web/src/router/namedPage.ts` 通过包装函数统一解决了这个问题：

```ts
export function namedPage(name: string, loader: AsyncComponentLoader) {
  const hit = cache.get(name)
  if (hit?.loader === loader) return hit.comp

  const inner = defineAsyncComponent({ loader, loadingComponent: LOADING, delay: 0 })
  const comp = defineComponent({ name, render: () => h('div', { class: 'page-view' }, h(inner)) })
  cache.set(name, { loader, comp })
  return comp
}
```

`namedPage` 同时完成了三件事：

1. **统一组件名与路由名**：外层包装组件的 `name` 严格等于路由名，使 `tabs.cachedNames`（标签页路由名集合）能够准确命中 `<keep-alive>`。
2. **跨菜单重建保住缓存**：包装组件按路由名缓存在 `Map` 中，仅在底层 `loader` 引用变化时才重新创建。`import.meta.glob` 为同一文件始终返回稳定的 `loader` 函数，因此修改无关菜单并重新执行 `buildRoutesForModule()` 后，未变更页面的组件引用不变，已打开的标签页不会被强行重新挂载。
3. **保障单元素根过渡**：外层统一套入 `<div class="page-view">`，并为异步组件配置立即渲染的占位元素（`delay: 0`）。这样即便业务页面模板本身包含多个根元素（例如主体加多个并列弹窗），也能安全配合 `<transition mode="out-in">` 完成切换动画。

配合 `stores/tabs.ts`，标签缓存还有两层保护：

- `cachedNames` getter 会排除 `noCache` 标签，并过滤掉 `router.hasRoute(name)` 为 `false` 的旧路由名，避免菜单重建瞬间出现无效缓存项。
- 点击刷新当前标签时，`refreshTab(name)` 会将目标路由名写入 `excludeName` 并递增 `reloadKey`，布局组件监听到变化后通过 `v-if` 短暂卸载再重新挂载视图，实现真正绕开缓存的刷新。

::: tip 导航进度条与浏览器标题
每次导航的开始、结束和异常会自动驱动 `lib/loadingBar`，为懒加载页面和刷新重建路由提供进度提示。浏览器标签标题 `document.title` 不会随路由切换变化，仅在应用挂载和站点配置更新时设置。
:::

## 常见问题排查

- **点击菜单显示「缺少视图组件」**：核对菜单的「组件路径」是否去掉了 `src/views/` 前缀和 `.vue` 后缀，且该文件不在 `components/` 子目录下。
- **刷新页面后落到 404**：确认当前用户所属角色对该菜单有访问权限，且该菜单属于当前选中的应用；如果接口加载失败，前端应停留在 `/initialization-error` 而非 404。
- **切换标签后筛选条件丢失**：确认目标路由不是标有 `meta.noCache: true` 的详情页，且没有在菜单中重复使用相同的路径。

想从零新建业务页面并完整配置菜单与权限，请参考 [新增 Vue 业务页面](/zh/guide/frontend-page)。
