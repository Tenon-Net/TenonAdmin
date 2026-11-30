# Vue Standalone Component Packages

TenonAdmin splits the two most reusable components from its Vue template (Vue 3 + Naive UI) into standalone npm packages: `ProTable` for list pages and `IconPicker` for icon selection and rendering. Both packages are pre-installed and configured in the `web/` template, and can also be installed via `npm install` into any Vue 3 + Naive UI project.

::: tip For React template users
Both npm packages listed here target **Vue 3 + Naive UI**. If your project uses the **React + Ant Design template (`web-react/`)**, use the template's built-in `DataTable`, icon setup, and shared business components instead—see [React Appearance & Shared Components](/frontend-react/appearance) and [Building a React Business Page](/guide/frontend-page-react).
:::

## Package List

| npm Package | Primary Purpose | Docs |
| --- | --- | --- |
| [`tenon-naive-pro-table`](/components/pro-table) | Column-driven table: a single `columns` array generates data columns, the search bar, and the column settings panel; `fetcher` adapts to any paginated API, and static tree tables are also supported | [View ProTable docs](/components/pro-table) |
| [`tenon-naive-iconify-picker`](/components/icon-picker) | Offline-first icon picker and renderer built on Iconify, supporting multiple offline icon sets and local SVGs with a single string value | [View IconPicker docs](/components/icon-picker) |

## Choosing by Use Case

- **Building paginated lists, search forms, sorting, column settings, master-detail views, or tree tables**: see [ProTable](/components/pro-table).
- **Building menu icon selection, site-wide offline icon rendering, or local SVG integration**: see [IconPicker](/components/icon-picker).
- **Looking for other built-in template business components** (`FormContainer`, `StatusSwitch`, `DictSelect`, `OrgTreeSelect`, `FileUpload`, `useConfirm`, and more): see [Theme, Icons & Built-in Components](/frontend/appearance).

Both packages are published on npm. Each package's GitHub repository README is the authoritative reference for its complete props, events, and slots; the documentation here focuses on integrating them into the TenonAdmin template, configuration patterns, and common gotchas.
