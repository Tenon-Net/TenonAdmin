# AI-Assisted Development (Agent Skills)

TenonAdmin includes built-in Agent Skills for AI coding assistants that capture repeatable workflows—creating entities, writing backend CRUD, building Vue or React pages, wiring import/export, and replacing built-in services—as structured guides. Whether you use Codex, Claude Code, or another AI tool, pointing your assistant at these skills helps it generate code that follows project conventions with less rework.

## Built-in Business Development Skills

Business development workflows live in the repository's `skills/` directory (see [`skills/README.md`](https://github.com/Tenon-Net/TenonAdmin/blob/main/skills/README.md) for the full index). The main skills are:

| Skill | Purpose | Typical Scenario |
| --- | --- | --- |
| `new-module` | End-to-end orchestration for a full module | Building a business module from scratch (entity → backend → OpenAPI sync → frontend → menus and permissions) |
| `create-entity` | Create a SqlSugar entity class | Adding a business table, choosing `BaseEntity` / `DataEntity`, adding indexes and comments |
| `create-crud-backend` | Build full backend CRUD | Generating models, service interface and implementation, error codes, DI registration, controller, and menu seed |
| `create-crud-frontend` | Build a Vue CRUD page (`web/`) | Generating types, API wrapper, localization, and a `ProTable` + `FormContainer` page |
| `create-crud-frontend-react` | Build a React CRUD page (`web-react/`) | Generating types, API wrapper, localization, and a `DataTable` + `FormContainer` + `<Can>` page |
| `create-page-variant` | Build non-flat page layouts | Tree tables, master-detail splits, sidebar filters, and conventional detail pages |
| `wire-import-export` | Add Excel import and export | Installing `TenonAdmin.Excel`, writing import/export profiles, mounting endpoints and permissions |
| `wire-integration` | Integrate with third-party systems | Open APIs (app credentials and data scope), outbound HTTP calls, and transactional reliable delivery |
| `create-job` | Add scheduled jobs | Implementing `IAdminJob`, registering handlers, configuring HTTP/SQL jobs and schedules |
| `replace-service` | Replace or extend built-in services | Customizing login steps, swapping password hashing, or taking over built-in routes |

To build a complete module from scratch, invoke `new-module` so it chains entity creation, backend implementation, OpenAPI type generation, and frontend pages in sequence. When you only need a single step, call that dedicated skill directly.

::: tip Distinguish "Business Module" vs. "System Module"
`new-module`, `create-entity`, `create-crud-backend`, and both frontend CRUD skills distinguish between two modes: **business module** (consumer projects extending TenonAdmin, placing code in business assemblies and `ext/` directories) and **system module** (maintaining the TenonAdmin kernel itself). State which mode applies before invoking a skill so generated paths and naming conventions match your project.
:::

## Vue Engineering Skills

The Vue template (`web/`) includes [vuejs-ai/skills](https://github.com/vuejs-ai/skills) under `.agents/skills/` as its general Vue engineering standard, covering `vue-best-practices` alongside dedicated skills for Vue Router, Pinia, component testing, runtime debugging, and reactive composables.

The two rule sets have clear boundaries: the Vue skills govern general Composition API, reactivity, and component-boundary patterns, while TenonAdmin's own repository standards govern API contracts, button permissions, localization, Naive UI wrappers, and the design system. `web-react/` is an independent template and does not use these Vue skills.

## Using Skills Across AI Tools

Root [`AGENTS.md`](https://github.com/Tenon-Net/TenonAdmin/blob/main/AGENTS.md) is the single shared instruction entry point for all AI tools (`CLAUDE.md` imports it directly). Each tool triggers skills as follows:

- **Codex**: Automatically discovers skills under `.agents/skills/`. Invoke them explicitly with commands such as `$new-module`, `$create-entity`, or `$create-crud-backend`, or describe what you need in natural language (for example, "create a product management module") so Codex matches the right skill automatically.
- **Claude Code**: Automatically discovers skill wrappers under `.claude/skills/`. Trigger them with slash commands such as `/new-module`, `/create-entity`, or `/replace-service`, or let Claude Code match them from natural language.
- **Other AI tools (Cursor, Windsurf, GitHub Copilot, etc.)**: If a tool does not support automatic skill discovery, reference the skill file paths directly in your prompt:

```text
Follow skills/create-entity.md and skills/create-crud-backend.md in business-module mode
to create a BizProduct entity and its corresponding backend CRUD.
```

If you are contributing to the TenonAdmin kernel itself, ask your assistant to read root `CONTEXT.md` and any architecture decision records under `docs/adr/` relevant to your change first so terminology and design stay consistent with the existing codebase.

## Required Verification After AI Code Generation

Skills eliminate most boilerplate, but you should still run automated checks and inspect key integration boundaries before committing AI-generated code:

1. **Backend build and tests**: From the repository root, run `dotnet build backend/TenonAdmin.slnx -c Release` and the relevant test classes with `dotnet test backend/TenonAdmin.slnx --filter "FullyQualifiedName~<TestClassName>"`. Whenever DI registration, assembly scanning, or controller mounting changes, also run `ReplaceabilityTests`.
2. **Sync OpenAPI types**: After modifying backend endpoints or DTOs, start the backend and run `npm run gen:api` in the affected frontend directory, or run `node scripts/check-contract-drift.mjs` from the repository root to verify `schema.d.ts` across both frontends at once.
3. **Frontend checks and build**: In each modified template directory (`web/` or `web-react/`), run:

```bash
npm run lint
npm run typecheck
npm test
npm run build
```

4. **Manually check four handoff points that commonly drift**:
   - Permission codes match identically across backend routes, frontend directives/components (`v-auth` / `<Can>`), and menu seed data.
   - Every new `ErrorCode` `[MsgKey]` matches its Chinese and English locale keys verbatim.
   - Fixed IDs for business seed records sit in the `1000+` business range and do not collide with existing seeds.
   - New frontend business APIs, types, and locale files live in dedicated extension paths rather than editing built-in files directly.

To walk through the development flow manually, see [Build a Backend Module](/guide/business-module), [Replace Built-in Services](/guide/replace-service), and [Contributing and Testing Guide](/community/contributing).
