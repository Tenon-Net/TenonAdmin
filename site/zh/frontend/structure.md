# 项目结构与启动

Vue 前端模板位于仓库的 `web/` 目录，基于 Vue 3、Vite、Pinia、Vue Router 和 Naive UI 构建。掌握这里的目录分工、启动装配顺序以及开发代理配置后，就能快速定位页面、状态、请求层和全局样式所在位置。

如果想了解数据权限、服务可替换性等系统级设计，请查看 [核心概念](/zh/guide/concepts) 与 [后端架构](/zh/backend/architecture)；编写业务页面时的编码约定见 [前端规范](/zh/standard/frontend)；想直接动手跑通第一个页面，可以先看 [Vue 单页快速上手](/zh/frontend/getting-started) 或完整教程 [新增 Vue 业务页面](/zh/guide/frontend-page)。

## 启动与常用命令

开发前先启动后端服务，再启动 Vue 开发服务器：

```bash
dotnet run --project backend/samples/MinimalHost
npm --prefix web install
npm --prefix web run dev
```

默认访问地址为 `http://localhost:5175`（如端口配置有调整，以终端输出为准）。登录后的界面与源码目录一一对应：外层顶栏与侧边栏位于 `layouts/`，中间业务视图位于 `views/`，接口调用经过 `api/`，刷新后的会话和菜单恢复则由 `stores/` 与 `router/` 协同完成。

[![Vue 界面与源码目录的对应关系](/screenshots/vue-admin.png)](/screenshots/vue-admin.png)

以下是 `web/` 目录下常用的 npm 脚本（在仓库根目录执行时加上 `--prefix web`）：

| 脚本 | 实际命令 | 说明 |
| --- | --- | --- |
| `npm run dev` | `vite` | 启动开发服务器，默认端口 `5175`，启动前自动执行 `gen:icons` |
| `npm run build` | `vue-tsc --noEmit && vite build` | 类型检查并构建生产产物，构建前自动执行 `gen:icons` |
| `npm run preview` | `vite preview` | 预览生产构建产物，默认端口 `5175`，内置同样的本地代理 |
| `npm run lint` | `oxlint` | 执行静态代码检查 |
| `npm run lint:fix` | `oxlint --fix` | 自动修复可修复的代码检查问题 |
| `npm run typecheck` | `vue-tsc --noEmit` | 仅执行 TypeScript 与 Vue 模板类型检查 |
| `npm run test` | `vitest run` | 运行单元测试 |
| `npm run test:e2e` | `playwright test` | 运行端到端测试 |
| `npm run gen:api` | `node scripts/gen-api.mjs` | 从运行中的后端拉取 `/openapi/v1.json`，生成 `src/api/schema.d.ts` |
| `npm run gen:icons` | `node scripts/generate-icon-subset.mjs` | 重新生成本地离线图标子集 |

::: warning 运行 `gen:api` 前需先启动后端
`gen:api` 由 Node 进程直接向运行中的后端请求 `${TENON_API_TARGET}/openapi/v1.json`（默认 `http://localhost:5100`），因此后端必须先启动。生成的 `src/api/schema.d.ts` 会在每次生成时被完整覆盖，请勿手工编辑。
:::

仓库根目录还提供了 Windows 下的批处理脚本，方便一键启停本地开发环境：

| 脚本 | 作用 |
| --- | --- |
| `dev.bat` | 在独立窗口中同时启动后端（`:5100`）、Vue 模板（`:5175`）和 React 模板（`:5174`） |
| `stop.bat` | 停止监听在 `5100`、`5173`、`5174` 端口的进程；Vue 模板使用的 `5175` 端口若仍在运行，请在其终端窗口中手动停止 |

## 目录结构

以下路径均相对于 `web/src/`：

| 目录 | 职责 |
| --- | --- |
| `api/` | `client.ts`（类型化客户端与认证、刷新、二次认证中间件）、`index.ts`（按领域分组的 API 函数）以及自动生成的 `schema.d.ts` |
| `assets/` | 静态资源文件（如本地 SVG 等） |
| `components/` | 公共复用组件（如 ProTable 封装、表单容器、字典选择器等，详见 `web/COMPONENTS.md`） |
| `composables/` | 可复用的组合式函数（如菜单路由构建、多应用切换、主题与站点配置等） |
| `directives/` | 自定义指令，`auth.ts` 提供按权限码控制元素显隐的 `v-auth` 指令 |
| `layouts/` | 全局布局外壳，包含顶栏、侧边栏、多标签栏和设置抽屉 |
| `lib/` | 全局初始化辅助模块，负责离线图标注册、加载进度条桥接与 Markdown XSS 过滤 |
| `locales/` | 中英文语言包与 `vue-i18n` 实例配置 |
| `router/` | 静态路由表（`routes.ts`）、路由守卫与动态路由管理（`index.ts`）、详情页约定路由与初始化错误页 |
| `stores/` | Pinia 状态仓库（`app`、`user`、`auth`、`tabs` 等） |
| `styles/` | 设计变量（`tokens.css`）、动效样式（`motion.css`）和全局基础样式（`index.css`） |
| `theme/` | Naive UI 主题配置、强调色预设和颜色混合工具 |
| `types/` | 手写领域类型（如 `menu.ts`、`api.ts` 中的 `ApiId` 与 DTO 别名） |
| `utils/` | 通用工具函数（如错误翻译 `error.ts`、大文件分片上传、树形数据转换、ID 解析等） |
| `views/` | 业务页面组件，按功能模块划分子目录 |

`web/src/` 顶层的 `main.ts` 和 `App.vue` 负责把以上各部分装配成完整应用。

## 启动与装配顺序

`web/src/main.ts` 先引入三份样式表（`styles/tokens.css`、`styles/motion.css`、`styles/index.css`），再按固定顺序初始化插件并挂载根组件：

```ts
const pinia = createPinia()
pinia.use(piniaPluginPersistedstate)

const app = createApp(App)
app.use(pinia) // 必须在 router 之前注册：路由守卫会读取 store
app.use(router)
app.use(i18n)
app.directive('auth', vAuth)

app.provide(PRO_TABLE_DEFAULTS, createProTableDefaults({ labels: computed(...) }))
setupIcons()
setupMarkdown()
app.mount('#app')
```

每一步的作用与顺序要求如下：

1. **安装 Pinia 与持久化插件**：必须排在 `router` 之前，因为路由守卫在首次导航就会读取 `user` 和 `auth` store。
2. **安装 Router 与 i18n**：启用路由导航和国际化能力。
3. **注册全局指令 `v-auth`**：让所有业务页面可以直接通过权限码控制按钮显隐。
4. **注入 ProTable 默认文案**：通过 `PRO_TABLE_DEFAULTS` 提供基于 `computed` 的多语言标签（搜索、重置、刷新、密度、列设置等）。切换语言时会自动重新计算，各列表页无需重复传入 `:labels`。
5. **执行 `setupIcons()`**：同步注册常用离线图标与本地 SVG，其余图标集按需离线加载，不会在运行时请求外部 CDN。
6. **执行 `setupMarkdown()`**：在首次渲染通知富文本之前接入 XSS 过滤，并禁用不必要的在线扩展加载。
7. **挂载到 `#app`**：渲染根组件 `App.vue`。

根组件 `web/src/App.vue` 承接全局 UI 容器和运行期同步：

- 最外层是 `n-config-provider`，绑定 `useTheme()` 计算出的主题与覆写变量，并根据 `app.locale` 切换 Naive UI 的中文或英文语言包与日期语言包。
- 内部依次嵌套 `n-loading-bar-provider`（内含 `<LoadingBarBridge />`，供路由守卫控制顶部进度条）、`n-message-provider` 和 `n-dialog-provider`。
- 在对话框容器内渲染 `<router-view />` 和全局的 `<ReauthModal />`（敏感操作返回 403 + 业务码 `40024` 时由请求中间件唤起）。
- 组件挂载时通过 `useSite().loadSite()` 拉取匿名站点品牌信息，若配置了 `site.title` 则同步更新 `document.title`。
- 监听 `app.locale`（带 `immediate: true`），将其同步到 `i18n.global.locale.value`，保证全局语言切换即时生效。

## 开发代理与环境变量

`web/vite.config.ts` 配置了本地开发与预览服务器的代理转发：

```ts
const apiTarget = process.env.TENON_API_TARGET ?? 'http://localhost:5100'

export default defineConfig({
  server: {
    host: true,
    port: 5175,
    strictPort: true,
    proxy: {
      '/api': { target: apiTarget, changeOrigin: true },
      '/openapi': { target: apiTarget, changeOrigin: true },
      '/hub': { target: apiTarget, changeOrigin: true, ws: true },
    },
  },
  preview: {
    port: 5175,
    strictPort: true,
    proxy: {
      '/api': { target: apiTarget, changeOrigin: true },
      '/openapi': { target: apiTarget, changeOrigin: true },
      '/hub': { target: apiTarget, changeOrigin: true, ws: true },
    },
  },
})
```

这里有四点需要注意：

- **固定端口不漂移**：`server` 和 `preview` 都开启了 `strictPort: true`。如果 `5175` 已被占用会直接报错退出，避免静默切到其他端口导致和 React 模板（`:5174`）混淆。
- **三条代理路径**：浏览器访问 `/api`（业务接口）、`/openapi`（接口文档）和 `/hub`（SignalR 实时通知 WebSocket，开启 `ws: true`）时均由 Vite 同源转发到后端，满足后端默认拒绝跨域的策略。
- **切换后端目标地址**：通过 `TENON_API_TARGET` 可以同时改变 Vite 代理目标和 `npm run gen:api` 的拉取地址，默认值均为 `http://localhost:5100`。
- **构建期版本号**：`vite.config.ts` 在构建时读取 `package.json` 的 `version` 字段并注入全局常量 `__APP_VERSION__`，展示在登录页页脚，打包后即固定，不依赖后端接口。

::: tip 本地联调内部组件包
如果你同时在本地修改 `tenon-naive-iconify-picker` 或 `tenon-naive-pro-table`，可在启动 `npm run dev` 前设置 `NIP_LOCAL=1` 或 `NPT_LOCAL=1`，Vite 会将对应包名映射到兄弟目录源码以支持热更新。常规业务开发无需设置。
:::

## 启动正常的基本判断

确认本地环境正常运转可以检查三件事：登录后进入任意菜单页面，网络面板里的 `/api/...` 请求均发往当前前端同源地址并正常返回数据；切换主题或语言后刷新页面，用户偏好依然保留；通知推送所需的 `/hub` 连接不报跨域错误。

了解目录和启动流程后，可以继续阅读 [路由与动态菜单](/zh/frontend/routing) 和 [HTTP 请求层](/zh/frontend/request)。
