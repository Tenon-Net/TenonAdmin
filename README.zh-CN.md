<!-- 中文基准版；README.md、README.ja.md 与本文件保持同步。 -->

[English](README.md) | 简体中文 | [日本語](README.ja.md)

<p align="center">
  <img src="site/public/tenon-mark.png" width="96" height="96" alt="TenonAdmin">
</p>

<h1 align="center">TenonAdmin</h1>

<p align="center"><strong>三行代码，为 ASP.NET Core 接入后台管理框架。</strong></p>

<p align="center">NuGet 安装 · 免 Fork 扩展 · Vue 3 / React 19 双前端</p>

<p align="center">
  <a href="https://www.nuget.org/packages/TenonAdmin"><img src="https://img.shields.io/nuget/v/TenonAdmin?logo=nuget&logoColor=white&color=004880" alt="NuGet"></a>
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10">
  <img src="https://img.shields.io/badge/ASP.NET_Core-512BD4?logo=dotnet&logoColor=white" alt="ASP.NET Core">
  <img src="https://img.shields.io/badge/Vue-3-4FC08D?logo=vuedotjs&logoColor=white" alt="Vue 3">
  <img src="https://img.shields.io/badge/Naive_UI-Vue-36AD6A" alt="Naive UI">
  <img src="https://img.shields.io/badge/React-19-61DAFB?logo=react&logoColor=20232A" alt="React 19">
  <img src="https://img.shields.io/badge/Ant_Design-6-0170FE?logo=antdesign&logoColor=white" alt="Ant Design 6">
  <img src="https://img.shields.io/badge/SqlSugar-ORM-2F6F9F" alt="SqlSugar ORM">
  <a href="https://github.com/Tenon-Net/TenonAdmin/actions/workflows/backend-ci.yml"><img src="https://img.shields.io/github/actions/workflow/status/Tenon-Net/TenonAdmin/backend-ci.yml?branch=dev" alt="dev 后端构建状态"></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/Tenon-Net/TenonAdmin" alt="Apache License 2.0"></a>
</p>

<p align="center">
  <a href="#快速开始">快速开始</a> ·
  <a href="#界面预览">界面预览</a> ·
  <a href="https://tenonadmin.52moyu.net/login">在线演示</a> ·
  <a href="https://tenon.52moyu.net/zh/">开发文档</a> ·
  <a href="CHANGELOG.md">更新日志</a>
</p>

## 介绍

传统开源后台大多需要克隆整套框架源码，直接在里面改表、写业务。项目演进半年后，业务代码与底层框架深度耦合，上游发布安全补丁或新特性也很难再合并进来。

TenonAdmin（榫卯）将用户、角色、组织、菜单、路由鉴权与数据权限封装为 NuGet 包，配套 Vue 3 与 React 19 两套独立前端模板。在你的 ASP.NET Core 项目中安装包后，`Program.cs` 只需三行核心代码即可启动：

```csharp
builder.Services.AddTenonAdmin(builder.Configuration);
var app = builder.Build();
app.MapTenonAdmin();
```

默认使用本地 SQLite，首次启动自动建库、建表、初始化菜单并创建超级管理员账号，无需提前部署数据库服务（完整启动代码与前端运行命令见[快速开始](#快速开始)）。

客户、订单等业务实体与接口全部保留在你自己的解决方案中。内置行为需要定制时，通过依赖注入替换接口或覆写 `virtual` 方法；框架升级直接更新 NuGet 版本。无论是新建企业内部系统、运营后台，还是为既有 .NET 服务补齐管理端，都可以直接接入。

## 主要特点

### NuGet 交付，免 Fork 替换内置能力

开发客户管理等业务模块时，账号、组织树、字典与文件服务直接复用框架内置能力，你的项目只维护业务实体、接口与页面。遇到需要定制的环节（例如将文件切换至对象存储，或在登录成功后补充业务校验），在 `AddTenonAdmin()` 之前注册同接口实现，或继承内置服务覆写对应的 `virtual` 方法即可，无需为了改动局部逻辑复制整套源码（常见扩展方式见[服务替换与扩展](skills/replace-service.md)）：

```csharp
// 在 AddTenonAdmin 之前注册同接口实现，内置默认实现自动退让
builder.Services.AddScoped<IFileStorage, MyOssFileStorage>();
builder.Services.AddTenonAdmin(builder.Configuration);
```

内核修复与功能演进通过 NuGet 版本分发；升级时对照[更新日志](CHANGELOG.md)，核对自定义扩展点与前端接口调用即可。

### 路由即权限码，内置多组织数据权限

接口与按钮鉴权无需额外维护一套权限字符串。规范化路由本身（如 `PUT:/api/v1/crm/customer/{id}`）就是权限码，菜单配置、前端按钮与后端权限过滤器共用同一真源，接口调整时不会留下脱节的映射表。

数据权限负责解决「同一接口谁能看哪些数据」：同一张客户列表，销售仅看本人跟进记录，部门主管看本部门，上级负责人看本部门及下级组织，跨部门协作可按组织勾选授权。业务实体继承 `DataEntity` 后，走框架仓储的查询自动按当前角色拼入过滤条件；若绕过仓储执行原生 SQL 或使用自定义数据访问，则需自行补齐权限校验。独立示例仓库的[多组织数据权限演示](https://github.com/Tenon-Net/tenon-example/blob/dev/docs/showcase-multi-org-data-scope.md)展示了不同岗位账号的隔离效果。

### Vue 3 与 React 19 双前端独立交付

`web/` 基于 Vue 3 + Naive UI，`web-react/` 基于 React 19 + Ant Design 6。两套模板对接同一套后端接口契约，彼此零代码共享。团队按技术栈二选一即可，无需承担双栈共用的抽象与维护成本。

高频后台组件（高级表格、字典下拉、组织与人员选择器、分片上传、权限包装组件等，详见 [Vue 组件文档](web/COMPONENTS.md)与 [React 组件文档](web-react/COMPONENTS.md)）均已封装就绪，新模块的筛选、分页、编辑弹窗与按钮权限可直接沿用既有模式。后端接口变更后，运行 `npm run gen:api` 即可从 OpenAPI 重新生成 TypeScript 类型，将字段失配拦截在编译期。

### 核心轻量，工作流与系统集成按需插拔

并非所有后台都需要审批流或开放平台，因此核心四包仅依赖 `SqlSugarCore` 与 `Microsoft.*`，保持默认依赖面足够克制。

需要审批能力时，按相同版本号安装 [`TenonAdmin.Workflow`](https://tenon.52moyu.net/zh/guide/workflow)：通过可视化设计器配置审批人、条件与并行分支、抄送及节点级字段读写权限，支持发起、待办、退回、撤回、转办、委托、加减签与超时监控，Vue 与 React 均已内置对应界面（其中的 AI 评估仅记录参考意见，不会自动审批或推进流程）。需要对外签发应用凭据、授权开放接口，或在业务事务内实现带重试与人工兜底的可靠投递时，可按需接入 [`TenonAdmin.Integration`](https://tenon.52moyu.net/zh/guide/integration)。

### 内置开发 Skills，让 AI 按工程规范生成代码

让 AI 编程助手直接在不熟悉的代码库中生成模块，容易选错实体基类、遗漏数据范围过滤，或对 64 位雪花 ID 调用 `Number()` 导致前端精度丢失。仓库在 [`skills/`](skills/README.md) 目录下沉淀了新增模块、定义实体、后端 CRUD、Vue/React 页面、导入导出与服务替换的步骤说明及验证命令。

使用 Claude Code、Codex 或 Cursor 时，可先指定阅读对应文档再编写代码：

> 参考 `skills/new-module.md`，新增产品管理模块，包含产品名称、编码、分类和启用状态，支持按分类筛选和 Excel 导入导出，并接入菜单与按钮权限。

这些 Skills 是人机共用的工程操作手册与参考模板，不能替代人工审查；代码生成后仍需核对业务规则、权限边界与测试结果。

## 快速开始

后端需要 **.NET 10 SDK**，前端建议使用 **Node.js 22.12 或更高版本**。快速体验可直接运行仓库示例；接入自有业务项目请看第 2 节。

> 前端模板需与后端版本配套，工作流、Excel 等可选扩展包须与 `TenonAdmin` 主包保持相同版本号。跨版本升级前请先查阅[更新日志](CHANGELOG.md)。

### 1. 运行仓库完整示例

克隆 `dev` 分支并在仓库根目录启动示例后端：

```bash
git clone --branch dev --single-branch https://github.com/Tenon-Net/TenonAdmin.git
cd TenonAdmin
dotnet run --project backend/samples/MinimalHost
```

后端默认监听 `http://localhost:5100`，使用本地 SQLite 自动建表并初始化 `superAdmin` 账号。

仅用于本地开发环境首次建号。

| 默认账号 | 默认密码 |
| --- | --- |
| `superAdmin` | `Tenon@123456` |

若已配置 `TenonAdmin:Seed:AdminPassword`，请使用配置值。开发模式下，前端会预填默认开发密码。已有数据库沿用原密码。[示例宿主配置](backend/samples/MinimalHost/Program.cs)

另开一个终端，在仓库根目录任选一套前端启动（共用同一个后端进程）：

**Vue（`web/`）：**

```bash
cd web
npm install
npm run dev
```

打开 `http://localhost:5175` 并登录。

**React（`web-react/`）：**

```bash
cd web-react
npm install
npm run dev
```

打开 `http://localhost:5174`，使用同一账号登录。

### 2. 接入自己的 ASP.NET Core 项目

在后端项目目录中安装主包：

```bash
dotnet add package TenonAdmin
```

新建宿主的最小 `Program.cs` 如下：

```csharp
using TenonAdmin.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

// 注册框架服务并挂载管理端 API
builder.Services.AddTenonAdmin(builder.Configuration);
var app = builder.Build();
app.MapTenonAdmin();

app.Run();
```

接入已有项目时，将 `AddTenonAdmin` 与 `MapTenonAdmin` 并入现有启动流程即可，原有的配置、服务注册与业务路由保持不变。

管理界面选用对应版本的 Vue 或 React 模板。默认数据库为 SQLite；切换至 MySQL、SQL Server 或 PostgreSQL 只需在配置中指定数据库类型与连接串，项目模板与详细配置见[接入指南](https://tenon.52moyu.net/zh/guide/getting-started)。Excel 导入导出、第三方登录、Redis、工作流及 `TenonAdmin.Integration` 等扩展包按需安装注册；其中系统集成包不在 `TenonAdmin` 元包内，启用应用凭据、开放接口、出站日志与可靠投递请参照[系统集成文档](https://tenon.52moyu.net/zh/guide/integration)。

## 功能一览

| 分类 | 主要能力 |
| --- | --- |
| 用户与组织 | 用户、角色、组织树、岗位、兼职机构，在线会话查看与强制下线 |
| 权限与数据范围 | 菜单、按钮、接口路由级鉴权；全部、本组织、本组织及下级、仅本人、自定义组织五种数据范围 |
| 登录与安全 | 账密登录、图形验证码、失败锁定、请求限流；可按配置启用 TOTP 双因素认证、Cookie+CSRF 会话，按需接入短信与企业微信/钉钉/飞书/GitHub/微信登录 |
| 日常运营管理 | 多应用门户、数据字典、系统配置、通知公告、实时消息推送、操作/登录/异常日志与数据回收站 |
| 文件管理 | 上传下载、签名直链访问、分片上传、断点续传与同文件秒传，可选 S3 兼容对象存储扩展 |
| Excel 导入导出（可选包） | 导入模板生成、数据预览、单元格级校验、业务键查重、错误报告下载与导出列选择 |
| 定时任务 | Cron、固定间隔与单次触发；支持 C# 代码、HTTP 调用与 SQL 任务（SQL 任务需在配置中显式开启），含执行日志、超时、重试与失败告警 |
| 审批工作流（可选包） | 可视化流程设计、动态表单、节点字段读写权限、审批流转与加减签/转办/委托、超时处理与运行监控 |
| 系统集成（可选包） | 外部应用凭据与 API Key、开放接口与数据范围授权、出站调用记录，以及支持自动重试和人工处理的事务内可靠投递 |
| 前端工程 | Vue 3 与 React 19 两套独立模板，中英文切换、明暗主题、布局定制、业务组件与 OpenAPI 类型自动生成 |
| 数据层与部署 | SQLite、MySQL、SQL Server、PostgreSQL，多数据库连接、独立 Worker 任务进程、Docker 多副本、健康检查与 Redis 缓存扩展 |

生产环境安全基线与多副本扩容配置见[部署指南](docs/deployment.md)。工作流向外部系统推送消息时需接入实际传输实现，详见[审批工作流文档](https://tenon.52moyu.net/zh/guide/workflow)。

## 界面预览

点击缩略图查看原图。

<!-- 每行两张，使用仓库中的等比缩略图；新增截图时继续追加 <tr>，并同步原图与缩略图。 -->
<table>
  <tr>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/vue-admin.png"><img src="docs/screenshots/thumbs/vue-admin.png" alt="Vue 用户管理" width="480"></a>
      <br>Vue 用户管理
    </td>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/react-admin.png"><img src="docs/screenshots/thumbs/react-admin.png" alt="React 用户管理" width="480"></a>
      <br>React 用户管理
    </td>
  </tr>
  <tr>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/role-permissions.png"><img src="docs/screenshots/thumbs/role-permissions.png" alt="角色权限" width="480"></a>
      <br>角色权限
    </td>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/org-management.png"><img src="docs/screenshots/thumbs/org-management.png" alt="组织管理" width="480"></a>
      <br>组织管理
    </td>
  </tr>
  <tr>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/dictionary.png"><img src="docs/screenshots/thumbs/dictionary.png" alt="字典管理" width="480"></a>
      <br>字典管理
    </td>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/file-management.png"><img src="docs/screenshots/thumbs/file-management.png" alt="文件管理" width="480"></a>
      <br>文件管理
    </td>
  </tr>
  <tr>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/scheduled-jobs.png"><img src="docs/screenshots/thumbs/scheduled-jobs.png" alt="定时任务" width="480"></a>
      <br>定时任务
    </td>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/workflow-pending.png"><img src="docs/screenshots/thumbs/workflow-pending.png" alt="审批待办" width="480"></a>
      <br>审批待办
    </td>
  </tr>
  <tr>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/workflow-designer.png"><img src="docs/screenshots/thumbs/workflow-designer.png" alt="流程设计器" width="480"></a>
      <br>流程设计器
    </td>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/workflow-approval.png"><img src="docs/screenshots/thumbs/workflow-approval.png" alt="审批详情" width="480"></a>
      <br>审批详情
    </td>
  </tr>
  <tr>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/integration-apps.png"><img src="docs/screenshots/thumbs/integration-apps.png" alt="接入应用" width="480"></a>
      <br>接入应用
    </td>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/delivery-tasks.png"><img src="docs/screenshots/thumbs/delivery-tasks.png" alt="可靠投递" width="480"></a>
      <br>可靠投递
    </td>
  </tr>
</table>

最后两张截图来自可选包 `TenonAdmin.Integration`：左侧为外部接入应用的凭据与接口授权管理，右侧为可靠投递任务队列与重试记录。启用步骤见[系统集成](https://tenon.52moyu.net/zh/guide/integration)。

## 文档与业务示例

独立仓库 [tenon-example](https://github.com/Tenon-Net/tenon-example) 演示了真实业务项目的组织方式：后端通过 NuGet 引用 TenonAdmin，前端基于管理端模板开发了完整的 CRM 模块，可直接参考其工程分层与扩展写法。

[在线演示](https://tenonadmin.52moyu.net/login)基于该示例仓库独立部署，功能版本与示例项目同步；如需体验本仓库 `dev` 分支尚未发版的改动，请在本地运行 `MinimalHost`。

| 任务 | 文档入口 |
| --- | --- |
| 装包接入、配置数据库与使用项目模板 | [快速开始](https://tenon.52moyu.net/zh/guide/getting-started) |
| 从零新增业务模块 | [模块开发说明](skills/new-module.md) · [全部开发 Skills](skills/README.md) |
| 查阅前端组件与页面写法 | [Vue 组件文档](web/COMPONENTS.md) · [React 组件文档](web-react/COMPONENTS.md) |
| 替换或扩展内置服务 | [服务替换与扩展](skills/replace-service.md) |
| 接入 Excel 导入导出与审批流 | [Excel 导入导出](skills/wire-import-export.md) · [审批工作流](https://tenon.52moyu.net/zh/guide/workflow) |
| 了解后端分层、鉴权管道与数据层 | [后端架构说明](https://tenon.52moyu.net/zh/backend/architecture) |
| 生产配置、多副本部署与版本升级 | [部署指南](docs/deployment.md) · [更新日志](CHANGELOG.md) |

<details>
<summary>仓库目录结构</summary>

```text
TenonAdmin/
├── backend/
│   ├── src/          后端各 NuGet 包源码
│   ├── samples/      本地示例宿主与独立 Worker 宿主
│   └── tests/        后端单元与集成测试
├── web/              Vue 3 + Naive UI 管理端模板
├── web-react/        React 19 + Ant Design 6 管理端模板
├── templates/        dotnet new 后端项目模板
├── skills/           开发操作手册与参考代码（人机共用）
├── site/             VitePress 文档站源码
└── docs/             架构决策、部署手册与升级说明
```

</details>

## 参与贡献

日常开发在 `dev` 分支进行。反馈缺陷或设计建议请提交 [Issue](https://github.com/Tenon-Net/TenonAdmin/issues)，并附上版本号、复现步骤与相关日志；代码改动请向 `dev` 分支发起 PR。

## 版权与许可证

Copyright © Tenon-Net

本项目基于 [Apache License 2.0](LICENSE) 开源，允许商业使用、修改和再分发。

分发本项目或衍生作品时，请附带许可证副本、在修改过的文件中注明改动，并在分发的源码中保留适用的版权、专利、商标及归属声明；涉及 `NOTICE` 文件时按许可证第 4 条处理。

第三方组件与素材各自遵循其原有许可证。
