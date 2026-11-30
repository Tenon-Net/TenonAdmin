# Choosing a Frontend Template

TenonAdmin includes two admin frontend templates—Vue and React—that talk to the same backend API and follow the same permission and data conventions. Pick whichever stack your team knows best; you never need to install or deploy both.

## Comparing the two templates

Both templates generate API types from the backend's `/openapi/v1.json` using `npm run gen:api`, while keeping their components, state management, and project layout completely independent with no shared imports. They also use different default local dev ports, so you can run both side by side if you want to compare them live.

| Item | Vue template | React template |
|---|---|---|
| Source directory | `web/` | `web-react/` |
| Core stack | Vue 3 + Naive UI | React 19 + Ant Design |
| State management | Pinia | Zustand |
| Table wrapper | ProTable | DataTable |
| Local dev port | `5175` | `5174` |

Below is the **User Management** page in both templates connected to the same backend—navigation menu on the left, filters and data table in the center, and create/import/export actions above, all driven by identical permission rules (click either image to enlarge):

[![Vue + Naive UI User Management page](/screenshots/vue-admin.png)](/screenshots/vue-admin.png)

[![React + Ant Design User Management page](/screenshots/react-admin.png)](/screenshots/react-admin.png)

## How to choose

Base the choice on your team's existing stack and component familiarity:

- Choose `web/` if your team works with Vue 3 or already uses Naive UI.
- Choose `web-react/` if your team works with React 19 or prefers the Ant Design ecosystem.

If you have no strong preference, start one with the [Quick Start](/guide/getting-started), then compare it against the live demo or spin up the other template locally. Your frontend choice has zero impact on backend API design, role permissions, or data isolation.

Because the two templates are self-contained, once you pick one you only need to install dependencies, build, and deploy that directory—you can ignore or delete the other.

## Two ways to bring a template into your project

To try either template directly inside the cloned repository, follow the [Quick Start](/guide/getting-started). When you are ready to start your own project from a template, there are two common workflows:

### Option 1: Pull a standalone snapshot with degit

Use this if you want to maintain the frontend independently without keeping upstream Git history. Run the command for your chosen template:

::: code-group

```bash [Vue (web/)]
npx degit Tenon-Net/TenonAdmin/web my-web
```

```bash [React (web-react/)]
npx degit Tenon-Net/TenonAdmin/web-react my-web
```

:::

The downloaded folder is a clean project you can immediately initialize with `git init` and commit to your own repository. The trade-off is that it carries no upstream Git history, so pulling future official fixes or new pages means porting changes manually.

### Option 2: Fork the repository and sync upstream updates

Use this if your team wants to track new TenonAdmin frontend features and security fixes over time. Forking preserves full Git history so you can periodically merge updates from upstream. See [Syncing Upstream Updates (Fork)](/guide/sync-fork) for the workflow and tips for avoiding merge conflicts.

Whichever approach you choose, keep your frontend template version aligned with the backend `TenonAdmin` NuGet package version when upgrading.

## Next steps

Once you have picked a template, jump to the guide matching your role:

- **Frontend-only development**: start with [Vue Single-Page Quick Start](/frontend/getting-started) or [React Single-Page Quick Start](/frontend-react/getting-started) to learn the folder structure, HTTP layer, routing, and permissions.
- **Full-stack module development**: start with [Build a Backend Module](/guide/business-module) to create your API endpoints, then continue to [Build a Vue Page](/guide/frontend-page) or [Build a React Page](/guide/frontend-page-react).
