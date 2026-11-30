# 选择前端模板

TenonAdmin 提供 Vue 和 React 两套前端管理端模板，它们连接同一个后端接口，使用相同的权限和数据约定。你只需要根据团队熟悉的技术栈任选一套，完全不必同时安装或部署两套前端。

## 两套模板对比

两套模板都通过 `npm run gen:api` 从后端的 `/openapi/v1.json` 自动生成接口类型，但页面组件、状态管理和代码组织各自独立、互不引用。本地开发时默认端口不同，如果你想直观对比效果，也可以同时启动。

| 对比项 | Vue 模板 | React 模板 |
|---|---|---|
| 源码目录 | `web/` | `web-react/` |
| 核心技术栈 | Vue 3 + Naive UI | React 19 + Ant Design |
| 状态管理 | Pinia | Zustand |
| 表格封装 | ProTable | DataTable |
| 本地开发端口 | `5175` | `5174` |

下面是两套模板连接同一个后端后的「用户管理」页面效果。左侧为功能菜单，中间为筛选区与数据列表，上方为新增、导入和导出操作，权限控制逻辑完全一致（点击图片可查看大图）：

[![Vue + Naive UI 用户管理页面](/screenshots/vue-admin.png)](/screenshots/vue-admin.png)

[![React + Ant Design 用户管理页面](/screenshots/react-admin.png)](/screenshots/react-admin.png)

## 怎么选

选择前端模板主要看团队现有的技术栈和组件积累：

- 熟悉 Vue 3 或已有 Naive UI 经验的团队，选择 `web/`。
- 熟悉 React 19 或习惯 Ant Design 组件生态的团队，选择 `web-react/`。

如果团队没有明显偏好，可以先用[快速开始](/zh/guide/getting-started)把其中一套跑起来，再通过在线预览或本地启动另一套对比体验。前端选择不会影响后端的接口设计、角色权限和数据隔离机制。

由于两套模板完全独立，选定后只需安装所选目录的依赖、构建和部署该模板即可，另一个目录可以忽略或删除。

## 把模板拿到自己项目的两种方式

如果你想在仓库里直接体验运行效果，参考[快速开始](/zh/guide/getting-started)。准备基于模板启动自己的业务项目时，有两种常见获取方式：

### 方式一：用 degit 拉一份独立快照

适合希望完全独立维护前端代码、不需要保留上游 Git 提交历史的项目。按所选模板执行其中一条命令：

::: code-group

```bash [Vue（web/）]
npx degit Tenon-Net/TenonAdmin/web my-web
```

```bash [React（web-react/）]
npx degit Tenon-Net/TenonAdmin/web-react my-web
```

:::

拉下来的目录就是一个干净的新项目，可直接 `git init` 纳入你自己的代码仓库。缺点是不带上游历史记录，后续需要跟进官方修复或新页面时，需对照变更手动迁移。

### 方式二：Fork 仓库并定期同步上游

适合希望持续跟进 TenonAdmin 前端新功能和安全修复的团队。通过 Fork 保留完整 Git 历史后，可以定期合并上游分支的更新，具体操作流程和冲突规避建议见[同步上游更新（Fork）](/zh/guide/sync-fork)。

无论选择哪种方式，升级时都要确保前端模板与后端 `TenonAdmin` NuGet 包的版本配套。

## 下一步

选好模板后，可以按自己的分工进入对应指南：

- **只做前端页面**：先看 [Vue 单页快速上手](/zh/frontend/getting-started)或 [React 单页快速上手](/zh/frontend-react/getting-started)，熟悉目录结构、请求层、路由和权限。
- **全栈开发业务模块**：先跟着[开发后端模块](/zh/guide/business-module)写出后端接口，再接着看[开发 Vue 页面](/zh/guide/frontend-page)或[开发 React 页面](/zh/guide/frontend-page-react)。
