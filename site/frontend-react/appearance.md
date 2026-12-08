# Themes, Icons, and Built-In Components

Visual styling in `web-react/` is managed through CSS design tokens bridged into Ant Design's `ConfigProvider`. Icons combine a build-time subset with local offline lazy loading so the app never depends on external networks, and common admin interactions are packaged as ready-to-use shared components and hooks.

## Theme System and CSS Design Tokens

### Four-Layer Token Architecture

`web-react/src/styles/tokens.css` organizes all CSS custom properties into four layers:

- **Primitives**: fixed palette values such as the gray scale (`--color-gray-50` through `--color-gray-900`) and base colors that do not change in dark mode.
- **Role tokens**: semantic color variables such as `--color-bg-body`, `--color-bg-container`, `--color-text-primary`, `--color-text-secondary`, `--color-border`, `--color-fill`, `--color-primary`, and `--color-primary-light`. Light values are defined on `:root`, and dark overrides on `:root[data-theme="dark"]`.
- **Metrics**: font sizes, spacing, and border radii (such as `--radius-sm`, `--radius-md`, `--radius-lg`, and `--font-size-base`), independent of light or dark mode.
- **Shadows**: three elevation levels (`--shadow-1`, `--shadow-2`, `--shadow-3`) plus the shadow base color (`--color-shadow`), defined separately for light and dark themes.

::: tip Use only role tokens in business styles
Reference role tokens in custom CSS (for example, `color: var(--color-text-primary)` and `background: var(--color-bg-container)`) instead of primitive variables like `--color-gray-900`. Primitives do not invert in dark mode; using role tokens ensures light/dark switching and theme changes apply automatically.
:::

### Theme Scheme, Accent, Density, and Motion

All appearance preferences live in `web-react/src/stores/app.ts` and persist under the `app` key in `localStorage`:

- **Theme scheme (`themeScheme`)**: supports `'light'`, `'dark'`, and `'auto'` (default). In `'auto'` mode, a module-level `matchMedia('(prefers-color-scheme: dark)')` listener tracks OS theme changes in real time; `systemDark` reflects live device state and is not persisted. Read dark state via `useAppStore(isDark)` in components or `isDark(useAppStore.getState())` outside components.
- **Brand accent (`accent`)**: 7 preset candidates are defined in `web-react/src/theme/accents.ts` (default brand blue `#0052D4`). Changing the accent recomputes the primary color ramp through `derivePrimary()`.
- **Density (`density`)**: supports `'comfortable'` and `'compact'`. Switching to compact writes `data-density="compact"` onto `<html>` to tighten shell spacing (`styles/chrome.css`), adds Ant Design's `theme.compactAlgorithm` to the theme algorithms, and reduces table row height (`cellPaddingBlock`).
- **Site-wide grayscale (`grayscale`)**: handled by the standalone `useDocumentGrayscale()` hook (`src/theme/useDocumentGrayscale.ts`), which toggles the `data-gray` attribute on `<html>` paired with `filter: grayscale(1)` in `chrome.css`. Because it is outside `useAntdTheme`'s dependencies, toggling grayscale does not rebuild `ConfigProvider`.
- **Motion level (`motionMode`)**: supports `'standard'`, `'light'`, and `'off'`, configured in `src/styles/motion.css`. When the OS enables reduced motion (`prefers-reduced-motion`), it automatically resolves to `'off'`.

### Bridging CSS Variables to Ant Design

Ant Design's `ConfigProvider` takes a JavaScript `ThemeConfig` object rather than CSS variables. `web-react/src/theme/useAntdTheme.ts` and `antd-theme.ts` bridge the two:

1. Inside `useLayoutEffect`, update `data-theme` and `data-density` on `<html>` first (`useLayoutEffect` prevents the browser from painting a stale frame with the previous theme).
2. Call `buildAntdTheme()`, which reads CSS variables for the active theme via `getComputedStyle(document.documentElement)` and maps them onto Ant Design's `token` and `components` settings:
   - Numeric tokens (such as border radii and font sizes) are parsed into numbers via `num()`;
   - `defined()` strips empty strings, `undefined`, and `NaN` so shallow object spreading never overwrites Ant Design's default seed values;
   - The three fill states map to `colorFillTertiary` (rest), `colorFillSecondary` (hover), and `colorFill` (pressed) so buttons and inputs keep clear interaction feedback.
3. Read Ant Design's final resolved primary color via `theme.getDesignToken(next)` (in dark mode, `darkAlgorithm` further adjusts the primary color), then write it back into `--color-primary`, `--color-primary-hover`, `--color-primary-pressed`, and `--color-primary-light` so custom layout styles and Ant Design controls share the exact same primary color in both light and dark themes.

The product brand mark is rendered directly by `<TenonLogo />` from `/tenon-mark.png`; it does not go through icon registration and does not change with the selected accent color.

## Offline Icons and Usage

All icons in `web-react/` render offline through `@iconify/react/offline` without ever requesting `api.iconify.design`, making the app ready for air-gapped or intranet deployments.

### Build-Time Subset Generation and On-Demand Loading

To balance first-load bundle size against full icon availability, `web-react/` splits icon loading into two tiers:

1. **First-paint subset**: before `npm run dev` and `npm run build`, `npm run gen:icons` (`web-react/scripts/generate-icon-subset.mjs`) runs automatically. It scans source files under `src/` for `ph:`, `lucide:`, `ep:`, and `ant-design:` icon literals, combines them with the entries listed in `web-react/scripts/icon-manifest.json`, and writes a compact `src/assets/icons.generated.json`. At startup, `main.tsx` calls `setupIcons()` to register this subset synchronously so initial icons render immediately.
2. **Lazy-loaded full offline sets**: all four complete `@iconify-json/*` packages are bundled as separate lazy-loaded chunks. If a backend menu uses an icon outside the first-paint subset, `AppIcon` automatically calls `ensureIconLoaded(name)` to load the matching local offline package by prefix and re-renders once ready.

::: tip Adding seeded backend menu icons
When you add an icon name to backend menu seed data that does not appear literally in frontend source code, add it to `web-react/scripts/icon-manifest.json` so it gets included in the first-paint subset and renders without waiting for lazy loading when the sidebar opens.
:::

### Using `<AppIcon>` and Local SVGs

Render icons consistently through `web-react/src/components/AppIcon.tsx`:

```tsx
import { AppIcon } from '@/components/AppIcon'

<AppIcon icon="ph:house-duotone" />
<AppIcon icon="lucide:settings" size={20} />
<AppIcon icon="local:star" size={18} />
```

- `icon` uses the `prefix:name` format (such as `ph:folder-duotone`), with a default size of `18`.
- When `icon` is empty or omitted, it falls back to `ph:dot-outline-duotone` (customizable via the `fallback` prop, such as `ph:folder-duotone` for directory nodes).
- **Custom local SVGs**: drop `.svg` files into `web-react/src/assets/svg/`. `src/lib/icons.ts` automatically loads and registers them at module load as `local:<filename>` (for example, `star.svg` becomes `local:star`).

### Using `<IconPicker>`

`web-react/src/components/IconPicker.tsx` is a fully offline controlled icon picker that works directly inside Ant Design's `Form.Item`:

```tsx
<Form.Item name="icon" label="Menu Icon">
  <IconPicker />
</Form.Item>
```

- Values use the `prefix:name` or `local:name` format, with an empty string representing no selection.
- Includes five tabs—Phosphor (default), Lucide, Element Plus, Ant Design, and local SVGs—with keyword search and a 300-icon per-page rendering cap to keep browsing responsive.

## Built-In Components and Hooks Reference

`web-react/src/components/` and `web-react/src/hooks/` cover common admin UI patterns. Reuse these components when building new pages instead of re-wrapping underlying libraries directly. Full prop details are also documented in `web-react/COMPONENTS.md`.

### Tables and Page Containers

| Component / Hook | Path | Use Cases and Key Usage |
|---|---|---|
| `DataTable` | `components/DataTable` | Standard paginated list views (wraps `@ant-design/pro-components` and isolates its API). Accepts `columns`, `fetcher` (returning `{ items, total }`), `toolbar`, `persistKey` (column settings persistence, recommended format `{module}-{page}`), `rowSelection`, `params` (resets to page 1 when external filters change), `onRowClick`, and `activeRowKey`. Pass `search={false}` when no search columns exist; `ref` exposes `reload()`. |
| `TreeTable` | `components/TreeTable.tsx` | Static tree tables without pagination (such as organizations and menus). Accepts `data` built with `buildTree`, with controlled `expandedRowKeys` and `onExpandedRowKeysChange`. |
| `FormContainer` | `components/FormContainer.tsx` | Modal / Drawer dual-mode form container that follows the global `app.formStyle` preference by default (or accepts an explicit `variant`). Prevents closing when `onConfirm` returns `false` or throws, and locks buttons and mask dismissal while submitting. |
| `DetailPage` | `components/DetailPage.tsx` | Unified shell for detail views, providing a back button, title, action area, and loading state; pairs with `views/**/detail.tsx` convention routes. |

### Permissions, Status, and Common Controls

| Component | Path | Use Cases and Key Usage |
|---|---|---|
| `Can` | `components/Can.tsx` | Button- or section-level permission gate accepting `code` (single string or array) and `every` (OR by default, `true` for AND); returns `null` when unauthorized. |
| `StatusSwitch` | `components/StatusSwitch.tsx` | Inline table enable/disable switch using server-confirmed updates: invokes `onChange` only after the request succeeds and keeps the previous value on failure. Supports `confirm` prompts and permission-based `disabled` state. |
| `DictSelect` | `components/DictSelect.tsx` | Dictionary dropdown selector; pass `typeCode` to fetch, cache, and deduplicate entries through `stores/dict`, automatically filters disabled items, and forwards Ant Design `Select` props. |
| `DictTag` | `components/DictTag.tsx` | Translates dictionary values into colored tags in table columns via `typeCode`, `value`, and optional `typeMap`; renders `—` for empty values and falls back to the raw value without flicker on misses. |
| `OrgTreeSelect` | `components/OrgTreeSelect.tsx` | Organization tree selector supporting `excludeSubtreeOf` to exclude the current node and its descendants (preventing cycles when choosing a parent org); forwards Ant Design `TreeSelect` props. |
| `ApiSelect` | `components/ApiSelect.tsx` | Generic remote-search dropdown base with debouncing (300ms default), race-condition guards, and `reloadOn` reactive refreshes. |
| `UserSelect` | `components/UserSelect.tsx` | User dropdown built on `ApiSelect`, supporting `orgId` filtering and displaying `Name (Account)`. |
| `UserPicker` | `components/UserPicker.tsx` | Three-column user picker modal (org tree on the left, user list in the middle, selected users on the right); open via `ref.current.open(ids)` with initial selection support. |
| `FileUpload` | `components/FileUpload.tsx` | Wraps Ant Design `Upload` with both direct uploads and `chunked` multipart uploads (resumable uploads and instant deduplication), attaching auth headers and unified error feedback automatically. |
| `ImageUpload` | `components/ImageUpload` | Image card wall and circular avatar uploader with a zero-dependency Canvas crop modal, lightbox preview, and drag/button reordering; wired into personal profile and user form avatars. |
| `CopyText` / `SensitiveText` | `components/CopyText`, `components/SensitiveText` | Inline copy helper and permission-gated masked-text component supporting audited async reveal, category-based local masking, and row-reuse stale guards. |
| `RegionCascader` | `components/RegionCascader` | Administrative region cascader that dynamically loads the standalone offline `@vant/area-data` chunk on first mount, supporting 1/2/3-level depth and code/name search. |
| `PasswordStrength` | `components/PasswordStrength.tsx` | Password strength bar and dynamic rule checklist that fetches backend password policy and displays weak/medium/strong feedback in real time. |

### Rich Content, Import/Export, and Specialized Components

| Component | Path | Use Cases and Key Usage |
|---|---|---|
| `MarkdownEditor` / `MarkdownView` | `components/MarkdownEditor.tsx`, `components/MarkdownView.tsx` | Markdown editing and read-only rendering for announcements and docs; follows light/dark themes, disables external-network extensions, and enables XSS sanitization at entry. |
| `RichTextEditor` / `RichTextView` | `components/RichTextEditor` | Offline TipTap 3 WYSIWYG rich-text editor and read-only viewer supporting picker/paste/drop signed-URL image uploads, safe link validation, and XSS sanitization. |
| `Chart` | `components/Chart.tsx` | Lightweight ECharts wrapper that recreates chart instances automatically on light/dark or accent changes; chart types are registered on demand in `src/lib/echarts.ts`. |
| `CodeBlock` | `components/CodeBlock.tsx` | Read-only syntax highlighting and one-click copy for code and JSON, styled for both light and dark modes (`styles/code.css`). |
| `AppIcon` / `IconPicker` | `components/AppIcon.tsx`, `components/IconPicker.tsx` | Site-wide offline icon rendering and menu icon picker modal. |
| `CronEditor` | `components/CronEditor` | Visual Cron editor for scheduled jobs that handles day-of-month vs. day-of-week mutual exclusion and previews upcoming run times via a debounced backend call. |
| `ImportWizard` | `components/ImportWizard.tsx` | Four-step Excel import wizard (upload → column mapping → editable preview and inline fixes → import summary) with duplicate warnings and cell-level error highlights. |
| `ExportColumnsModal` | `components/ExportColumnsModal.tsx` | Column-selection modal for Excel exports that downloads files using the selected columns and active query filters. |

### Image Upload and Rich Text Notes

`ImageUpload`, `RichTextEditor`, and `RichTextView` ship with offline asset handling and XSS protection built in. Follow four integration boundaries when wiring them into pages:

- **Offline and SVG blocking**: The Canvas crop modal and TipTap 3 editor require zero external CDNs, and uploads reject `.svg` files by default.
- **Signed URLs instead of inline base64**: Picker, paste, and drag-and-drop image uploads go through `fileApi.upload` to embed signed `viewUrl` links (never inline base64), and empty paragraphs normalize to `''`.
- **Always render through `RichTextView`**: Render stored HTML with `RichTextView` (DOMPurify plus an allowlist DOM-tree sanitizer) rather than raw `dangerouslySetInnerHTML`. Keep Markdown announcements on `MarkdownEditor` / `MarkdownView`.
- **Avatar mode and KeepAlive cleanup**: `ImageUpload` defaults to `image/png` Canvas output to satisfy backend upload allowlists, supports circular avatar forms via `shape="circle"`, and cleans up crop state on `KeepAliveOutlet` deactivation or window resize.
- **Sensitive copy, reveal, and offline region picker**: `SensitiveText` blocks copying while masked and validates row identity across async reveals and auto-hide timers to prevent recycled table rows from flashing stale plaintext; `RegionCascader` loads offline area data on demand to avoid bloating the initial bundle in air-gapped environments.

### Common Custom Hooks

| Hook | Path | Use Cases and Key Usage |
|---|---|---|
| `useConfirm` | `hooks/useConfirm.ts` | Confirmation dialog and toast helper built on `App.useApp()`, returning `{ ask, confirm, run }`. `confirm` locks both confirm and cancel buttons during async execution to prevent accidental dismissal. |
| `useBatchDelete` | `hooks/useBatchDelete.ts` | Encapsulates table batch deletion, returning `{ selectedKeys, setSelectedKeys, hasSelection, run }` to bind directly to `DataTable`'s `rowSelection`; clears selection and reloads the list on success. |
| `useHasPerm` | `stores/auth.ts` | Returns a permission predicate `(code: string) => boolean` for table action columns, dropdown menus, and disabled button states. |
| `useCachedPageActive` | `layouts/CachedPageActive.tsx` | Reports whether a page cached by `KeepAliveOutlet` is currently active so you can pause polling or animations when the tab is inactive. |

## Appearance Verification Checklist

After adjusting theme tokens, adding icons, or customizing shared components, verify these four items:

- Inspect pages in light mode, dark mode, and compact density to confirm custom CSS and Ant Design controls match in primary color, borders, and text contrast.
- Toggle site-wide grayscale on and off and confirm it affects only visual presentation without resetting form inputs or remounting component state.
- After adding a static icon, run `npm run dev` or `npm run build` and verify the icon appears in `icons.generated.json`; test a backend-configured menu icon while offline to confirm it loads from a local chunk.
- Refresh the browser and confirm theme scheme, accent color, density, and grayscale preferences persist.
