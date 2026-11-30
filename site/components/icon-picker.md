# IconPicker

`IconPicker` (`tenon-naive-iconify-picker`) is an offline-first icon picker and renderer for Vue 3 + Naive UI, built on [Iconify](https://iconify.design). It unifies multiple Iconify collections and local SVGs into a single string value and renders registered icons directly from bundled application assets without external network access.

<div style="display:flex;gap:.5rem;flex-wrap:wrap;margin:1rem 0">
  <a href="https://www.npmjs.com/package/tenon-naive-iconify-picker"><img src="https://img.shields.io/npm/v/tenon-naive-iconify-picker?color=cb3837&logo=npm" alt="npm"></a>
  <a href="https://github.com/Tenon-Net/tenon-naive-iconify-picker"><img src="https://img.shields.io/github/stars/Tenon-Net/tenon-naive-iconify-picker?logo=github" alt="GitHub"></a>
</div>

## Installation and Environment Requirements

TenonAdmin's `web/` template comes with this package pre-installed along with i18n and startup wrappers, ready to use out of the box. To install it in another Vue 3 + Naive UI project:

```bash
npm i tenon-naive-iconify-picker
```

Environment and dependency requirements:

- **Peer dependencies**: `vue ^3.3`, `naive-ui ^2.34`, `@iconify/vue ^4 || ^5`.
- **Styles**: injected automatically by the package—no manual CSS import required.
- **Mount position**: place the picker inside Naive UI's `<n-config-provider>` so it inherits light/dark themes and accent tokens properly.
- **Runtime environment**: relies on browser APIs and renders on the client side only.

## Value Format and Basic Usage

Both the picker and renderer share a single-string contract, so database columns and form fields only store one string:

| Source | Format | Examples |
| --- | --- | --- |
| Iconify collection | `prefix:icon-name` | `lucide:home`, `ph:house-duotone`, `ep:setting`, `ant-design:home-outlined` |
| Local custom SVG | `local:filename` | `local:star` (maps to `src/assets/svg/star.svg`) |

### Using in the TenonAdmin Template

The template provides two lightweight wrappers under `web/src/`:

- `@/components/IconPicker/index.vue`: reuses the globally registered icon collections and wires in `vue-i18n` labels automatically.
- `@/components/AppIcon.vue`: renders the common icon subset synchronously and delegates all other icons and local SVGs to the package's `OfflineIcon`.

Picking an icon in a form and rendering it in a table or view looks like this (see `web/src/views/system/menu/index.vue`):

```vue
<script setup lang="ts">
import { ref } from 'vue'
import IconPicker from '@/components/IconPicker/index.vue'
import AppIcon from '@/components/AppIcon.vue'

const icon = ref('lucide:layout-dashboard')
</script>

<template>
  <!-- Pick an icon in a form -->
  <IconPicker v-model="icon" />

  <!-- Render the icon in a page or table column -->
  <AppIcon :icon="icon" :size="18" />
</template>
```

### Using in a Standalone Project

In standalone projects, import `IconPicker` and `OfflineIcon` directly from the package:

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

## Registering Built-in Icon Sets

Without any manual registration, the package includes and enables the `lucide` collection by default so it works immediately after installation. To enable multiple collections or choose a default tab, register them once at startup (for example, in `main.ts`).

### Standalone Registration Example

```ts
import { setupIconPicker } from 'tenon-naive-iconify-picker'

setupIconPicker({
  collections: [
    { prefix: 'lucide', name: 'Lucide', loader: () => import('@iconify-json/lucide/icons.json').then((m) => m.default) },
    { prefix: 'ph', name: 'Phosphor', loader: () => import('@iconify-json/ph/icons.json').then((m) => m.default) },
  ],
  preloadPrefix: 'lucide', // Preload the default collection at startup so the picker opens immediately
})
```

### Registration in the TenonAdmin Template

In `web/src/lib/icons.ts`, `setupIcons()` registers four collections through `registerCollections`, with `lucide` first as the default open tab in the picker:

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

To add or remove an icon collection:

1. Find the collection's `prefix` on [icon-sets.iconify.design](https://icon-sets.iconify.design).
2. Run `npm i -D @iconify-json/<prefix>` to install its data package (or uninstall it when removing).
3. Add or remove the matching `{ prefix, name, loader }` entry in `collections`.

Each collection is bundled into its own lazy-loaded chunk and loaded only when the user opens its tab or renders an icon from it for the first time. Because large sets add noticeable bundle size (for example, Phosphor is ~946 KB gzipped and Lucide is ~85 KB gzipped), register only the sets your project actually uses.

## Adding Local SVG Icons

Custom designer SVGs can be registered as local icons. Use Vite's `import.meta.glob` to load raw SVG strings in bulk and pass them to `registerLocalIcons`:

```ts
import { registerLocalIcons } from 'tenon-naive-iconify-picker'

registerLocalIcons(
  import.meta.glob('/src/assets/svg/*.svg', { query: '?raw', import: 'default', eager: true }) as Record<string, string>,
)
```

- The filename without `.svg` becomes the icon name—for example, `src/assets/svg/star.svg` registers as `local:star`.
- In the TenonAdmin template, `setupIcons()` scans `web/src/assets/svg/*.svg` automatically. Drop a new SVG into that directory and restart the dev server to see it in the picker's "Local" tab.

## Offline and Air-Gapped Environments

All registered Iconify collections and local SVGs are bundled into your app's static assets and render completely offline without contacting `api.iconify.design` or any other external host.

The TenonAdmin template adds two extra optimizations for intranet deployments (see `web/src/lib/icons.ts`):

1. **Block external fallback requests for unregistered icons**: at startup, `_api.setFetch(() => Promise.resolve(new Response('', { status: 404 })))` intercepts misses so air-gapped environments never wait on external network timeouts.
2. **Pre-bundle the common first-paint icon subset**: `npm run dev` and `npm run build` automatically run `npm run gen:icons`, scanning source files and `web/scripts/icon-manifest.json` to generate `src/assets/icons.generated.json` and register it synchronously on startup. Menus render immediately without loading a full icon set upfront. If you add new icons in backend menu seed data, list them in `web/scripts/icon-manifest.json` as well.

::: warning Do not rely on the "Online" tab for production menus
The picker's "Online" tab lets you enter an unregistered Iconify name manually for temporary use. Those icons are not bundled locally and will fail to render in offline or air-gapped environments. For production menus, always pick from registered icon sets or the "Local" tab.
:::

## Label Overrides and Internationalization

The package has no dependency on any i18n library and displays English labels by default. Pass a custom `:labels` object to override UI text:

```vue
<IconPicker
  v-model="icon"
  :labels="{
    placeholder: 'Select an icon',
    title: 'Pick Icon',
    search: 'Search icon names',
  }"
/>
```

All supported label keys:

- `placeholder`: input placeholder text
- `title`: modal title
- `search`: search input placeholder
- `local`: "Local" tab label
- `online`: "Online" tab label
- `onlinePlaceholder`: online-input placeholder
- `use`: "Use" button label
- `offlineHint`: offline-mode hint text
- `loading`: collection loading text
- `empty`: empty search result message
- `more`: overflow notice; must include the `{n}` placeholder, which the component replaces with the remaining count at render time

In the TenonAdmin template (`web/src/components/IconPicker/index.vue`), a `computed` maps `vue-i18n` messages into `labels` so copy updates immediately on locale switch. Pass `'{n}'` literally for `more` so `vue-i18n` does not consume the placeholder early:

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

## Verification and Full API

Verify integration with three quick checks:

1. Pick a built-in icon in the menu form and save; confirm the sidebar, table, and form all display the same stored string consistently.
2. Add an `.svg` file under `src/assets/svg/` and restart the dev server; confirm `local:<filename>` appears in the "Local" tab.
3. Switch browser DevTools to Offline mode and reload; confirm registered icons and local SVGs still render cleanly.

For how icons integrate with the template's theme and layout, see [Theme, Icons & Built-in Components](/frontend/appearance). For the complete props reference (`collections`, `localIcons`, `cap`, `clearable`, and more) and `OfflineIcon` API, see the [tenon-naive-iconify-picker README](https://github.com/Tenon-Net/tenon-naive-iconify-picker/blob/main/README.zh-CN.md).
