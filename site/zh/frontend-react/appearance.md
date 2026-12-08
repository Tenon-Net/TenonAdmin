# 主题、图标与常用组件

`web-react/` 的视觉外观由 CSS 设计令牌统一管理，再通过主题桥接同步给 Ant Design 的 `ConfigProvider`；图标采用构建期按需生成子集加本地离线懒加载的方式，全程不依赖外部网络；高频管理后台交互已封装成一组开箱即用的共享组件与 Hook。

## 主题系统与 CSS 设计令牌

### 四层令牌结构

`web-react/src/styles/tokens.css` 把所有 CSS 变量分为四层：

- **原语层**：固定色板，例如灰阶（`--color-gray-50` 到 `--color-gray-900`）和基础色值，不随暗色主题变化。
- **角色令牌层**：语义化颜色变量，例如 `--color-bg-body`、`--color-bg-container`、`--color-text-primary`、`--color-text-secondary`、`--color-border`、`--color-fill`、`--color-primary`、`--color-primary-light`。亮色值定义在 `:root`，暗色覆盖定义在 `:root[data-theme="dark"]`。
- **度量层**：字号、间距与圆角（如 `--radius-sm`、`--radius-md`、`--radius-lg`、`--font-size-base`），与明暗主题无关。
- **阴影层**：三级阴影（`--shadow-1`、`--shadow-2`、`--shadow-3`）与阴影基色（`--color-shadow`），亮暗模式分别定义。

::: tip 业务样式只使用角色令牌
写自定义样式时请直接使用角色令牌（例如 `color: var(--color-text-primary)`、`background: var(--color-bg-container)`），不要直接引用 `--color-gray-900` 这类原语变量。原语变量在暗色模式下不会翻转，使用角色令牌才能确保明暗切换和换肤自动生效。
:::

### 明暗主题、主色、密度与动效

所有外观偏好集中在 `web-react/src/stores/app.ts`，持久化在 `localStorage` 的 `app` 键下：

- **明暗模式（`themeScheme`）**：支持 `'light'`、`'dark'`、`'auto'`（默认）。处于 `'auto'` 时通过模块级 `matchMedia('(prefers-color-scheme: dark)')` 实时同步系统深浅色；`systemDark` 属于设备实时状态，不写入持久化。组件内用 `useAppStore(isDark)` 读取当前是否暗色，组件外用 `isDark(useAppStore.getState())`。
- **品牌主色（`accent`）**：在 `web-react/src/theme/accents.ts` 中预设了 7 个候选主色（默认品牌深蓝 `#0052D4`），切换主色会通过 `derivePrimary()` 重新计算主色阶。
- **界面密度（`density`）**：支持 `'comfortable'` 和 `'compact'`。切换紧凑模式时，一方面把 `data-density="compact"` 写到 `<html>` 调整布局间距（`styles/chrome.css`），另一方面把 Ant Design 的 `theme.compactAlgorithm` 叠加进主题算法，并同步收紧表格行高（`cellPaddingBlock`）。
- **全站灰阶（`grayscale`）**：由独立的 `useDocumentGrayscale()`（`src/theme/useDocumentGrayscale.ts`）控制 `<html>` 上的 `data-gray` 属性，配合 `chrome.css` 的 `filter: grayscale(1)` 生效。它不进入 `useAntdTheme` 依赖，切换灰阶不会重建 `ConfigProvider`。
- **动效档位（`motionMode`）**：支持 `'standard'`、`'light'`、`'off'`，参数统一定义在 `src/styles/motion.css`；当系统开启「减少动态效果」（`prefers-reduced-motion`）时自动解析为 `'off'`。

### CSS 变量到 Ant Design 的桥接

Ant Design 的 `ConfigProvider` 接收的是 JavaScript 对象（`ThemeConfig`），而不是 CSS 变量。`web-react/src/theme/useAntdTheme.ts` 和 `antd-theme.ts` 负责打通这两边：

1. 在 `useLayoutEffect` 中，先更新 `<html>` 的 `data-theme` 和 `data-density` 属性（使用 `useLayoutEffect` 可避免浏览器先绘出一帧旧主题）；
2. 调用 `buildAntdTheme()`，通过 `getComputedStyle(document.documentElement)` 读取当前主题下的 CSS 变量并映射给 Ant Design 的 `token` 与 `components` 配置：
   - 数值类令牌（如圆角、字号）经 `num()` 解析为数字；
   - `defined()` 过滤掉空字符串、`undefined` 和 `NaN`，防止浅拷贝展开时覆盖掉 Ant Design 自身的默认种子值；
   - 填充色三态分别映射到 `colorFillTertiary`（静息）、`colorFillSecondary`（悬停）和 `colorFill`（按下），保证按钮和输入框交互反馈清晰。
3. 通过 `theme.getDesignToken(next)` 取出 Ant Design 最终解析出的主色（暗色模式下 `darkAlgorithm` 会对主色做二次调色），再写回 `--color-primary`、`--color-primary-hover`、`--color-primary-pressed`、`--color-primary-light` 四个 CSS 变量，确保自定义布局与 Ant Design 控件在亮暗模式下主色完全一致。

产品品牌徽标使用 `<TenonLogo />` 组件直接渲染 `/tenon-mark.png`，不走图标注册流程，也不随主色切换变色。

## 离线图标机制与使用

`web-react/` 的图标全部本地离线渲染，底层使用 `@iconify/react/offline`，绝不请求 `api.iconify.design`，可直接运行在内网或离线环境中。

### 构建期子集生成与按需补载

为兼顾首屏体积与全量图标可选，`web-react/` 将图标加载分为两层：

1. **首屏常用子集**：`npm run dev` 和 `npm run build` 之前会自动执行 `npm run gen:icons`（`web-react/scripts/generate-icon-subset.mjs`）。脚本扫描 `src/` 下所有源码中出现的 `ph:`、`lucide:`、`ep:`、`ant-design:` 图标字面量，加上 `web-react/scripts/icon-manifest.json` 里登记的清单，生成精简的 `src/assets/icons.generated.json`。应用启动时 `main.tsx` 调用 `setupIcons()` 将这份子集同步注册，首屏图标立即可用。
2. **完整离线集按需懒加载**：四套完整的 `@iconify-json/*` 图标包会打包成独立的懒加载资源块。如果后端菜单配置了首屏子集之外的图标，`AppIcon` 会自动调用 `ensureIconLoaded(name)` 按前缀加载对应的本地离线包，加载完成后触发重渲染。

::: tip 新增后端菜单种子图标
如果后端菜单配置里新增了源码中未直接写死的图标名，可以把它加进 `web-react/scripts/icon-manifest.json`，这样该图标会被直接打进首屏子集，首次打开侧边栏时无需等待懒加载。
:::

### 使用 `<AppIcon>` 与本地 SVG

在业务组件中统一使用 `web-react/src/components/AppIcon.tsx` 渲染图标：

```tsx
import { AppIcon } from '@/components/AppIcon'

<AppIcon icon="ph:house-duotone" />
<AppIcon icon="lucide:settings" size={20} />
<AppIcon icon="local:star" size={18} />
```

- `icon` 格式为 `前缀:名称`（如 `ph:folder-duotone`），默认尺寸为 `18`。
- `icon` 为空字符串或未传时，默认回退到 `ph:dot-outline-duotone`（可通过 `fallback` 属性自定义，例如目录节点传入 `ph:folder-duotone`）。
- **自定义本地 SVG**：把 `.svg` 文件放入 `web-react/src/assets/svg/` 目录，`src/lib/icons.ts` 会在模块加载时自动读取并注册为 `local:<文件名>`（例如 `star.svg` 对应 `local:star`）。

### 使用 `<IconPicker>` 图标选择器

`web-react/src/components/IconPicker.tsx` 是完全离线的受控图标选择器，可直接放进 Ant Design 的 `Form.Item`：

```tsx
<Form.Item name="icon" label="菜单图标">
  <IconPicker />
</Form.Item>
```

- 值格式为 `prefix:name` 或 `local:name`，空字符串表示未选择。
- 内置 Phosphor（默认）、Lucide、Element Plus、Ant Design 和本地 SVG 五个页签，支持关键词搜索，单页最多渲染 300 个图标以保证流畅度。

## 常用内置组件与 Hook 速查

`web-react/src/components/` 和 `web-react/src/hooks/` 已经把后台高频能力封装完毕，开发新业务页时优先复用这些组件，不要直接重复封装底层库。详细属性说明亦可直接查阅仓库中的 `web-react/COMPONENTS.md`。

### 表格与页面容器

| 组件 / Hook | 路径 | 适用场景与关键用法 |
|---|---|---|
| `DataTable` | `components/DataTable` | 标准分页列表页（封装 `@ant-design/pro-components`，隔离底层 API）。接收 `columns`、`fetcher`（返回 `{ items, total }`）、`toolbar`、`persistKey`（列配置持久化，命名建议 `{模块}-{页面}`）、`rowSelection`、`params`（外部筛选联动自动回到第 1 页）、`onRowClick`、`activeRowKey`。无搜索列时传 `search={false}`；`ref` 暴露 `reload()`。 |
| `TreeTable` | `components/TreeTable.tsx` | 静态树形表格（无分页，如机构管理、菜单管理）。接收经 `buildTree` 拼好的 `data`，外部受控管理 `expandedRowKeys` 与 `onExpandedRowKeysChange`。 |
| `FormContainer` | `components/FormContainer.tsx` | 弹窗 / 抽屉二合一表单容器，默认跟随全局偏好 `app.formStyle`（也可传 `variant` 指定）。`onConfirm` 返回 `false` 或抛出异常时阻止关闭，提交期间自动锁定按钮与遮罩防止误关。 |
| `DetailPage` | `components/DetailPage.tsx` | 详情页统一外壳，提供返回按钮、标题、操作区与加载容器，配合 `views/**/detail.tsx` 约定路由使用。 |

### 权限、状态与常用业务控件

| 组件 | 路径 | 适用场景与关键用法 |
|---|---|---|
| `Can` | `components/Can.tsx` | 按钮或区域级权限控制，接收 `code`（单码或数组）与 `every`（默认 OR，传 `true` 为 AND），无权限返回 `null`。 |
| `StatusSwitch` | `components/StatusSwitch.tsx` | 表格行内启停开关。采用服务端确认后更新策略：请求成功才触发 `onChange`，失败自动保持原值；支持 `confirm` 二次确认与 `disabled` 权限禁用。 |
| `DictSelect` | `components/DictSelect.tsx` | 数据字典下拉选择器，传入 `typeCode` 自动通过 `stores/dict` 缓存并去重拉取，自动过滤停用字典项，透传 Ant Design `Select` 属性。 |
| `DictTag` | `components/DictTag.tsx` | 表格列字典值翻译与彩色标签，传入 `typeCode`、`value` 及可选 `typeMap`；空值渲染 `—`，未命中时展示原值不闪烁。 |
| `OrgTreeSelect` | `components/OrgTreeSelect.tsx` | 组织机构树下拉框，支持 `excludeSubtreeOf` 排除自身及下级节点（用于编辑机构选上级防成环），透传 Ant Design `TreeSelect` 属性。 |
| `ApiSelect` | `components/ApiSelect.tsx` | 通用远程搜索下拉基座，支持防抖（默认 300ms）、竞态保护与 `reloadOn` 联动刷新。 |
| `UserSelect` | `components/UserSelect.tsx` | 基于 `ApiSelect` 的下拉选人组件，支持按 `orgId` 过滤，展示「姓名（账号）」。 |
| `UserPicker` | `components/UserPicker.tsx` | 三栏人员选择弹窗（左机构树、中用户列表、右已选列表），通过 `ref.current.open(ids)` 打开并支持回显。 |
| `FileUpload` | `components/FileUpload.tsx` | 封装 Ant Design `Upload`，支持普通直传和 `chunked` 分片上传（断点续传、秒传），自动附带认证头并统一处理错误提示。 |
| `ImageUpload` | `components/ImageUpload` | 图片卡片墙与圆形头像上传组件，内置零依赖 Canvas 裁剪弹窗、灯箱翻页预览与拖拽/按钮排序，个人资料与用户表单头像已接入。 |
| `CopyText` / `SensitiveText` | `components/CopyText`、`components/SensitiveText` | 行内一键复制与权限门控脱敏文本组件（支持受审计异步揭敏、本地分类脱敏切换及行复用竞态守卫）。 |
| `RegionCascader` | `components/RegionCascader` | 省市区行政区划级联组件（首次挂载按需加载独立离线 `@vant/area-data` 分包，支持 1/2/3 级裁剪与编码模糊搜索）。 |
| `PasswordStrength` | `components/PasswordStrength.tsx` | 密码强度条与动态规则清单，自动拉取后端密码策略并实时反馈弱、中、强档位。 |

### 富内容、导入导出与专用组件

| 组件 | 路径 | 适用场景与关键用法 |
|---|---|---|
| `MarkdownEditor` / `MarkdownView` | `components/MarkdownEditor.tsx`、`components/MarkdownView.tsx` | 公告与文档 Markdown 编辑和只读渲染，自动跟随明暗主题，已关闭外网扩展并在入口挂载 XSS 过滤。 |
| `RichTextEditor` / `RichTextView` | `components/RichTextEditor` | 基于 TipTap 3 的离线所见即所得富文本编辑与只读展示组件，支持选图/粘贴/拖拽上传签名直链图片、安全链接校验与 XSS 消毒。 |
| `Chart` | `components/Chart.tsx` | ECharts 轻量封装，自动响应明暗主题与主色变化重建图表实例；图种按需注册在 `src/lib/echarts.ts`。 |
| `CodeBlock` | `components/CodeBlock.tsx` | 代码与 JSON 只读高亮展示及一键复制，配色跟随明暗主题（`styles/code.css`）。 |
| `AppIcon` / `IconPicker` | `components/AppIcon.tsx`、`components/IconPicker.tsx` | 全站离线图标渲染与菜单图标选择弹窗。 |
| `CronEditor` | `components/CronEditor` | 定时任务 Cron 可视化编辑器，自动处理「日」与「周」互斥规则并防抖调用后端接口预览未来执行时间。 |
| `ImportWizard` | `components/ImportWizard.tsx` | 四步 Excel 导入向导（上传 → 列映射 → 可编辑预览改错 → 导入结果），支持重复数据警示与单元格错误高亮。 |
| `ExportColumnsModal` | `components/ExportColumnsModal.tsx` | Excel 导出选列弹窗，勾选列后配合当前查询筛选条件下载文件。 |

### 图片上传与富文本接入要点

`ImageUpload`、`RichTextEditor` 与 `RichTextView` 按离线与 XSS 防护约定封装，业务页面接入时注意四点约定：

- **离线零外网与 SVG 拦截**：Canvas 裁剪弹窗与 TipTap 3 富文本编辑器全部本地运行，图片上传默认拒绝 `.svg` 文件。
- **签名直链替代 Base64**：富文本选图、粘贴或拖拽传图统一调用 `fileApi.upload` 插入后端签名 `viewUrl`，禁用 inline base64；空段落统一归一化为空字符串。
- **通过 `RichTextView` 安全回显**：展示富文本 HTML 时使用 `RichTextView`（内置 DOMPurify 与白名单 DOM 树净化），不要使用未经消毒的 `dangerouslySetInnerHTML`；通知公告等纯 Markdown 场景继续沿用 `MarkdownEditor` / `MarkdownView`。
- **圆形头像与切页清理**：`ImageUpload` 默认裁剪输出 `image/png`（匹配内核后缀白名单），通过 `shape="circle"` 即可接入头像上传，并在 `KeepAliveOutlet` 缓存页失活或窗口缩放时自动清理状态与重钳制。
- **敏感复制、脱敏切换与离线区划**：`SensitiveText` 在未揭敏时禁止复制并在异步揭敏与自动隐藏时校验当前行有效性，防止虚拟列表或表格翻页串行；`RegionCascader` 在首次挂载时动态加载离线区划包，不拖累首屏体积并兼容气隙内网环境。

### 常用自定义 Hook

| Hook | 路径 | 适用场景与关键用法 |
|---|---|---|
| `useConfirm` | `hooks/useConfirm.ts` | 基于 `App.useApp()` 的二次确认与结果提示，返回 `{ ask, confirm, run }`。`confirm` 在异步执行期间会自动锁定确认与取消按钮防止中途关闭。 |
| `useBatchDelete` | `hooks/useBatchDelete.ts` | 收敛表格批量删除逻辑，返回 `{ selectedKeys, setSelectedKeys, hasSelection, run }`，直接绑定到 `DataTable` 的 `rowSelection`，删除成功后自动清空勾选并刷新列表。 |
| `useHasPerm` | `stores/auth.ts` | 返回权限判断函数 `(code: string) => boolean`，适用于表格操作列、下拉菜单和按钮禁用态。 |
| `useCachedPageActive` | `layouts/CachedPageActive.tsx` | 在被 `KeepAliveOutlet` 缓存的页面中感知当前标签是否处于激活状态，方便失活时暂停轮询或动画。 |

## 外观改动检查清单

调整主题变量、新增图标或定制公共组件后，建议依次验证以下四项：

- 在亮色、暗色和紧凑密度三种状态下检查页面，确认手写样式与 Ant Design 控件的主色、边框、文字对比度一致；
- 开启与关闭全站灰阶，确认只影响视觉呈现，不会重置表单输入或重建组件状态；
- 新增静态图标后执行 `npm run dev` 或 `npm run build`，确认图标已进入 `icons.generated.json`；断网环境下测试后端菜单图标，确认能从本地离线资源加载；
- 刷新浏览器，确认主题模式、主色、密度和灰阶偏好正常保留。
