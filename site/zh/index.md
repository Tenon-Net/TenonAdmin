---
layout: home

hero:
  name: TenonAdmin
  text: 三行代码，为 .NET 10 接入后台管理框架
  tagline: 通过 NuGet 安装，零配置启动。不改框架源码就能定制和升级，前端可选 Vue 或 React。
  image:
    src: /icon-512.png
    alt: TenonAdmin
  actions:
    - theme: brand
      text: 快速开始
      link: /zh/guide/getting-started
    - theme: alt
      text: 在线预览
      link: https://tenonadmin.52moyu.net/login
    - theme: alt
      text: CRM 示例项目
      link: https://github.com/Tenon-Net/tenon-example
    - theme: alt
      text: GitHub
      link: https://github.com/Tenon-Net/TenonAdmin

features:
  - icon: 🧩
    title: NuGet 装包，随时替换内置实现
    details: 像装普通类库一样引入后台底座，无需 Fork 框架源码。通过接口或 virtual 方法替换登录、存储与缓存，升级只需更新版本号。
    link: /zh/guide/replace-service
    linkText: 替换内置服务
  - icon: 🏢
    title: 路由级鉴权与多组织数据权限
    details: 接口路由即权限码，无需手写额外权限字符串。业务实体继承 DataEntity，查询和修改自动按本人、本部门或跨机构范围过滤。
    link: /zh/backend/data-scope
    linkText: 了解数据权限
  - icon: 🔀
    title: 工作流、系统集成等企业级扩展
    details: 审批工作流、第三方开放接口与可靠投递、Excel 导入导出、定时任务与外部登录全部按需插拔，核心仅依赖 SqlSugar 与 Microsoft 平台包。
    link: /zh/guide/workflow
    linkText: 查看业务能力
  - icon: 🖥️
    title: Vue 3 与 React 19 双前端独立交付
    details: 提供 Vue 3 + Naive UI 与 React 19 + Ant Design 两套自包含模板，共用同一份后端 OpenAPI 自动生成类型，按团队技术栈二选一。
    link: /zh/guide/frontend-templates
    linkText: 选择前端模板
  - icon: 🔐
    title: 面向生产的安全基线与多副本
    details: 内置 JWT 会话吊销、HttpOnly Cookie、TOTP 双因素认证、限流锁定与日志脱敏。本地零配置跑 SQLite，上线平滑接入 Redis 与多副本。
    link: /zh/backend/security-hardening
    linkText: 安全与多副本
  - icon: 🤖
    title: 真实参考应用与 AI 开发 Skills
    details: 独立仓库 tenon-example 完整演示基于 NuGet 包开发 CRM 并上线；仓库内置开发 Skills，辅助开发者和 AI 助手按规范落地模块。
    link: /zh/community/agent-skills
    linkText: 查看开发 Skills
---

<div class="tenon-section">
<div class="tenon-section-head">
<h2>三行代码跑起来，和传统源码模板划清界限</h2>
<p>传统开源后台通常要求你把整套框架源码拉下来直接改，改久了就再也升不动级。TenonAdmin 采用「榫卯」式分层设计：通用后台打成 NuGet 包，业务代码只留在你自己的项目里。</p>
</div>

<div class="tenon-split">
<div class="tenon-code-panel">
<h3>最小接入：装包 + 三行代码</h3>
<p>默认使用 SQLite，首次启动自动建表、初始化菜单并生成管理员账号，零配置即可登录体验。</p>

```bash
dotnet add package TenonAdmin
```

```csharp
using TenonAdmin.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddTenonAdmin(builder.Configuration);

var app = builder.Build();
app.MapTenonAdmin();
app.Run();
```

</div>
<div class="tenon-compare-panel">
<h3>为什么不是又一套源码模板？</h3>
<p>核心差异在于框架与业务的边界是否清晰，以及项目跑半年后还能不能低成本升级。</p>

| 对比维度 | 传统拉源码魔改模板 | TenonAdmin（榫卯模式） |
|---|---|---|
| 接入方式 | 克隆大仓库，删改不需要的模块 | 安装 NuGet 包，项目里只放自己的业务 |
| 定制默认逻辑 | 直接改框架源码，容易产生耦合 | 前置注册接口或覆写 `virtual` 方法 |
| 版本升级 | 手动对比源码，解决大量合并冲突 | 升级 NuGet 版本号，按更新日志核对 |
| 依赖体积 | 捆绑大量第三方重型组件 | 核心只依赖 SqlSugar 与 Microsoft 平台包 |

</div>
</div>
</div>

<div class="tenon-section">
<div class="tenon-section-head">
<h2>真实界面与核心业务场景</h2>
<p>以下均为在线演示环境的实拍截图，覆盖 Vue 3 与 React 19 双管理端、路由与数据权限、审批工作流、系统集成和定时任务。点击标签切换，点击图片可看原图。</p>
</div>

<HomeGallery locale="zh" />
</div>

<div class="tenon-section">
<div class="tenon-section-head">
<h2>按需插拔的能力版图</h2>
<p>核心包保持精简，高频企业能力拆分为同版本可选包，用什么装什么，避免引入无关依赖。</p>
</div>

<div class="tenon-grid-2">
<div class="tenon-card">
<span class="tenon-card-badge">核心内置 · TenonAdmin</span>
<h3>安装即用的通用管理底座</h3>
<p>满足绝大多数后台系统的组织架构、权限隔离、安全合规与日常运维需求，支持 SQLite、MySQL、PostgreSQL 与 SQL Server。</p>
<div class="tenon-module-list">
<a class="tenon-pill" href="/zh/backend/auth-security">JWT 与会话吊销</a>
<a class="tenon-pill" href="/zh/backend/data-scope">多组织数据权限</a>
<a class="tenon-pill" href="/zh/guide/permission-insight">权限视图与对比矩阵</a>
<a class="tenon-pill" href="/zh/backend/security-hardening">TOTP / 验证码 / 限流</a>
<a class="tenon-pill" href="/zh/guide/scheduled-jobs">定时任务调度</a>
<a class="tenon-pill" href="/zh/backend/realtime">SignalR 实时通知</a>
<a class="tenon-pill" href="/zh/backend/event-bus">进程内事件总线</a>
<a class="tenon-pill" href="/zh/guide/multi-database">多数据库连接</a>
<a class="tenon-pill" href="/zh/backend/ops">健康探针与运维监控</a>
</div>
</div>
<div class="tenon-card">
<span class="tenon-card-badge">可选扩展 · 按需安装</span>
<h3>随业务增长平滑接入</h3>
<p>与核心包保持相同版本号发布，按统一注册约定接入，不污染业务代码结构。</p>
<div class="tenon-module-list">
<a class="tenon-pill" href="/zh/guide/workflow">TenonAdmin.Workflow 审批工作流</a>
<a class="tenon-pill" href="/zh/guide/integration">TenonAdmin.Integration 系统集成</a>
<a class="tenon-pill" href="/zh/guide/import-export">TenonAdmin.Excel 导入导出</a>
<a class="tenon-pill" href="/zh/guide/object-storage">TenonAdmin.Storage.S3 对象存储</a>
<a class="tenon-pill" href="/zh/backend/external-login">Auth.* 企微 / 钉钉 / 微信 / GitHub</a>
<a class="tenon-pill" href="/zh/guide/deployment/docker">TenonAdmin.Caching.Redis 多副本缓存</a>
<a class="tenon-pill" href="/zh/components/">Vue 独立组件包（ProTable / IconPicker）</a>
</div>
</div>
</div>
</div>

<div class="tenon-section">
<div class="tenon-section-head">
<h2>按你的角色，直接出发</h2>
<p>无论你是先跑通一个原型、只负责前端页面，还是正在评估生产架构与部署方案，都可以从对应路径切入。</p>
</div>

<div class="tenon-grid-3">
<div class="tenon-card">
<span class="tenon-card-badge">全栈与后端开发</span>
<h3>从零跑通一个业务模块</h3>
<p>几分钟把示例跑起来，再跟着教程把实体、数据权限接口、导入导出或审批流完整接进自己的项目。</p>
<ul>
<li><a href="/zh/guide/getting-started">快速开始：启动示例与三行接入</a></li>
<li><a href="/zh/guide/concepts">核心概念：搞清框架与业务边界</a></li>
<li><a href="/zh/guide/business-module">开发后端模块（含机构数据隔离）</a></li>
<li><a href="/zh/guide/replace-service">替换内置服务与禁用内置模块</a></li>
</ul>
</div>
<div class="tenon-card">
<span class="tenon-card-badge">前端开发</span>
<h3>选 Vue 或 React，即刻写页面</h3>
<p>通过 OpenAPI 自动生成强类型接口，使用现成的表格、表单、动态菜单与按钮权限快速交付页面。</p>
<ul>
<li><a href="/zh/guide/frontend-templates">选择前端模板（Vue / React）</a></li>
<li><a href="/zh/guide/frontend-page">开发 Vue 完整业务页面</a></li>
<li><a href="/zh/guide/frontend-page-react">开发 React 完整业务页面</a></li>
<li><a href="/zh/frontend/getting-started">不改后端：单页快速上手</a></li>
</ul>
</div>
<div class="tenon-card">
<span class="tenon-card-badge">架构评估与上线</span>
<h3>验证安全基线与生产部署</h3>
<p>对照架构分层、多副本扩容和独立参考应用，提前确认团队上线所需的安全配置与运维方案。</p>
<ul>
<li><a href="/zh/backend/architecture">架构分层与项目结构</a></li>
<li><a href="/zh/guide/deployment/">生产配置与安全基线</a></li>
<li><a href="/zh/guide/deployment/docker">Docker 部署与多副本扩容</a></li>
<li><a href="https://github.com/Tenon-Net/tenon-example" target="_blank" rel="noopener">独立 CRM 示例仓库（tenon-example）</a></li>
</ul>
</div>
</div>
</div>
