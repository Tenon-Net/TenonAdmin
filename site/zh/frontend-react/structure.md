# 项目结构与启动

`web-react/` 是基于 React 19、TypeScript、Ant Design 6、Zustand 和 React Router 7 构建的独立管理后台前端项目，使用 Vite 作为开发服务器与构建工具。了解它的目录职责、启动初始化顺序和开发代理配置，能帮你在接手业务开发时快速找到对应文件。

## 快速启动

先确认后端服务已在 `http://localhost:5100` 运行（例如 `dotnet run --project backend/samples/MinimalHost`），再在仓库根目录启动前端：

```bash
npm --prefix web-react install
npm --prefix web-react run dev
```

开发服务器默认监听 `http://localhost:5174`。打开浏览器登录后台后，可以在界面上直接对照各模块源码的位置：顶部栏、侧边栏和标签页在 `layouts/`，业务页面在 `views/`，接口封装在 `api/`，登录状态与界面偏好在 `stores/`，路由与守卫在 `router/`。

[![React 管理后台界面](/screenshots/react-admin.png)](/screenshots/react-admin.png)

## 目录结构

以下路径均相对于 `web-react/src/`：

| 目录 | 职责 |
|---|---|
| `api/` | `client.ts`（`openapi-fetch` 客户端与认证、刷新、再认证中间件）、`index.ts`（按领域分组的接口函数）、`schema.d.ts`（OpenAPI 自动生成的类型） |
| `assets/` | `svg/`（本地自定义 SVG 图标）与 `icons.generated.json`（构建前自动生成的常用图标离线子集） |
| `components/` | 业务高频复用组件，例如 `DataTable`、`TreeTable`、`FormContainer`、`Can`、`StatusSwitch`、`DictSelect` 等 |
| `composables/` | 不依赖组件生命周期的模块级逻辑，包括门户初始化、应用切换和 SignalR 实时通知订阅 |
| `hooks/` | 依赖 React 组件上下文的自定义 Hook，例如 `useConfirm`、`useBatchDelete` |
| `layouts/` | 后台主布局壳（顶栏、侧边栏、多标签栏、页面缓存容器、设置抽屉、菜单搜索和通知铃铛）以及个人中心二级布局 |
| `lib/` | 全局第三方能力初始化，包括离线图标注册（`icons.ts`）、Markdown 安全过滤（`markdown.ts`）和 ECharts 按需注册（`echarts.ts`） |
| `locales/` | `i18next` 实例与中英文词典，业务项目自定义的文案放在 `locales/ext/` 下自动合并 |
| `motion/` | 动效运行时控制与页面入场动效工具 |
| `router/` | `buildRoutes.tsx`（菜单树转路由）、`menuRoutes.ts`（菜单路由规则）、`detailRoutes.tsx`（详情页约定路由）、`Protected.tsx`（受保护区守卫）和 `MissingRoute.tsx` |
| `stores/` | Zustand 状态库（`app`、`auth`、`user`、`dict`、`site`、`tabs`），按需持久化到 `localStorage` |
| `styles/` | 全局样式：`tokens.css`（设计令牌）、`motion.css`（动效变量）、`chrome.css`（布局与基础重置）和 `code.css`（代码块高亮配色） |
| `theme/` | CSS 变量到 Ant Design 主题的桥接：`antd-theme.ts`、`useAntdTheme.ts`、`accents.ts`、`mix.ts` 与全站灰阶 `useDocumentGrayscale.ts` |
| `types/` | 面向页面和业务层的手写领域类型（`menu.ts`、`api.ts`） |
| `utils/` | 通用工具函数：错误翻译（`error.ts`）、分片上传（`chunkUpload.ts`）、树构建（`tree.ts`）、URL 判断（`url.ts`）等 |
| `views/` | 按业务模块划分的页面组件 |

`src/` 根目录下的 `main.tsx` 和 `App.tsx` 分担两类初始化职责：`main.tsx` 负责全局样式与单例初始化，`App.tsx` 负责 React Provider 树与顶层路由。

## 启动与装配顺序

### 入口文件 `main.tsx`

`web-react/src/main.tsx` 在挂载 React 应用前依次完成样式加载、多语言实例初始化、离线图标注册和 Markdown XSS 过滤配置：

```tsx
import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import '@/styles/tokens.css'
import '@/styles/motion.css'
import '@/styles/chrome.css'
import '@/styles/code.css'
import '@/locales'
import { setupIcons } from '@/lib/icons'
import { setupMarkdown } from '@/lib/markdown'
import App from './App'

setupIcons()
setupMarkdown()

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App />
  </StrictMode>,
)
```

样式导入必须排在 `import App` 之前。ES 模块按书写顺序执行，主题桥接逻辑会通过 `getComputedStyle` 读取 `tokens.css` 里定义的 CSS 变量；如果样式排在后面，模块求值阶段可能读到空值，导致 Ant Design 回退到默认配色。

### 根组件 `App.tsx`

`web-react/src/App.tsx` 组装全局配置、Ant Design 上下文、顶层路由和敏感操作再认证弹窗：

```tsx
export default function App() {
  const dark = useAppStore(isDark)
  const accent = useAppStore((s) => s.accent)
  const density = useAppStore((s) => s.density)
  const locale = useAppStore((s) => s.locale)
  const motionMode = useAppStore(effectiveMotionMode)

  useMotionRuntime()
  const themeConfig = useAntdTheme({ dark, accent, density, motionMode })
  useDocumentGrayscale()

  useEffect(() => {
    void useSiteStore.getState().load().then(() => {
      const { title } = useSiteStore.getState().site
      if (title) document.title = title
    })
  }, [])

  return (
    <ConfigProvider theme={themeConfig} locale={locale === 'en-US' ? antdEnUS : antdZhCN}>
      <AntdApp>
        <BrowserRouter>
          <Suspense fallback={routeFallback}>
            <Routes>
              <Route path="/login" element={<LoginPage />} />
              <Route path="/oauth/callback" element={<CallbackPage />} />
              <Route path="/mfa/bind" element={<MfaBindPage />} />
              <Route path="/*" element={<Protected />} />
            </Routes>
          </Suspense>
        </BrowserRouter>
        <ReauthModal />
      </AntdApp>
    </ConfigProvider>
  )
}
```

几处关键设计：

- **按字段订阅 Zustand 状态**：`App` 分别订阅 `dark`、`accent`、`density`、`locale`、`motionMode`，而不是订阅整个 `app` store，避免侧边栏折叠等无关状态变动引发整棵 `ConfigProvider` 重建。
- **双语言同步切换**：`ConfigProvider` 接收的 `locale` 控制 Ant Design 内置组件（分页、空状态、日期选择器等）的语言，与 `react-i18next` 一起从 `app.locale` 派生，保证界面不会出现中英文混杂。
- **`<AntdApp>` 位于 `<ConfigProvider>` 内部**：它提供 `App.useApp()` 所需的 `message`、`modal` 和 `notification` 上下文，`useConfirm` 等 Hook 与 `<ReauthModal />` 都依赖这层上下文。
- **顶层公开路由只有三条**：`/login`（登录页）、`/oauth/callback`（第三方登录回调）和 `/mfa/bind`（多因素认证绑定）。其他所有路径都交给 `/*` 下的 `<Protected />` 统一处理登录守卫、动态菜单与布局壳。
- **站点标题同步**：挂载时调用一次 `useSiteStore.getState().load()` 拉取匿名站点配置，拿到 `title` 后写入 `document.title`。

## 开发代理与环境变量

`web-react/vite.config.ts` 配置了开发期与预览期代理，让浏览器只需要访问 `http://localhost:5174`：

```ts
const apiTarget = process.env.TENON_API_TARGET ?? 'http://localhost:5100'

export default defineConfig({
  server: {
    port: 5174,
    strictPort: true,
    proxy: {
      '/api': { target: apiTarget, changeOrigin: true },
      '/openapi': { target: apiTarget, changeOrigin: true },
      '/hub': { target: apiTarget, changeOrigin: true, ws: true },
    },
  },
  preview: {
    port: 5174,
    strictPort: true,
    proxy: {
      '/api': { target: apiTarget, changeOrigin: true },
      '/openapi': { target: apiTarget, changeOrigin: true },
      '/hub': { target: apiTarget, changeOrigin: true, ws: true },
    },
  },
})
```

- **端口固定为 `5174`**：启用了 `strictPort: true`，端口被占用时会直接报错而不是静默切换端口，避免联调脚本或浏览器书签连错服务。
- **通过 `TENON_API_TARGET` 切换后端**：默认指向 `http://localhost:5100`。需要对接其他地址或端口的后端时，在启动前设置环境变量 `TENON_API_TARGET` 即可。
- **实时通知代理**：`/hub` 开启了 `ws: true`，用于转发 SignalR 的 WebSocket 连接。
- **同源访问**：后端默认拒绝跨域请求，本地开发借助 Vite 代理实现同源访问；生产部署的同源反代与跨域方案见[部署指南](/zh/guide/deployment/)。
- **路径别名与版本号**：`resolve.alias` 将 `@` 指向 `./src`；构建期会读取 `package.json` 的 `version` 注入 `__APP_VERSION__` 常量，显示在登录页页脚。

## 常用脚本命令

以下命令在 `web-react/` 目录下执行（在仓库根目录执行时加 `--prefix web-react`）：

| 命令 | 说明 |
|---|---|
| `npm run dev` | 启动开发服务器（`:5174`），`predev` 会自动先运行 `gen:icons` |
| `npm run build` | 执行类型检查并构建生产产物到 `dist/`，`prebuild` 会自动先运行 `gen:icons` |
| `npm run preview` | 本地预览 `dist/` 构建产物（`:5174`，含同款代理配置） |
| `npm run test` | 运行 Vitest 单元测试 |
| `npm run test:watch` | 监听模式运行 Vitest 单元测试 |
| `npm run test:e2e` | 运行 Playwright 端到端测试 |
| `npm run lint` | 使用 `oxlint` 执行静态代码检查 |
| `npm run lint:fix` | 使用 `oxlint --fix` 自动修复可修复的问题 |
| `npm run typecheck` | 执行 `tsc --noEmit` 类型检查 |
| `npm run gen:api` | 运行 `scripts/gen-api.mjs`，从后端 `/openapi/v1.json` 生成 `src/api/schema.d.ts` |
| `npm run gen:icons` | 运行 `scripts/generate-icon-subset.mjs`，扫描源码生成离线图标子集 `src/assets/icons.generated.json` |

::: tip 图标子集自动生成
`predev` 和 `prebuild` 已经自动串联了 `gen:icons`，日常开发和打包不需要手动执行。只有当你手动往 `scripts/icon-manifest.json` 补充后端菜单图标并想立即验证生成结果时，才需要单独运行 `npm run gen:icons`。
:::

::: warning `gen:api` 依赖运行中的后端
`npm run gen:api` 会直接请求 `${TENON_API_TARGET}/openapi/v1.json`（默认 `http://localhost:5100/openapi/v1.json`），执行前请确保后端已启动。生成的 `src/api/schema.d.ts` 禁止手动修改。
:::

## 启动自检清单

首次跑起项目后，确认以下现象全部正常即可开始业务开发：

- 浏览器打开 `http://localhost:5174` 能进入登录页并成功登录；
- 浏览器网络面板中接口请求发往 `:5174/api/...`，实时通知连接发往 `:5174/hub`；
- 切换语言、暗色主题或界面密度后刷新页面，设置保持不变；
- 浏览器控制台无报错。

接下来可以继续查看[路由与动态菜单](/zh/frontend-react/routing)或[HTTP 请求层](/zh/frontend-react/request)。
