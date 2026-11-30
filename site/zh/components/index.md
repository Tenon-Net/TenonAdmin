# Vue 独立组件包概览

TenonAdmin 将 Vue 模板（Vue 3 + Naive UI）中通用度最高的两个组件拆分为独立 npm 包：列表页使用的 `ProTable` 和图标选择与渲染使用的 `IconPicker`。这两个包在 `web/` 模板里已经预装并配置好，也可以直接通过 `npm install` 安装到任何 Vue 3 + Naive UI 项目中独立使用。

::: tip 使用 React 模板的读者看这里
当前目录收录的两个 npm 包均面向 **Vue 3 + Naive UI**。如果你的项目基于 **React + Ant Design 模板（`web-react/`）**，请使用模板自带的 `DataTable`、图标方案与共享业务组件，详见 [React 外观与通用组件](/zh/frontend-react/appearance) 与 [开发 React 业务页面](/zh/guide/frontend-page-react)。
:::

## 组件包清单

| npm 包名 | 核心用途 | 文档入口 |
| --- | --- | --- |
| [`tenon-naive-pro-table`](/zh/components/pro-table) | 列驱动表格：一份 `columns` 同时生成数据列、搜索栏和列设置面板，通过 `fetcher` 对接任意分页接口，也支持静态树表 | [查看 ProTable 文档](/zh/components/pro-table) |
| [`tenon-naive-iconify-picker`](/zh/components/icon-picker) | 离线优先图标选择器与渲染器：基于 Iconify，支持多套离线图标库和本地 SVG，统一使用单字符串值 | [查看 IconPicker 文档](/zh/components/icon-picker) |

## 按需求选型

- **开发分页列表、搜索表单、排序、列设置、主从分栏或树形表格**：查看 [ProTable 列驱动表格](/zh/components/pro-table)。
- **开发菜单图标选择、全站离线图标渲染或接入本地 SVG**：查看 [IconPicker 图标选择器](/zh/components/icon-picker)。
- **查找模板内置的其他业务组件**（如 `FormContainer`、`StatusSwitch`、`DictSelect`、`OrgTreeSelect`、`FileUpload`、`useConfirm` 等）：查看 [主题、图标与常用组件](/zh/frontend/appearance)。

两个组件包都已发布到 npm，每个包完整的 Props、事件和插槽清单以对应 GitHub 仓库的 README 为准；站内文档重点说明它们在 TenonAdmin 模板中的接入方式、配置技巧和常见注意事项。
