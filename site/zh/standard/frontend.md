# 前端开发规范（Vue / React）

TenonAdmin 提供 `web/`（Vue 3 + Naive UI）和 `web-react/`（React 19 + Ant Design 6）两套独立维护的前端模板。两套模板共用同一套后端 OpenAPI 契约，但彼此不共享源码。开发新业务页面前，先掌握通用的接口、多语言和权限约定，再按所用模板遵循对应规范。模板选型说明见[选择前端模板](/zh/guide/frontend-templates)。

## 通用前端规范（Vue / React 共用）

以下约定在两套模板中完全一致：

### 接口类型由 OpenAPI 生成，禁止手改 `schema.d.ts`

::: warning 不要手动编辑 `src/api/schema.d.ts`
`src/api/schema.d.ts` 是由后端 OpenAPI 文档自动生成的产物，手改内容会在下次生成时被覆盖。后端接口或 DTO 变化后，先启动后端服务，再在对应前端目录执行 `npm run gen:api`（拉取 `/openapi/v1.json` 重新生成）。关于生产环境默认关闭 OpenAPI 端点的说明见[常见问题](/zh/faq)。
:::

### 业务 API 与领域类型独立建文件

- **不要往内置文件追加业务代码**：框架内置接口集中在 `src/api/index.ts`（如 `authApi`、`userApi`、`moduleApi`、`menuApi`），内置领域类型在 `src/types/api.ts`。业务模块请新建 `src/api/<域>.ts` 和 `src/types/<模块>.ts`，从 `src/api/index.ts` 导入 `unwrap`、`pageParams`、`toPage`，从 `src/api/client.ts` 导入 `client`。这样后续同步上游更新时可以避免文件冲突，详见[同步上游更新（Fork）](/zh/guide/sync-fork)。
- **不在视图层裸调 `client`**：所有 HTTP 请求封装在 `src/api/` 中，方法统一返回 `client.GET/POST(...).then(unwrap<T>)` 或 `.then(toPage<T>)`。
- **统一分页参数与返回结构**：查询参数名使用 PascalCase（如 `Current`、`Size` 等，与 ASP.NET Core 模型绑定和生成的类型保持一致）；`pageParams({ page, pageSize })` 负责参数转换，`toPage<T>` 负责把后端 `PagedList<T>` 转为表格组件通用的 `{ items, total }`。

### 错误处理留在视图层

`unwrap` 会把非 0 业务错误码和非 2xx HTTP 响应统一包装为 `ApiError`（携带 `code`、`msgKey`、`args`）并抛出。不要在 API 封装层吞掉异常，而是在视图或交互动作中 `catch` 后调用 `translateError(e)` 展示错误提示。

### 业务文案与错误码放 `locales/ext/`

- 界面中所有可见文本必须走国际化函数 `t('...')`，禁止硬编码中文或英文字面量。
- 业务模块文案放在 `src/locales/ext/<locale>/<模块>.ts`（例如 `src/locales/ext/zh-CN/product.ts` 与 `en-US/product.ts`），文件名会自动成为顶层命名空间，由 `locales/index.ts` 自动深合并，无需手动注册。
- 自定义错误码文案放在 `src/locales/ext/<locale>/error.ts`，键名去掉 `error.` 前缀后必须与后端 `[MsgKey]` 字符串逐字对应。`translateError(e)` 只按 `msgKey` 查找文案，不会读取数字 `code`。

```ts
// src/locales/ext/zh-CN/error.ts
// 对应后端 [MsgKey("error.product.codeDuplicated")]
export default {
  product: {
    codeDuplicated: '商品编码已存在',
  },
}
```

### 前端鉴权仅用于界面控制

按钮与菜单的权限码与后端 `[RolePermission]` 完全同源，直接写规范化路由（如 `POST:/api/v1/sys/user`），不要自造权限字符串。两套模板采用一致的前端判定规则：超级管理员放行所有受控元素，普通用户在权限列表加载完成前默认隐藏受控按钮。前端控制只负责界面体验，绝不能替代后端接口的权限校验。

### 大整数主键统一使用 `ApiId`

后端雪花主键为 64 位整数，当数值超出 JavaScript 安全整数范围（`Number.MAX_SAFE_INTEGER`）时，后端会以十进制字符串返回。前端涉及实体 ID 的类型一律使用 `ApiId`（`number | string`），不要对 ID 做数值运算或强制 `Number(id)` 转换，比较 ID 时保持类型一致。

### 跨域与样式令牌

- 仅在前后端确实不同源部署时，才在构建期设置 `VITE_API_BASE`，同时后端需在 `TenonAdmin:Api:Cors:AllowedOrigins` 中放行对应源站。
- 业务样式只使用角色级 CSS 变量（如 `var(--color-text-primary)`、`var(--gap-card)`），不直接写死色值、间距或引用底层灰阶原语变量，以确保亮暗主题切换正常。

## Vue 模板规范（`web/`）

Vue 模板基于 Vue 3 + TypeScript + Naive UI + Pinia + Vue Router + vue-i18n + VueUse，路径别名 `@` 指向 `src/`。组件文档见 [`web/COMPONENTS.md`](https://github.com/Tenon-Net/TenonAdmin/blob/main/web/COMPONENTS.md)，视觉规范见 [`web/DESIGN.md`](https://github.com/Tenon-Net/TenonAdmin/blob/main/web/DESIGN.md)，完整业务页面示例见[开发 Vue 页面](/zh/guide/frontend-page)。

- **组件与语法约定**：页面与组件统一使用 `<script setup lang="ts">`。仓库在 `.agents/skills/` 中引入了 `vuejs-ai/skills` 规范集（涵盖 `vue-best-practices` 以及 Router、Pinia、测试、调试专项约束），编写和审查 Vue 代码时应遵循 Composition API、响应式边界与组合式函数设计约定。
- **目录与页面形态**：业务页面按 `views/<模块>/<实体>/index.vue` 组织，标准 CRUD 参考 `views/system/menu/index.vue`（`ProTable` + `FormContainer` + `useConfirm`）；详情页使用约定路径 `views/**/detail.vue`，配合 `DetailPage` 组件与 `useTabTitle()`。通用逻辑抽离到 `composables/use*.ts`，默认与 UI 组件解耦，仅 `useConfirm`、`useTheme` 等依赖 Naive Provider 的辅助函数例外（须在 `setup` 内调用）。
- **动态路由与 Pinia 状态**：`router/routes.ts` 只维护静态路由，登录后的菜单树由动态路由注入内存，登出或切换应用通过 `registerDynamic` 与 `resetRouter` 精确增删。Pinia 持久化按需使用 `pick`（如 `auth` 只存 `currentModuleId`，`tabs` 存 `sessionStorage`，`dict` 仅存内存，`user` 整体持久化）。

::: danger 禁止持久化 `routesReady` 或 `menuTree`
如果把 `routesReady` 或 `menuTree` 写入本地存储，浏览器刷新时会跳过动态路由重建步骤，导致页面直接跳向 404。这两个状态必须只保留在内存中。详见[路由与动态菜单](/zh/frontend/routing)。
:::

- **按钮级权限（`v-auth`）**：通过 `v-auth` 指令控制按钮显隐，单权限码传字符串，多权限码传数组（默认 OR，加 `.and` 修饰符为 AND）。当权限不命中时，`v-auth` 会通过 `display: none` 隐藏节点并配合 `watchEffect` 响应权限状态变化，而不是移除 DOM，因此用户权限更新后按钮能够自动恢复显示。详见[权限控制](/zh/frontend/permission)。

```vue
<n-button v-auth="'POST:/api/v1/sys/user'">新增</n-button>
<n-button v-auth.and="['PUT:/api/v1/sys/user', 'POST:/api/v1/sys/role']">分配</n-button>
```

- **共享组件与样式**：优先复用 `ProTable`、`FormContainer`、`StatusSwitch`、`DictSelect`、`DictTag`、`OrgTreeSelect`、`FileUpload`、`UserSelect`、`UserPicker`、`DetailPage`、`IconPicker` 等内置组件；样式使用 `<style scoped>` 加 CSS 变量，亮暗主题通过 `<html data-theme="dark">` 切换。详见[主题、图标与常用组件](/zh/frontend/appearance)。
- **提交前校验（在 `web/` 下执行）**：

```bash
npm run lint        # oxlint 检查（npm run lint:fix 自动修复）
npm run typecheck   # vue-tsc --noEmit 类型检查
npm test            # vitest run 单元测试
npm run build       # vue-tsc --noEmit && vite build 完整构建
```

## React 模板规范（`web-react/`）

React 模板基于 React 19 + TypeScript + Ant Design 6 + `@ant-design/pro-components` + Zustand + React Router 7 + react-i18next，路径别名 `@` 指向 `src/`。组件契约见 [`web-react/COMPONENTS.md`](https://github.com/Tenon-Net/TenonAdmin/blob/main/web-react/COMPONENTS.md)，完整业务页面示例见[开发 React 页面](/zh/guide/frontend-page-react)。

- **函数组件与表格封装**：统一使用函数组件与严格 TypeScript 类型。列表页与树表分别使用项目封装的 `<DataTable>` 与 `<TreeTable>`，不要在业务页面直接依赖 `@ant-design/pro-components` 的底层 API。没有搜索条件的页面必须给 `<DataTable>` 传入 `search={false}`；开启列持久化时，`persistKey` 按 `{模块}-{页面}` 命名（如 `sys-user`），防止不同页面互相覆盖列配置。
- **表单、确认与批量操作**：弹窗和抽屉表单统一使用 `<FormContainer>`（自动跟随全局表单形态偏好并在提交时锁定关闭操作）；二次确认与结果提示使用 `useConfirm()`（依赖 `App.useApp()`，须在组件内调用）；表格批量删除使用 `useBatchDelete()` 配合 `rowSelection`。
- **Zustand 状态与稳定 selector**：订阅 Zustand store 时按字段编写细粒度 selector（例如 `useAuthStore((s) => s.currentModuleId)`），避免在 selector 里每次返回新对象或新函数造成无谓重渲染。持久化通过 `partialize` 精确挑选字段（同样禁止持久化 `routesReady` 和 `menuTree`）。
- **按钮级权限（`<Can>` 与 `useHasPerm()`）**：界面元素使用 `<Can>` 组件包裹，单码传字符串，多码传数组（默认 OR，传入 `every` 为 AND）；需要在表格操作列或逻辑分支中判断权限时，使用 `useHasPerm()` Hook，它内部按权限字段细粒度订阅状态，不会因无关授权字段变动触发重渲染。详见[权限控制](/zh/frontend-react/permission)。

```tsx
<Can code="POST:/api/v1/sys/user">
  <Button type="primary">新增</Button>
</Can>

<Can code={['PUT:/api/v1/sys/user', 'POST:/api/v1/sys/role']} every>
  <Button>分配</Button>
</Can>
```

- **国际化注意点**：React 模板使用 `react-i18next`（`const { t } = useTranslation()`），已在初始化时将插值占位符统一为单花括号 `{name}`，并关闭重复转义（`escapeValue: false`）。因此 `t(...)` 的返回值只能直接渲染在 JSX 文本位置，禁止传入 `dangerouslySetInnerHTML`。详见[国际化（i18n）](/zh/frontend-react/i18n)。
- **提交前校验（在 `web-react/` 下执行）**：

```bash
npm run lint        # oxlint 检查（npm run lint:fix 自动修复）
npm run typecheck   # tsc --noEmit 类型检查
npm test            # vitest run 单元测试
npm run build       # tsc --noEmit && vite build 完整构建
```
