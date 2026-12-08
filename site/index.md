---
layout: home

hero:
  name: TenonAdmin
  text: Add a .NET 10 Admin Framework in Three Lines
  tagline: Install via NuGet and start with zero config. Customize and upgrade without forking, with Vue or React frontends.
  image:
    src: /icon-512.png
    alt: TenonAdmin
  actions:
    - theme: brand
      text: Quick Start
      link: /guide/getting-started
    - theme: alt
      text: Live Demo
      link: https://tenonadmin.52moyu.net/login
    - theme: alt
      text: CRM Reference App
      link: https://github.com/Tenon-Net/tenon-example
    - theme: alt
      text: GitHub
      link: https://github.com/Tenon-Net/TenonAdmin

features:
  - icon: 🧩
    title: NuGet Kernel, Replace Anything Cleanly
    details: Install the admin foundation like any standard library instead of forking source code. Override auth, storage, or caching through interfaces and virtual methods, and upgrade by bumping package versions.
    link: /guide/replace-service
    linkText: Replace Built-in Services
  - icon: 🏢
    title: Route Permissions & Multi-Org Data Scope
    details: Normalized API routes act directly as permission codes. Inherit DataEntity on business tables to filter reads and writes automatically by owner, department, or assigned organizations.
    link: /backend/data-scope
    linkText: Data Permissions
  - icon: 🔀
    title: Enterprise Extensions On Demand
    details: Add approval workflows, external API integration with reliable delivery, Excel import/export, scheduled jobs, and SSO as needed. Core packages depend only on SqlSugar and Microsoft.* libraries.
    link: /guide/workflow
    linkText: Explore Capabilities
  - icon: 🖥️
    title: Self-Contained Vue 3 & React 19 Templates
    details: Choose between Vue 3 + Naive UI and React 19 + Ant Design. Both templates stay completely independent while sharing the same generated OpenAPI contract.
    link: /guide/frontend-templates
    linkText: Choose a Template
  - icon: 🔐
    title: Production Security & Multi-Replica Ready
    details: Built-in JWT session revocation, HttpOnly cookie mode, TOTP 2FA, rate limiting, account lockout, and log masking. Start with zero-config SQLite locally and scale out with Redis.
    link: /backend/security-hardening
    linkText: Security & Scaling
  - icon: 🤖
    title: Real CRM Sample & Agent Skills
    details: Inspect tenon-example to see a real CRM built on TenonAdmin NuGet packages, and use built-in Agent Skills to guide developers or AI coding assistants through standard conventions.
    link: /community/agent-skills
    linkText: View Agent Skills
---

<div class="tenon-section">
<div class="tenon-section-head">
<h2>Up and Running in Three Lines — Not Another Fork-and-Patch Template</h2>
<p>Traditional admin boilerplates ask you to clone the entire framework and modify it in place, making future upgrades painful. TenonAdmin ships the shared kernel via NuGet so your repository stays focused on business code.</p>
</div>

<div class="tenon-split">
<div class="tenon-code-panel">
<h3>Minimal Setup: One Package, Three Lines</h3>
<p>Defaults to SQLite on first launch, automatically creating tables, seed menus, and an initial administrator account with zero configuration.</p>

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
<h3>Why a NuGet Kernel Instead of a Cloned Template?</h3>
<p>Keep framework infrastructure separated from your domain code so upgrades stay predictable months after launch.</p>

| Dimension | Traditional Cloned Template | TenonAdmin Kernel Model |
|---|---|---|
| Adoption | Clone a large repo and trim unused code | Install a NuGet package in your own host app |
| Customization | Edit framework internals directly | Register interfaces or override `virtual` steps |
| Upgrades | Manually resolve merge conflicts across files | Bump NuGet version and review the changelog |
| Dependencies | Bundles heavy third-party stacks by default | Core depends only on SqlSugar and `Microsoft.*` |

</div>
</div>
</div>

<div class="tenon-section">
<div class="tenon-section-head">
<h2>Real Screens & Core Workflows</h2>
<p>Captured directly from the live demo environment across both Vue 3 and React 19 frontends, role and data-scope management, visual approval workflows, system integration, and scheduled jobs. Switch tabs or click an image to zoom.</p>
</div>

<HomeGallery locale="en" />
</div>

<div class="tenon-section">
<div class="tenon-section-head">
<h2>Modular Capabilities You Add Only When Needed</h2>
<p>Keep the core lightweight and install optional packages at the matching version as your application grows.</p>
</div>

<div class="tenon-grid-2">
<div class="tenon-card">
<span class="tenon-card-badge">Built-in Core · TenonAdmin</span>
<h3>Ready-to-Use Admin Foundation</h3>
<p>Covers organizations, role permissions, security hardening, scheduling, and diagnostics out of the box across SQLite, MySQL, PostgreSQL, and SQL Server.</p>
<div class="tenon-module-list">
<a class="tenon-pill" href="/backend/auth-security">JWT & Session Revocation</a>
<a class="tenon-pill" href="/backend/data-scope">Multi-Org Data Scope</a>
<a class="tenon-pill" href="/guide/permission-insight">Permission Insight & Role Matrix</a>
<a class="tenon-pill" href="/backend/security-hardening">TOTP / Captcha / Rate Limit</a>
<a class="tenon-pill" href="/guide/scheduled-jobs">Scheduled Jobs</a>
<a class="tenon-pill" href="/backend/realtime">SignalR Realtime</a>
<a class="tenon-pill" href="/backend/event-bus">In-Process Event Bus</a>
<a class="tenon-pill" href="/guide/multi-database">Multiple Databases</a>
<a class="tenon-pill" href="/backend/ops">Health & Ops Endpoints</a>
</div>
</div>
<div class="tenon-card">
<span class="tenon-card-badge">Optional Packages · Install On Demand</span>
<h3>Expand Without Bloating Your Host</h3>
<p>Published alongside the core package with consistent DI registration and replaceability guarantees.</p>
<div class="tenon-module-list">
<a class="tenon-pill" href="/guide/workflow">TenonAdmin.Workflow Approvals</a>
<a class="tenon-pill" href="/guide/integration">TenonAdmin.Integration Open API & Delivery</a>
<a class="tenon-pill" href="/guide/import-export">TenonAdmin.Excel Import & Export</a>
<a class="tenon-pill" href="/guide/object-storage">TenonAdmin.Storage.S3 Object Storage</a>
<a class="tenon-pill" href="/backend/external-login">Auth.* WeCom / DingTalk / WeChat / GitHub</a>
<a class="tenon-pill" href="/guide/deployment/docker">TenonAdmin.Caching.Redis Scaling</a>
<a class="tenon-pill" href="/components/">Standalone Vue Packages (ProTable / IconPicker)</a>
</div>
</div>
</div>
</div>

<div class="tenon-section">
<div class="tenon-section-head">
<h2>Start From Your Role</h2>
<p>Jump straight to the path that matches what you are building or evaluating today.</p>
</div>

<div class="tenon-grid-3">
<div class="tenon-card">
<span class="tenon-card-badge">Backend & Full-Stack</span>
<h3>Ship Your First Business Module</h3>
<p>Run the sample in minutes, then add scoped entities, APIs, Excel import/export, or approval workflows in your own project.</p>
<ul>
<li><a href="/guide/getting-started">Quick Start: Run Sample & 3-Line Setup</a></li>
<li><a href="/guide/concepts">Core Concepts & Framework Boundaries</a></li>
<li><a href="/guide/business-module">Build a Backend Module</a></li>
<li><a href="/guide/replace-service">Replace Built-in Services</a></li>
</ul>
</div>
<div class="tenon-card">
<span class="tenon-card-badge">Frontend</span>
<h3>Pick Vue or React and Build Pages</h3>
<p>Generate typed API clients from OpenAPI and build screens with ready-made tables, forms, dynamic menus, and button guards.</p>
<ul>
<li><a href="/guide/frontend-templates">Choose a Frontend Template (Vue / React)</a></li>
<li><a href="/guide/frontend-page">Build a Full Vue CRUD Page</a></li>
<li><a href="/guide/frontend-page-react">Build a Full React CRUD Page</a></li>
<li><a href="/frontend/getting-started">Frontend-Only Single-Page Quick Start</a></li>
</ul>
</div>
<div class="tenon-card">
<span class="tenon-card-badge">Architecture & Ops</span>
<h3>Review Security & Production Scaling</h3>
<p>Check the package layering, security checklist, multi-replica deployment guide, and the standalone CRM reference app.</p>
<ul>
<li><a href="/backend/architecture">Architecture & Project Structure</a></li>
<li><a href="/guide/deployment/">Production Config & Security Baseline</a></li>
<li><a href="/guide/deployment/docker">Docker & Multi-Replica Scaling</a></li>
<li><a href="https://github.com/Tenon-Net/tenon-example" target="_blank" rel="noopener">Standalone CRM Reference (tenon-example)</a></li>
</ul>
</div>
</div>
</div>
