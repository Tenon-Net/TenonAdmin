# Theme, Icons & Built-in Components

The Vue template's appearance is driven by CSS custom properties and an offline icon setup, supporting light/dark themes, accent colors, and UI density without making any external network requests in air-gapped deployments. It also includes a collection of ready-to-use shared business components.

## Theme System and CSS Variables

Visual tokens live in `web/src/styles/tokens.css` across four layers:

- **Primitives**: gray scale (`--color-gray-50` through `900`), brand base color, and semantic base colors. These values are fixed and do not flip with light/dark mode.
- **Semantic role tokens**: `--color-bg-*`, `--color-text-*`, `--color-border*`, `--color-fill*`, `--color-primary*`, `--color-mask`. Light values live on `:root`, and dark overrides live on `:root[data-theme="dark"]`.
- **Metrics**: font sizes, spacing, and border radii, independent of color scheme.
- **Shadows**: defined separately for light and dark themes, using deeper shadows on dark backgrounds to preserve visual hierarchy.

**Use only semantic role tokens when writing business CSS.** Avoid hardcoded hex colors and fixed gray-scale primitives:

```css
.notice-banner {
  padding: 12px 16px;
  border: 1px solid var(--color-primary);
  border-radius: var(--radius-md);
  background: var(--color-primary-light);
  color: var(--color-text-secondary);
}
```

Using role tokens ensures cards, borders, and text contrast adapt automatically whenever the user switches to dark mode or changes the accent color—without maintaining a second stylesheet for dark mode.

### Color Scheme, Accent, and Density

All appearance preferences live in `web/src/stores/app.ts` and persist to `localStorage`:

- **Color scheme (`themeScheme`)**: supports `'auto'` (default), `'light'`, and `'dark'`. In `'auto'` mode, VueUse's `usePreferredDark` tracks the OS preference automatically. Clicking the header toggle (`toggleDark()`) or calling `setThemeScheme()` switches to an explicit light or dark mode and persists it.
- **Accent color (`accent`)**: 7 built-in presets defined in `web/src/theme/accents.ts` (default `#0052D4`). Hover, pressed, and light-tint variants do not need to be written manually—`web/src/theme/mix.ts` computes them for the active background. In dark mode, the accent is lightened slightly first so darker hues do not look muddy against dark surfaces.
- **UI density (`density`)**: supports `'comfortable'` and `'compact'`, synced to `data-density` on `<html>` to adjust table row height and card padding.

### Syncing with Naive UI Themes

Naive UI components accept theme configuration via a `GlobalThemeOverrides` object rather than reading CSS variables directly. `web/src/composables/useTheme.ts` watches `isDark`, `accent`, and `density` and coordinates three steps:

1. Updates `data-theme` and `data-density` on `<html>`, and writes derived `--color-primary*` tokens back onto the root element.
2. Calls `buildThemeOverrides()` (`web/src/theme/naive-theme.ts`), reading the same CSS variables via `getComputedStyle` and mapping them into Naive UI's `themeOverrides`.
3. Passes the result into `<n-config-provider :theme="naiveTheme" :theme-overrides="overrides">` in `web/src/App.vue`.

Hand-written CSS and Naive UI components therefore always stay on the exact same palette. For the full token listing and mapping table, see [`web/DESIGN.md`](https://github.com/Tenon-Net/TenonAdmin/blob/main/web/DESIGN.md).

::: tip Brand mark vs. menu icons
The brand logo in the sidebar and login screen is rendered directly from `/tenon-mark.png` by `TenonLogo.vue`. It bypasses the icon registration pipeline and does not change color when the user switches accents.
:::

## Offline Icons and Local SVGs

The icon setup is built for air-gapped and intranet deployments. Rendering registered icons and local SVGs reads only bundled local assets and never sends requests to external hosts such as `api.iconify.design`.

### Startup Initialization

`web/src/main.ts` calls `setupIcons()` (`web/src/lib/icons.ts`) once before mounting the app, performing three tasks in order:

1. **Block external requests**: intercepts unregistered icon misses via `@iconify/vue`'s `_api.setFetch` so air-gapped environments never experience external timeouts or console errors.
2. **Synchronously register the common subset**: loads `src/assets/icons.generated.json` synchronously for first-paint and built-in menu icons without waiting for async chunks. `npm run dev` and `npm run build` automatically run the `gen:icons` script to refresh this subset; when adding menu icons in backend seed data, add them to `web/scripts/icon-manifest.json` as well.
3. **Register full offline icon sets and local SVGs**: registers four lazy-loaded collections—`lucide` (Lucide, default set), `ph` (Phosphor), `ep` (Element Plus), and `ant-design` (Ant Design)—and automatically scans `web/src/assets/svg/*.svg` as `local:<filename>`.

### Using Icons in Components

Render icons consistently across the app with `AppIcon` (`web/src/components/AppIcon.vue`):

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

- Pass `icon` in `prefix:name` format, or `local:filename` for local SVGs.
- Default size is `18`.
- When `icon` is empty, `AppIcon` falls back to `lucide:dot`; sidebar directory nodes without an icon fall back to `lucide:folder` (defined in `web/src/composables/useLayoutMenu.ts`).

For interactive icon selection in forms (such as the icon field in menu management), use `@/components/IconPicker/index.vue`. For adding icon sets, local SVG details, and standalone usage, see [IconPicker](/components/icon-picker).

## Built-in Business Components Quick Reference

Beyond `ProTable` and `IconPicker` (split into standalone npm packages), the `web/` template ships a set of reusable business components and composables under `src/components/` and `src/composables/`.

### Shared Business Components

| Component | Path | Purpose |
| --- | --- | --- |
| `FormContainer` | `src/components/FormContainer` | Unified modal/drawer form wrapper with confirm-button loading state and close handling; mode can be switched globally in the settings drawer |
| `StatusSwitch` | `src/components/StatusSwitch` | Inline enable/disable table switch supporting confirmation dialogs, pessimistic updates, and automatic rollback on failure |
| `DictSelect` | `src/components/DictSelect` | Dictionary dropdown select; forwards all `n-select` props |
| `DictTag` | `src/components/DictTag` | Dictionary label lookup and semantic-color tag for table cells |
| `OrgTreeSelect` | `src/components/OrgTreeSelect` | Organization tree select; supports `excludeSubtreeOf` to exclude a node's own subtree and prevent cycles |
| `ApiSelect` | `src/components/ApiSelect` | Reusable remote-search dropdown base with debouncing, loading state, and race-condition handling |
| `UserSelect` | `src/components/UserSelect` | User picker built on `ApiSelect`, supporting department filtering and displaying `Name (Account)` |
| `FileUpload` | `src/components/FileUpload` | File uploader that attaches auth headers automatically; enabling `chunked` adds chunked upload, resume, and instant upload |
| `ImageUpload` | `src/components/ImageUpload` | Image card wall and circular avatar uploader with built-in zero-dependency Canvas cropping, lightbox preview, and drag/button reordering |
| `CopyText` / `SensitiveText` | `src/components/CopyText`, `src/components/SensitiveText` | Inline copy helper and permission-gated masked-text control with audited async reveal and local mask toggling |
| `RegionCascader` | `src/components/RegionCascader` | Administrative region cascader that lazy-loads the offline `@vant/area-data` chunk on first mount and searches by Chinese name or 6-digit code |
| `PasswordStrength` | `src/components/PasswordStrength` | Password strength meter and dynamic policy rule checklist loaded from active backend password policy |
| `ImportWizard` | `src/components/ImportWizard` | Four-step Excel import wizard (upload, column mapping, inline error-fix preview, submit results) |
| `ExportColumnsModal` | `src/components/ExportColumnsModal` | Custom export column picker modal that triggers downloads using current `ProTable` filters |
| `DetailPage` | `src/components/DetailPage` | Standard detail-page shell providing back button, title bar, action slot, and body slot |
| `MarkdownEditor` / `MarkdownView` | `src/components/MarkdownEditor` | Markdown editor and read-only renderer that automatically follow light/dark theme |
| `RichTextEditor` / `RichTextView` | `src/components/RichTextEditor` | Offline TipTap 3 WYSIWYG rich-text editor and read-only viewer with built-in image upload and XSS sanitization |
| `Chart` | `src/components/Chart` | ECharts wrappers (`BaseChart`, `LineChart`, `PieChart`) with automatic theme-color and container-resize support |
| `CodeBlock` | `src/components/CodeBlock` | Read-only syntax-highlighted code and JSON viewer with built-in copy button and word wrap |
| `CronEditor` | `src/components/CronEditor` | Visual 6-field Cron expression editor with upcoming trigger-time preview |

### Common Composables

| Composable | Path | Purpose |
| --- | --- | --- |
| `useConfirm` | `src/composables/useConfirm.ts` | Provides `ask`, `confirm`, and `run` helpers for confirmation dialogs, double-click loading protection, and success/error toasts |
| `useTabTitle` | `src/composables/useTabTitle.ts` | Updates the active tab title on standalone detail routes to the concrete record name without flickering on reload |
| `useDictOptions` | `src/stores/dict.ts` | Fetches dictionary options by dictionary type code with built-in caching and in-flight deduplication |

Detailed props and usage examples for each built-in component live in its directory `README.md` and in [`web/COMPONENTS.md`](https://github.com/Tenon-Net/TenonAdmin/blob/main/web/COMPONENTS.md).

For the standalone `ProTable` and `IconPicker` npm packages, see [Vue Standalone Component Packages](/components/).

### Image Upload and Rich Text Notes

`ImageUpload`, `RichTextEditor`, and `RichTextView` are built for air-gapped deployments and strict XSS safety. Keep four usage boundaries in mind:

- **Offline and SVG rejection**: Both the Canvas cropper and TipTap 3 rich-text editor run locally with zero external CDN requests, and image uploads reject `.svg` files by default.
- **Signed URLs instead of inline base64**: Selecting, pasting, or dropping images in `RichTextEditor` uploads through `fileApi.upload` and inserts signed `viewUrl` links rather than inline base64 blobs.
- **Always render via `RichTextView`**: Display stored HTML only through `RichTextView` (backed by DOMPurify plus an allowlist DOM-tree sanitizer) rather than raw `v-html`. Keep announcements on `MarkdownEditor` / `MarkdownView`.
- **Canvas cropping and KeepAlive cleanup**: `ImageUpload` crops via HTML5 Canvas with `image/png` output by default (matching backend extension rules), supports lightbox navigation and drag/button reordering, and clamps or resets transient crop state on KeepAlive deactivation and resize.
- **Sensitive copy, reveal, and offline region picker**: `SensitiveText` disables copying while masked so mask placeholders never hit the clipboard, and pairs async reveals with a row-identity guard and auto-hide timer; `RegionCascader` loads offline region data via dynamic `import()` and supports 1/2/3-level depth clipping plus `changeOnSelect`.

## Verification Checklist

1. **Theme switching**: in the settings drawer, cycle through light mode, dark mode, accent presets, and compact density; verify custom-styled regions match Naive UI buttons and modals, and that text and borders stay legible in dark mode.
2. **Reload persistence**: reload the page and confirm manually chosen color scheme, accent, and density stay intact.
3. **Offline rendering**: enable Offline mode in browser DevTools and reload; confirm navigation menu icons, table icons, and newly added local SVGs render cleanly with no requests to external icon domains in the Network panel.
