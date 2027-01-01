<!-- Synced with the Chinese baseline README.zh-CN.md. -->

English | [简体中文](README.zh-CN.md) | [日本語](README.ja.md)

<p align="center">
  <img src="site/public/tenon-mark.png" width="96" height="96" alt="TenonAdmin">
</p>

<h1 align="center">TenonAdmin</h1>

<p align="center"><strong>Three lines of code to add an admin framework to ASP.NET Core.</strong></p>

<p align="center">Install via NuGet · Customize without forking · Vue 3 / React 19 frontends</p>

<p align="center">
  <a href="https://www.nuget.org/packages/TenonAdmin"><img src="https://img.shields.io/nuget/v/TenonAdmin?logo=nuget&logoColor=white&color=004880" alt="NuGet"></a>
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10">
  <img src="https://img.shields.io/badge/ASP.NET_Core-512BD4?logo=dotnet&logoColor=white" alt="ASP.NET Core">
  <img src="https://img.shields.io/badge/Vue-3-4FC08D?logo=vuedotjs&logoColor=white" alt="Vue 3">
  <img src="https://img.shields.io/badge/Naive_UI-Vue-36AD6A" alt="Naive UI">
  <img src="https://img.shields.io/badge/React-19-61DAFB?logo=react&logoColor=20232A" alt="React 19">
  <img src="https://img.shields.io/badge/Ant_Design-6-0170FE?logo=antdesign&logoColor=white" alt="Ant Design 6">
  <img src="https://img.shields.io/badge/SqlSugar-ORM-2F6F9F" alt="SqlSugar ORM">
  <a href="https://github.com/Tenon-Net/TenonAdmin/actions/workflows/backend-ci.yml"><img src="https://img.shields.io/github/actions/workflow/status/Tenon-Net/TenonAdmin/backend-ci.yml?branch=dev" alt="dev backend build status"></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/Tenon-Net/TenonAdmin" alt="Apache License 2.0"></a>
</p>

<p align="center">
  <a href="#quick-start">Quick start</a> ·
  <a href="#screenshots">Screenshots</a> ·
  <a href="https://tenonadmin.52moyu.net/login">Live demo</a> ·
  <a href="https://tenon.52moyu.net/">Documentation</a> ·
  <a href="CHANGELOG.md">Changelog</a>
</p>

## Introduction

Most open-source admin templates ask you to clone the entire repository and modify tables and business code directly inside the framework source. Half a year into development, business logic and framework internals become tightly coupled, making upstream security patches and new features impractical to merge.

TenonAdmin packages users, roles, organizations, menus, route-based authorization, and row-level data scope as NuGet libraries, paired with standalone Vue 3 and React 19 admin templates. Install the package into your ASP.NET Core project and boot with three lines in `Program.cs`:

```csharp
builder.Services.AddTenonAdmin(builder.Configuration);
var app = builder.Build();
app.MapTenonAdmin();
```

By default it runs on local SQLite, automatically creating the database, tables, initial menus, and a super-admin account on first startup without requiring a separate database server (see [Quick start](#quick-start) for the complete startup file and frontend commands).

Business entities and endpoints such as customers and orders stay inside your own solution. When built-in behavior needs customization, swap the backing interface via dependency injection or override a `virtual` method; framework upgrades arrive through NuGet versions. It fits both greenfield internal systems and existing .NET services that need an administration console.

## Key features

### Delivered via NuGet, customizable without forking

When building a module like customer management, your project reuses the built-in accounts, organization tree, dictionaries, and file services while maintaining only its own entities, endpoints, and pages. Where custom logic is needed (for example switching file uploads to object storage or adding post-login checks), register your implementation before `AddTenonAdmin()` or inherit the built-in service and override the target `virtual` method—without copying an entire class just to change one step (see [Service replacement and extension](skills/replace-service.md)):

```csharp
// Register before AddTenonAdmin(); built-in TryAdd defaults step aside automatically
builder.Services.AddScoped<IFileStorage, MyOssFileStorage>();
builder.Services.AddTenonAdmin(builder.Configuration);
```

Kernel fixes and feature updates are distributed as NuGet releases; check the [changelog](CHANGELOG.md) when upgrading to review custom overrides and frontend API calls.

### Route-based permissions and multi-org data scope

Endpoint and button authorization require no separate table of custom permission strings. Normalized routes themselves (such as `PUT:/api/v1/crm/customer/{id}`) serve as permission codes shared across menu definitions, frontend action buttons, and backend authorization filters, preventing stale mappings when routes evolve.

Data scope addresses row-level visibility on shared endpoints: on the same customer list, sales reps see only their own records, department leads see their department, directors see their department and sub-departments, and cross-team roles can select specific organizations. Once a business entity inherits `DataEntity`, repository queries apply role-based filters automatically; raw SQL or custom data-access paths outside the repository must enforce scope checks explicitly. The [multi-org data-scope showcase](https://github.com/Tenon-Net/tenon-example/blob/dev/docs/showcase-multi-org-data-scope.md) demonstrates how different roles view the same dataset.

### Independent Vue 3 and React 19 frontends

`web/` is built on Vue 3 + Naive UI, and `web-react/` is built on React 19 + Ant Design 6. Both target the same backend API contract while sharing zero cross-framework code. Pick the stack your team uses without carrying the abstraction or maintenance cost of a dual-framework codebase.

Common admin components (pro tables, dictionary selects, org and user pickers, chunked upload, and permission wrappers—documented in [Vue components](web/COMPONENTS.md) and [React components](web-react/COMPONENTS.md)) are ready out of the box so filtering, pagination, modals, and button permissions follow consistent patterns. When backend endpoints change, `npm run gen:api` regenerates TypeScript types from OpenAPI so contract mismatches surface at compile time.

### Lean core, pluggable workflows and integrations

Not every back office requires an approval engine or an open API gateway, so the four core packages depend solely on `SqlSugarCore` and `Microsoft.*` to keep the default dependency surface minimal.

When approval flows are needed, install [`TenonAdmin.Workflow`](https://tenon.52moyu.net/guide/workflow) at the matching version: configure approvers, conditional and parallel branches, CCs, and per-node field read/write permissions in the visual designer, with submit, inbox, return, withdraw, transfer, delegation, add/remove-signer actions, timeout tracking, and built-in Vue/React views (built-in AI evaluation records reference notes only and never auto-approves or advances steps). For external app credentials, scoped open APIs, or transactional reliable delivery with retries and manual resolution, add [`TenonAdmin.Integration`](https://tenon.52moyu.net/guide/integration).

### Built-in development Skills for AI coding assistants

Generating modules with an AI assistant in an unfamiliar codebase often leads to wrong entity base classes, missing data-scope filters, or `Number()` conversions that truncate 64-bit Snowflake IDs on the frontend. The [`skills/`](skills/README.md) directory provides step-by-step instructions, reference patterns, and verification commands for modules, entities, backend CRUD, Vue/React views, import/export, and service overrides.

Point Claude Code, Codex, or Cursor at the relevant guide before generating code:

> Follow `skills/new-module.md` to add a product management module with product name, code, category, and enabled status, including category filtering, Excel import/export, and menu/button permissions.

These Skills serve as shared engineering guides and reference templates rather than an unattended code generator; review business rules, permission boundaries, and tests before shipping.

## Quick start

The backend requires the **.NET 10 SDK**, and the frontend recommends **Node.js 22.12 or later**. Run the repository sample below for an immediate walkthrough, or see section 2 to integrate into your own project.

> Match your frontend template to the backend version, and keep optional extension packages on the exact same version as `TenonAdmin`. Review the [changelog](CHANGELOG.md) before upgrading across versions.

### 1. Run the repository sample

Clone the `dev` branch and start the sample backend from the repository root:

```bash
git clone --branch dev --single-branch https://github.com/Tenon-Net/TenonAdmin.git
cd TenonAdmin
dotnet run --project backend/samples/MinimalHost
```

The backend listens at `http://localhost:5100`, creates a local SQLite database and tables, and initializes the `superAdmin` account.

These defaults apply only when the sample host creates a new account in local development.

| Default account | Default password |
| --- | --- |
| `superAdmin` | `Tenon@123456` |

If you set `TenonAdmin:Seed:AdminPassword`, use that value. The frontend prefills the default password in development mode. Existing databases keep their current password. [Sample host configuration](backend/samples/MinimalHost/Program.cs)

Open a second terminal at the repository root and start either frontend (both connect to the same running backend process):

**Vue (`web/`):**

```bash
cd web
npm install
npm run dev
```

Open `http://localhost:5175` and sign in.

**React (`web-react/`):**

```bash
cd web-react
npm install
npm run dev
```

Open `http://localhost:5174` and sign in with the same account.

### 2. Add to your own ASP.NET Core project

Install the main package in your backend project directory:

```bash
dotnet add package TenonAdmin
```

A minimal `Program.cs` for a new host looks like this:

```csharp
using TenonAdmin.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

// Register framework services and mount administration endpoints
builder.Services.AddTenonAdmin(builder.Configuration);
var app = builder.Build();
app.MapTenonAdmin();

app.Run();
```

For an existing project, merge `AddTenonAdmin` and `MapTenonAdmin` into your current startup pipeline while preserving your configuration, service registrations, and business routes.

Use the matching version of the Vue or React template for the admin UI. SQLite is the default database; switch to MySQL, SQL Server, or PostgreSQL by setting the database provider and connection string in configuration—see the [getting started guide](https://tenon.52moyu.net/guide/getting-started) for project templates and detailed configuration. Optional packages for Excel import/export, external login, Redis, workflows, and `TenonAdmin.Integration` can be added as needed; `TenonAdmin.Integration` is separate from the `TenonAdmin` meta-package, so follow [System Integration](https://tenon.52moyu.net/guide/integration) to enable app credentials, open endpoints, outbound logs, and reliable delivery.

## Feature overview

| Category | Key capabilities |
| --- | --- |
| Users & organizations | Users, roles, org tree, positions, secondary orgs, active session inspection, and forced sign-out |
| Permissions & data scope | Menu, button, and route-level API authorization; five data scopes (all, current org, org + descendants, self only, custom orgs) |
| Sign-in & security | Password auth, CAPTCHA, login lockout, rate limiting; configurable TOTP 2FA and Cookie+CSRF sessions, plus optional SMS and WeCom/DingTalk/Feishu/GitHub/WeChat login |
| Operations & governance | Multi-app portal, dictionaries, system config, announcements, real-time notifications, operation/login/exception logs, and recycle bin |
| File management | Upload/download, signed direct URLs, chunked & resumable uploads, instant deduplicated upload, and optional S3-compatible storage |
| Excel import/export (optional package) | Template generation, data preview, cell-level validation, duplicate detection, error reports, and selectable export columns |
| Scheduled jobs | Cron, fixed-interval, and one-time triggers; C# code, HTTP, and SQL jobs (SQL jobs require explicit configuration opt-in), with logs, timeouts, retries, and failure alerts |
| Approval workflows (optional package) | Visual flow designer, dynamic forms, per-node field read/write rules, approval routing & add-signer/transfer/delegate, timeouts, and runtime monitoring |
| System integration (optional package) | External app credentials & API keys, open-API and data-scope grants, outbound call records, and transactional reliable delivery with retries and manual resolution |
| Frontend engineering | Independent Vue 3 and React 19 templates, Chinese/English i18n, light/dark themes, layout settings, domain components, and OpenAPI TypeScript generation |
| Data & deployment | SQLite, MySQL, SQL Server, PostgreSQL, multi-database connections, standalone Worker process, multi-replica Docker, health checks, and Redis cache extension |

Production security baselines and multi-replica scaling are covered in the [deployment guide](docs/deployment.md). Dispatching workflow messages to external systems requires registering a concrete outbound transport implementation; see the [workflow documentation](https://tenon.52moyu.net/guide/workflow).

## Screenshots

Click any thumbnail to view the full-size image.

<!-- Two per row using proportional thumbnails stored in the repo; keep full-size images and thumbnails in sync when adding rows. -->
<table>
  <tr>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/vue-admin.png"><img src="docs/screenshots/thumbs/vue-admin.png" alt="Vue user management" width="480"></a>
      <br>Vue user management
    </td>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/react-admin.png"><img src="docs/screenshots/thumbs/react-admin.png" alt="React user management" width="480"></a>
      <br>React user management
    </td>
  </tr>
  <tr>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/role-permissions.png"><img src="docs/screenshots/thumbs/role-permissions.png" alt="Role permissions" width="480"></a>
      <br>Role permissions
    </td>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/org-management.png"><img src="docs/screenshots/thumbs/org-management.png" alt="Organization management" width="480"></a>
      <br>Organization management
    </td>
  </tr>
  <tr>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/dictionary.png"><img src="docs/screenshots/thumbs/dictionary.png" alt="Dictionary management" width="480"></a>
      <br>Dictionary management
    </td>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/file-management.png"><img src="docs/screenshots/thumbs/file-management.png" alt="File management" width="480"></a>
      <br>File management
    </td>
  </tr>
  <tr>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/scheduled-jobs.png"><img src="docs/screenshots/thumbs/scheduled-jobs.png" alt="Scheduled jobs" width="480"></a>
      <br>Scheduled jobs
    </td>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/workflow-pending.png"><img src="docs/screenshots/thumbs/workflow-pending.png" alt="Pending approvals" width="480"></a>
      <br>Pending approvals
    </td>
  </tr>
  <tr>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/workflow-designer.png"><img src="docs/screenshots/thumbs/workflow-designer.png" alt="Process designer" width="480"></a>
      <br>Process designer
    </td>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/workflow-approval.png"><img src="docs/screenshots/thumbs/workflow-approval.png" alt="Approval details" width="480"></a>
      <br>Approval details
    </td>
  </tr>
  <tr>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/integration-apps.png"><img src="docs/screenshots/thumbs/integration-apps.png" alt="Application integrations" width="480"></a>
      <br>Application integrations
    </td>
    <td width="50%" align="center" valign="top">
      <a href="docs/screenshots/delivery-tasks.png"><img src="docs/screenshots/thumbs/delivery-tasks.png" alt="Reliable delivery" width="480"></a>
      <br>Reliable delivery
    </td>
  </tr>
</table>

The bottom row comes from the optional `TenonAdmin.Integration` package: external app credentials and API grants on the left, reliable-delivery task queues and retry records on the right. Enablement steps are in [System Integration](https://tenon.52moyu.net/guide/integration).

## Documentation and business example

The standalone [tenon-example](https://github.com/Tenon-Net/tenon-example) repository demonstrates how a real application organizes business code outside the framework: its backend references TenonAdmin via NuGet and its frontend builds a full CRM module on top of the admin template.

The [live demo](https://tenonadmin.52moyu.net/login) deploys a released version of `tenon-example` and follows its release cycle; to test unreleased changes on this repository's `dev` branch, run `MinimalHost` locally.

| Task | Documentation |
| --- | --- |
| Install packages, configure databases, and use project templates | [Getting started](https://tenon.52moyu.net/guide/getting-started) |
| Add a new business module from scratch | [Module guide](skills/new-module.md) · [All development Skills](skills/README.md) |
| Look up frontend components and page patterns | [Vue components](web/COMPONENTS.md) · [React components](web-react/COMPONENTS.md) |
| Replace or extend built-in services | [Service replacement and extension](skills/replace-service.md) |
| Wire up Excel import/export and approval flows | [Excel import/export](skills/wire-import-export.md) · [Approval workflows](https://tenon.52moyu.net/guide/workflow) |
| Understand backend layering, auth pipeline, and data layer | [Backend architecture](https://tenon.52moyu.net/backend/architecture) |
| Production settings, multi-replica deployment, and upgrades | [Deployment guide](docs/deployment.md) · [Changelog](CHANGELOG.md) |

<details>
<summary>Repository layout</summary>

```text
TenonAdmin/
├── backend/
│   ├── src/          Source for backend NuGet packages
│   ├── samples/      Local sample host and standalone Worker host
│   └── tests/        Backend unit and integration tests
├── web/              Vue 3 + Naive UI admin template
├── web-react/        React 19 + Ant Design 6 admin template
├── templates/        dotnet new backend project templates
├── skills/           Engineering guides and reference code (human & AI)
├── site/             VitePress documentation site source
└── docs/             ADRs, deployment guides, and upgrade notes
```

</details>

## Contributing

Active development takes place on `dev`. Submit bug reports or design proposals via [Issues](https://github.com/Tenon-Net/TenonAdmin/issues) with the package version, reproduction steps, and relevant logs; open pull requests against `dev`.

## Copyright and license

Copyright © Tenon-Net

Licensed under the [Apache License 2.0](LICENSE), permitting commercial use, modification, and distribution.

When distributing this project or derivative works, include a copy of the license, mark modified files, and retain applicable copyright, patent, trademark, and attribution notices in distributed source code (handling any `NOTICE` file per Section 4 of the license).

Third-party components and assets remain subject to their respective licenses.
