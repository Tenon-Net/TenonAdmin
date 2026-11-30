# IconPicker 图标选择器

`IconPicker`（`tenon-naive-iconify-picker`）是面向 Vue 3 + Naive UI 的离线优先图标选择器与渲染器，基于 [Iconify](https://iconify.design)。它将多套 Iconify 图标库与本地 SVG 统一成单个字符串值，渲染已注册图标时直接读取应用打包资源，不依赖外网。

<div style="display:flex;gap:.5rem;flex-wrap:wrap;margin:1rem 0">
  <a href="https://www.npmjs.com/package/tenon-naive-iconify-picker"><img src="https://img.shields.io/npm/v/tenon-naive-iconify-picker?color=cb3837&logo=npm" alt="npm"></a>
  <a href="https://github.com/Tenon-Net/tenon-naive-iconify-picker"><img src="https://img.shields.io/github/stars/Tenon-Net/tenon-naive-iconify-picker?logo=github" alt="GitHub"></a>
</div>

## 安装与适用环境

TenonAdmin 的 `web/` 模板已预装该包并完成国际化与初始化封装，可直接使用。如果在其他 Vue 3 + Naive UI 项目中单独使用，执行以下命令安装：

```bash
npm i tenon-naive-iconify-picker
```

环境与依赖要求：

- **Peer 依赖**：`vue ^3.3`、`naive-ui ^2.34`、`@iconify/vue ^4 || ^5`。
- **样式**：组件样式由包内自动注入，无需手动引入 CSS 文件。
- **挂载位置**：选择器必须放在 Naive UI 的 `<n-config-provider>` 内部，以便正确继承明暗主题与主色变量。
- **运行环境**：组件依赖浏览器端 API，仅在客户端渲染。

## 取值格式与基本用法

选择器和渲染器共享同一套单字符串协议，数据库和表单字段只需保存一个字符串：

| 来源 | 格式 | 示例 |
| --- | --- | --- |
| Iconify 图标集 | `前缀:图标名` | `lucide:home`、`ph:house-duotone`、`ep:setting`、`ant-design:home-outlined` |
| 本地自定义 SVG | `local:文件名` | `local:star`（对应 `src/assets/svg/star.svg`） |

### 在 TenonAdmin 模板中使用

模板在 `web/src/` 下提供了两层轻量封装：

- `@/components/IconPicker/index.vue`：复用全局注册好的图标集，并自动接入 `vue-i18n` 文案。
- `@/components/AppIcon.vue`：优先同步渲染常用图标子集，其余图标和本地 SVG 自动交由包的 `OfflineIcon` 渲染。

在表单中挑选图标、在表格或页面中展示的写法如下（参考 `web/src/views/system/menu/index.vue`）：

```vue
<script setup lang="ts">
import { ref } from 'vue'
import IconPicker from '@/components/IconPicker/index.vue'
import AppIcon from '@/components/AppIcon.vue'

const icon = ref('lucide:layout-dashboard')
</script>

<template>
  <!-- 表单中选择图标 -->
  <IconPicker v-model="icon" />

  <!-- 页面或表格列中渲染图标 -->
  <AppIcon :icon="icon" :size="18" />
</template>
```

### 在独立项目中使用

独立项目直接从包导入 `IconPicker` 和 `OfflineIcon` 即可：

```vue
<script setup lang="ts">
import { ref } from 'vue'
import { IconPicker, OfflineIcon } from 'tenon-naive-iconify-picker'

const icon = ref('lucide:home')
</script>

<template>
  <IconPicker v-model="icon" />
  <OfflineIcon :icon="icon" :size="18" />
</template>
```

## 注册内置图标集

如果完全不手动注册，组件包默认内置并启用 `lucide` 图标集，安装后即可使用。如需启用多套图标库或指定默认标签页，在应用启动入口（例如 `main.ts`）中一次性注册即可。

### 独立项目注册示例

```ts
import { setupIconPicker } from 'tenon-naive-iconify-picker'

setupIconPicker({
  collections: [
    { prefix: 'lucide', name: 'Lucide', loader: () => import('@iconify-json/lucide/icons.json').then((m) => m.default) },
    { prefix: 'ph', name: 'Phosphor', loader: () => import('@iconify-json/ph/icons.json').then((m) => m.default) },
  ],
  preloadPrefix: 'lucide', // 启动时预加载默认集合，打开选择器无需等待
})
```

### TenonAdmin 模板的注册方式

模板在 `web/src/lib/icons.ts` 的 `setupIcons()` 中通过 `registerCollections` 注册了四套图标库，排在第一位的 `lucide` 是选择器默认打开的标签页：

```ts
import { lucideCollection, registerCollections, type IconCollection, type IconifyJSON } from 'tenon-naive-iconify-picker'

const collections: IconCollection[] = [
  lucideCollection,
  { prefix: 'ph', name: 'Phosphor', loader: () => import('@iconify-json/ph/icons.json').then((m) => m.default as IconifyJSON) },
  { prefix: 'ep', name: 'Element Plus', loader: () => import('@iconify-json/ep/icons.json').then((m) => m.default as IconifyJSON) },
  { prefix: 'ant-design', name: 'Ant Design', loader: () => import('@iconify-json/ant-design/icons.json').then((m) => m.default as IconifyJSON) },
]

registerCollections(collections)
```

需要新增或删减图标集时，步骤如下：

1. 在 [icon-sets.iconify.design](https://icon-sets.iconify.design) 查找目标图标库的前缀（`prefix`）。
2. 执行 `npm i -D @iconify-json/<prefix>` 安装对应数据包（删减时卸载即可）。
3. 在 `collections` 数组中增删对应的 `{ prefix, name, loader }` 配置项。

每套图标集都会打包成独立的懒加载文件，只有用户打开对应标签页或首次渲染该集合中的图标时才加载。因为大型图标集体积较大（例如 Phosphor 约 946 KB gzip、Lucide 约 85 KB gzip），建议只注册项目实际需要的集合。

## 接入本地 SVG 图标

设计师提供的专属图标可以直接作为本地 SVG 注册。借助 Vite 的 `import.meta.glob` 批量读取原始 SVG 字符串并传给 `registerLocalIcons`：

```ts
import { registerLocalIcons } from 'tenon-naive-iconify-picker'

registerLocalIcons(
  import.meta.glob('/src/assets/svg/*.svg', { query: '?raw', import: 'default', eager: true }) as Record<string, string>,
)
```

- 文件名去掉 `.svg` 后缀即为图标名，例如 `src/assets/svg/star.svg` 会注册为 `local:star`。
- TenonAdmin 模板默认在 `setupIcons()` 中自动扫描 `web/src/assets/svg/*.svg`。将新 SVG 放入该目录并重启开发服务器后，就能在选择器的「本地」标签页中看到并选用。

## 离线与内网环境使用

所有已注册的 Iconify 图标集和本地 SVG 都会随前端应用一起构建到静态资源中，运行时完全离线渲染，不会请求 `api.iconify.design` 等外部地址。

TenonAdmin 模板在此基础上额外做了两项内网优化（源码见 `web/src/lib/icons.ts`）：

1. **禁止未注册图标发外网请求**：启动时通过 `_api.setFetch(() => Promise.resolve(new Response('', { status: 404 })))` 拦截未命中的图标回退请求，防止内网环境长时间等待外网超时。
2. **首屏常用图标子集预打包**：执行 `npm run dev` 或 `npm run build` 前会自动运行 `npm run gen:icons`，扫描源码和 `web/scripts/icon-manifest.json`，生成常用图标子集 `src/assets/icons.generated.json` 并在首屏同步注册，既保证菜单瞬间渲染，又避免首屏加载整套图标库。如果在后端菜单种子中新增了图标，同步补充到 `web/scripts/icon-manifest.json` 即可。

::: warning 生产菜单不要依赖「在线」标签页
选择器的「在线」标签页允许手动输入未打包的 Iconify 名称临时使用。这类图标没有打进本地包，在内网或离线环境下无法显示，正式菜单请始终从已注册图标集或「本地」标签页中选择。
:::

## 文案覆盖与国际化

组件包本身不绑定任何国际化框架，默认显示英文文案。通过 `:labels` 传入自定义对象即可覆盖界面文字：

```vue
<IconPicker
  v-model="icon"
  :labels="{
    placeholder: '请选择图标',
    title: '选择图标',
    search: '搜索图标名称',
  }"
/>
```

支持覆盖的全部键名如下：

- `placeholder`：输入框占位提示
- `title`：弹窗标题
- `search`：搜索框占位提示
- `local`：「本地」标签页名称
- `online`：「在线」标签页名称
- `onlinePlaceholder`：在线输入框占位提示
- `use`：使用按钮文案
- `offlineHint`：离线状态提示文案
- `loading`：图标集加载中文案
- `empty`：无匹配结果提示
- `more`：省略提示文案，需包含 `{n}` 占位符，组件渲染时会自动替换为剩余数量

在 TenonAdmin 模板（`web/src/components/IconPicker/index.vue`）中，通过 `computed` 将 `vue-i18n` 文案映射到 `labels`，切换语言时即时生效；注意对带 `{n}` 占位符的 `more` 键原样透传 `'{n}'`，避免被 `vue-i18n` 提前消费：

```ts
const labels = computed(() => ({
  placeholder: props.placeholder || t('iconPicker.placeholder'),
  title: t('iconPicker.title'),
  search: t('iconPicker.search'),
  local: t('iconPicker.local'),
  online: t('iconPicker.online'),
  onlinePlaceholder: t('iconPicker.onlinePlaceholder'),
  use: t('iconPicker.use'),
  offlineHint: t('iconPicker.offlineHint'),
  loading: t('common.loading'),
  empty: t('iconPicker.empty'),
  more: t('iconPicker.more', { n: '{n}' }),
}))
```

## 验收检查与完整 API

接入完成后建议按以下三步验证：

1. 在菜单表单中选择一个内置图标保存，确认侧栏、表格和表单回显使用同一个字符串值且渲染一致。
2. 在 `src/assets/svg/` 下新增一个 `.svg` 文件并重启开发服务器，确认「本地」标签页中出现对应的 `local:<文件名>` 图标。
3. 在浏览器开发者工具中开启离线模式（Offline）并刷新，确认已注册图标和本地 SVG 都能正常显示。

关于图标在模板中的整体主题与布局接入，见[主题、图标与常用组件](/zh/frontend/appearance)；组件包完整的 Props（如 `collections`、`localIcons`、`cap`、`clearable`）与 `OfflineIcon` API 见 [tenon-naive-iconify-picker README](https://github.com/Tenon-Net/tenon-naive-iconify-picker/blob/main/README.zh-CN.md)。
