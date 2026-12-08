# 主题、图标与常用组件

Vue 模板的外观由 CSS 变量和离线图标方案共同驱动，支持明暗主题、主色和界面密度切换，在内网离线部署环境下不会发出任何外网请求；同时内置了一批开箱即用的业务共享组件。

## 主题系统与 CSS 变量

模板的视觉样式定义在 `web/src/styles/tokens.css` 中，分为四个层次：

- **基础色板（原语）**：灰阶（`--color-gray-50` 到 `900`）、品牌基色和语义基色。这些值是固定的，不会随明暗主题自动翻转。
- **语义角色变量**：`--color-bg-*`、`--color-text-*`、`--color-border*`、`--color-fill*`、`--color-primary*`、`--color-mask`。亮色值定义在 `:root`，暗色覆盖定义在 `:root[data-theme="dark"]`。
- **尺寸度量**：字号、间距、圆角，与明暗主题无关。
- **阴影**：亮色和暗色分别定义，暗色背景下使用更深的阴影以保证层次感。

**编写业务样式时请只使用语义角色变量**，不要写死十六进制色值，也不要直接引用固定灰阶变量。例如：

```css
.notice-banner {
  padding: 12px 16px;
  border: 1px solid var(--color-primary);
  border-radius: var(--radius-md);
  background: var(--color-primary-light);
  color: var(--color-text-secondary);
}
```

这样在切换暗色模式或更换主色时，业务卡片、边框和文字对比度都会自动适配，不需要为暗色模式重复写第二套 CSS。

### 明暗模式、主色与密度

所有外观偏好统一存放在 `web/src/stores/app.ts` 中，并通过 `localStorage` 持久化：

- **明暗模式（`themeScheme`）**：支持 `'auto'`（默认）、`'light'` 和 `'dark'`。在 `'auto'` 模式下，通过 VueUse 的 `usePreferredDark` 自动跟随操作系统深浅色变化；用户点击顶栏切换按钮（`toggleDark()`）或调用 `setThemeScheme()` 后，会固定为明确的亮色或暗色并持久化。
- **界面主色（`accent`）**：内置 7 个可选主色（定义在 `web/src/theme/accents.ts`，默认 `#0052D4`）。悬停、按下和浅底等衍生色无需手写，由 `web/src/theme/mix.ts` 按当前明暗背景自动计算；暗色模式下会先适度提亮主色，避免深色在暗底上发闷。
- **界面密度（`density`）**：支持 `'comfortable'`（舒适）和 `'compact'`（紧凑），同步到 `<html>` 的 `data-density` 属性，联动表格行高与卡片内边距。

### 与 Naive UI 主题同步

Naive UI 组件通过 `GlobalThemeOverrides` 对象接收主题配置，而不是直接读取 CSS 变量。`web/src/composables/useTheme.ts` 监听 `isDark`、`accent` 和 `density` 的变化，完成以下联动：

1. 更新 `<html>` 上的 `data-theme` 和 `data-density` 属性，并把派生出的 `--color-primary*` 写回根节点。
2. 调用 `buildThemeOverrides()`（`web/src/theme/naive-theme.ts`），通过 `getComputedStyle` 读取同一套 CSS 变量并映射成 Naive UI 的 `themeOverrides`。
3. 在 `web/src/App.vue` 中把结果传给 `<n-config-provider :theme="naiveTheme" :theme-overrides="overrides">`。

这样手写样式和 Naive UI 组件始终共用同一份色值。完整的变量清单与映射关系见 [`web/DESIGN.md`](https://github.com/Tenon-Net/TenonAdmin/blob/main/web/DESIGN.md)。

::: tip 品牌徽标与菜单图标的区别
侧栏和登录页使用的品牌徽标由 `TenonLogo.vue` 直接渲染 `/tenon-mark.png`，不经过图标组件注册流程，也不会随用户切换的主色改色。
:::

## 离线图标与本地 SVG

图标方案面向内网离线部署设计，页面渲染已注册图标和本地 SVG 时完全读取应用内的本地资源，不会向 `api.iconify.design` 等外部地址发请求。

### 启动初始化机制

`web/src/main.ts` 在应用挂载前调用一次 `setupIcons()`（源码见 `web/src/lib/icons.ts`），依次完成三件事：

1. **阻断外网请求**：通过 `@iconify/vue` 的 `_api.setFetch` 拦截未命中的外部图标请求，确保内网离线环境下不会出现外网超时或控制台报错。
2. **同步注册常用子集**：从 `src/assets/icons.generated.json` 同步加载首屏和内置菜单使用的图标子集，首屏渲染无需等待异步分包。`npm run dev` 和 `npm run build` 会自动执行 `gen:icons` 脚本更新该子集；如果在后端种子数据中新增了菜单图标，同步更新 `web/scripts/icon-manifest.json` 即可。
3. **注册完整离线图标集与本地 SVG**：按需懒加载注册 `lucide`（Lucide，默认集）、`ph`（Phosphor）、`ep`（Element Plus）、`ant-design`（Ant Design）四套图标库，并自动扫描 `web/src/assets/svg/*.svg` 注册为 `local:<文件名>`。

### 在组件中使用图标

全站统一使用 `AppIcon`（`web/src/components/AppIcon.vue`）渲染图标：

```vue
<script setup lang="ts">
import AppIcon from '@/components/AppIcon.vue'
</script>

<template>
  <AppIcon icon="lucide:home" />
  <AppIcon icon="ph:house-duotone" :size="20" />
  <AppIcon icon="local:star" :size="20" />
</template>
```

- `icon` 统一使用 `前缀:名称` 格式，本地 SVG 使用 `local:文件名`。
- 默认尺寸为 `18`。
- `icon` 为空时默认显示兜底图标 `lucide:dot`；侧栏目录节点未设置图标时兜底为 `lucide:folder`（定义在 `web/src/composables/useLayoutMenu.ts`）。

在表单中交互式选择图标（如菜单管理的图标字段）使用 `@/components/IconPicker/index.vue`。关于新增图标库、本地 SVG 细节及独立项目接入方式，见 [IconPicker 图标选择器](/zh/components/icon-picker)。

## 内置常用业务组件速查

除了已拆分为独立 npm 包的 `ProTable` 和 `IconPicker`，`web/` 模板在 `src/components/` 和 `src/composables/` 下内置了一批可直接复用的业务组件与工具函数。

### 常用业务共享组件

| 组件 | 路径 | 用途说明 |
| --- | --- | --- |
| `FormContainer` | `src/components/FormContainer` | 弹窗与抽屉二合一表单容器，内置确认按钮加载态与关闭管理，形态可在设置抽屉全局切换 |
| `StatusSwitch` | `src/components/StatusSwitch` | 表格行内启停开关，支持确认弹窗、悲观更新，请求失败自动回滚 |
| `DictSelect` | `src/components/DictSelect` | 字典下拉选择器，透传 `n-select` 全部属性 |
| `DictTag` | `src/components/DictTag` | 表格列字典值翻译与语义色标签 |
| `OrgTreeSelect` | `src/components/OrgTreeSelect` | 组织机构树形下拉，支持通过 `excludeSubtreeOf` 排除自身子树防止成环 |
| `ApiSelect` | `src/components/ApiSelect` | 通用远程搜索下拉基座，内置防抖、加载态和竞态处理 |
| `UserSelect` | `src/components/UserSelect` | 基于 `ApiSelect` 的人员选择器，支持按部门过滤，展示格式为「姓名（账号）」 |
| `FileUpload` | `src/components/FileUpload` | 文件上传组件，自动携带认证头，开启 `chunked` 后支持分片上传、断点续传与秒传 |
| `ImageUpload` | `src/components/ImageUpload` | 图片卡片墙与圆形头像上传，内置零依赖 Canvas 裁剪、灯箱预览及拖拽/按钮排序 |
| `CopyText` / `SensitiveText` | `src/components/CopyText`、`src/components/SensitiveText` | 行内一键复制与权限门控脱敏文本组件（支持受审计异步揭敏与本地脱敏切换） |
| `RegionCascader` | `src/components/RegionCascader` | 省市区行政区划级联选择器（首次挂载按需异步加载离线 `@vant/area-data` 分包，支持名称与 6 位编码搜索） |
| `PasswordStrength` | `src/components/PasswordStrength` | 密码强度条与动态密码策略规则清单，自动读取后端生效的密码策略 |
| `ImportWizard` | `src/components/ImportWizard` | 四步 Excel 导入向导（上传、列映射、在线改错预览、提交结果） |
| `ExportColumnsModal` | `src/components/ExportColumnsModal` | 自定义导出列选择弹窗，配合 `ProTable` 当前筛选条件触发下载 |
| `DetailPage` | `src/components/DetailPage` | 详情页统一外壳，提供返回按钮、标题栏、操作区和主体插槽 |
| `MarkdownEditor` / `MarkdownView` | `src/components/MarkdownEditor` | Markdown 富文本编辑器与只读渲染器，自动跟随明暗主题 |
| `RichTextEditor` / `RichTextView` | `src/components/RichTextEditor` | 基于 TipTap 3 的离线所见即所得富文本编辑器与只读展示器，内置图片上传和 XSS 消毒 |
| `Chart` | `src/components/Chart` | 基于 ECharts 的图表封装（含 `BaseChart`、`LineChart`、`PieChart`），自动适配主题色与容器缩放 |
| `CodeBlock` | `src/components/CodeBlock` | 代码与 JSON 只读高亮展示，内置复制按钮和自动换行 |
| `CronEditor` | `src/components/CronEditor` | 6 段 Cron 表达式可视化编辑器，支持未来触发时间预览 |

### 常用组合式函数（Composable）

| 函数 | 路径 | 用途说明 |
| --- | --- | --- |
| `useConfirm` | `src/composables/useConfirm.ts` | 提供 `ask`、`confirm`、`run` 三个方法，统一封装二次确认弹窗、防连点加载态及成败提示 |
| `useTabTitle` | `src/composables/useTabTitle.ts` | 在独立路由详情页中将当前标签页标题更新为具体记录名，刷新后保持不闪烁 |
| `useDictOptions` | `src/stores/dict.ts` | 按字典类型编码获取字典选项列表，内置缓存与并发去重 |

每个内置组件的详细 Props 和使用示例见其目录内的 `README.md` 及模板根目录的 [`web/COMPONENTS.md`](https://github.com/Tenon-Net/TenonAdmin/blob/main/web/COMPONENTS.md)。

列表表格组件 `ProTable` 与图标选择器 `IconPicker` 已拆分为独立 npm 包，完整用法见 [Vue 独立组件包概览](/zh/components/)。

### 图片上传与富文本接入要点

`ImageUpload`、`RichTextEditor` 与 `RichTextView` 开箱即兼容内网离线与 XSS 防护约定，接入表单或详情页时注意四点限制：

- **离线零外网与 SVG 拦截**：裁剪弹窗与 TipTap 3 富文本编辑器全部本地运行，不依赖外部 CDN；两者默认拒绝上传 `.svg` 文件，防止内嵌脚本风险。
- **签名直链替代 Base64**：富文本选图、粘贴或拖拽上传图片时自动走 `fileApi.upload` 并回填签名访问地址 `viewUrl`，不在正文里写入 inline base64。
- **通过 `RichTextView` 安全渲染**：回显富文本 HTML 时始终使用 `RichTextView`（内置 DOMPurify 与白名单 DOM 树净化），不要在业务页面直接写裸 `v-html`；公告类纯 Markdown 场景继续使用 `MarkdownEditor` / `MarkdownView`。
- **Canvas 裁剪与状态清理**：`ImageUpload` 使用原生 HTML5 Canvas 裁剪并默认输出 `image/png`（匹配内核上传后缀白名单），支持灯箱前后翻页与拖拽或按钮排序，并在路由切换或窗口缩放时自动重钳制与清理状态。
- **敏感复制、脱敏切换与离线区划**：`SensitiveText` 在未揭敏状态下禁用复制（避免把掩码复制到剪贴板），并在异步揭敏时携带表格行标识守卫及自动隐藏定时器；`RegionCascader` 通过动态 `import()` 懒加载离线区划数据并支持 1/2/3 级裁剪及任意级选择（`changeOnSelect`）。

## 改动后的验收清单

1. **主题切换**：在设置抽屉依次切换亮色、暗色、不同主色和紧凑密度，确认手写样式区域与 Naive UI 按钮、弹窗配色一致，暗色下文字与边框清晰可读。
2. **刷新保持**：刷新页面后，手动选择的主题模式、主色和密度应保持不变。
3. **离线渲染**：在浏览器开发者工具中开启离线模式（Offline）并刷新，确认导航菜单、表格图标和新增的本地 SVG 均能正常显示，网络面板没有对外部图标域名的请求。
