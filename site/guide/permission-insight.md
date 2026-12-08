# Permission Insight & Role Comparison Matrix

Employees often hold multiple roles with overlapping department data scopes. Clicking through one role drawer at a time makes it hard to answer why a user can access an endpoint or how two similar roles differ. TenonAdmin builds in **Permission Insight** (`/system/permission-insight`) for read-only tracing and anomaly detection alongside a **Role Comparison Matrix** for side-by-side editing, with all user visibility filtered by the caller's own organization data scope.

## Permission Insight: Three-Mode Lookup

Permission Insight lives at `/system/permission-insight` (built-in menu seed `Id = 158` and action seeds `159`–`163`) and connects the menu tree, role grants, and organization tree across three synchronized lookup modes:

- **By User**: Select an account to view its effective roles, an orthogonal relation tree (color-coding the granted paths across `App → Module → Menu → Button`), permission details grouped by module with granting role badges, and a color-coded organization data-scope tree.
- **By Role**: Inspect a single role's exclusive menus and buttons, configured data-scope rule, and active holder coverage.
- **By Permission**: Pick any menu or button node to trace upward through every granting role plus the active users and super-admins holding that permission.

Summary numbers and detail panels share two strict counting rules:

- **Consistent effective-permission count**: Counts only enabled, non-catalog menu/button nodes, and excludes soft-deleted users from holder counts so recycled accounts never inflate metrics.
- **200-holder cap per query**: Detail endpoints cap returned holder lists at 200 accounts (`HolderDisplayLimit = 200`). When truncated, the UI shows a notice while still displaying the exact total holder count.

## Quick Entry Points and Anomaly Checks

In daily operations, troubleshooting usually starts from a row in another screen. Three contextual shortcuts jump directly into the matching insight mode:

1. **User Management**: Use the **Inspect Permissions** row action to open the By User view pre-selected on that account.
2. **Menu Management**: Use **Inspect Grants** on any menu or button row to open By Permission for that node.
3. **Global Search**: Press `Ctrl+K` and type a `?` prefix to search users, roles, or permission routes and jump straight into Permission Insight.

A built-in **Anomaly Check** drawer summarizes six configuration risks at a glance:

| Check | Trigger Condition | Typical Remediation |
| --- | --- | --- |
| Unused roles | Enabled roles held by zero active users | Archive or disable retired business roles |
| Unassigned menus & buttons | Enabled non-catalog nodes granted to no enabled role | Assign to a role via the comparison matrix or remove unused menus |
| Unbound buttons | Enabled buttons with an empty `Permission` field | Bind the backend route code in Button Management |
| Users without active roles | Enabled non-super-admin users holding zero enabled roles | Review onboarding grants and assign a baseline role |
| Multi-role overlap users | Enabled users holding 3 or more enabled roles | Consolidate overlapping permissions into clearer roles |
| High-sensitivity grants | Menus flagged by high-sensitivity policy granted to non-super-admin roles | Require re-authentication or revoke broad role grants |

## Role Permission Comparison Matrix

When maintaining many similar job roles, editing one drawer at a time slows down reviews and hides drift. **Role Management** provides a toolbar switch between **List** and **Comparison Matrix** for cross-role editing in one screen:

- **Multi-role picker & defaults**: Choose any combination of roles in a searchable selector. When more than 8 roles exist, the matrix pre-selects the first 6 enabled roles and preserves your selection order in columns.
- **Differences-only filter**: Toggle the diff filter to collapse shared rows and show only menus and buttons where selected roles disagree.
- **Full route codes & catalog auto-pruning**: Permission cells wrap full route strings (such as `POST:/api/v1/sys/user`) so long prefixes never get clipped. Unchecking the last remaining child under a catalog automatically clears that empty parent catalog.
- **Unsaved guard & single-transaction save**: Switching back to list view with pending edits prompts for confirmation. Saving invokes `PUT /api/v1/sys/role/menus/batch` (seed `Id = 164`, protected by `[RolePermission]` and `[RequireReauth]`) inside one transaction and immediately invalidates permission caches for every affected user.

## Role Copying and Temporary Role Expiration

Alongside multi-role comparison, everyday role administration often calls for cloning an existing job template or granting time-bounded acting permissions that expire automatically:

- **Role copy (clone)**: `POST /api/v1/sys/role/{id}/copy` (seed button `Id = 166`) and the overridable `IRoleService.CopyAsync` clone core role metadata in a single transaction, optionally copying menu grants and data-scope rules. Both Vue and React role pages expose the copy dialog.
- **Temporary role expiration**: `sys_user_role` adds a nullable `ExpiresAt` column so each user-role assignment can carry an independent deadline (with `+7 days`, `+30 days`, and permanent presets in the UI). Auth cache TTLs automatically clamp to the user's nearest expiring grant, expired roles drop out of effective permissions automatically, and Permission Insight highlights remaining lifetimes and imminent expirations.

## Backend Endpoints, Data Scope, and Replaceability

Every insight and batch-save route carries `[RolePermission]`; super-admins bypass role checks while regular administrators must hold the corresponding endpoint permissions:

| Endpoint | Purpose | Auth & Isolation Notes |
| --- | --- | --- |
| `GET /api/v1/sys/rbac/insight/overview` | Modules, menus, orgs, role summaries, and health indicators | `[RolePermission]`; user health metrics filtered by data scope |
| `GET /api/v1/sys/rbac/insight/users` | Searchable paged list of visible users and role summaries | `[RolePermission]`; filtered by caller's `IDataScopeContext` |
| `GET /api/v1/sys/rbac/insight/user/{id}` | Trace effective menus, source roles, and org scope for one user | `[RolePermission]`; rejects targets outside caller's data scope |
| `GET /api/v1/sys/rbac/insight/role/{id}` | Trace granted menus, exclusive items, and visible holders | `[RolePermission]`; holder list scoped to caller visibility |
| `GET /api/v1/sys/rbac/insight/menu/{id}` | Reverse-trace granting roles and visible holders for a menu/button | `[RolePermission]`; holder list scoped to caller visibility |
| `PUT /api/v1/sys/role/menus/batch` | Batch-update menu grants across multiple roles in one transaction | `[RolePermission]` + `[RequireReauth]` |
| `POST /api/v1/sys/role/{id}/copy` | Clone role metadata plus optional menu grants and data scopes in one transaction | `[RolePermission]` |

::: tip Organization Scope Enforced on Read Diagnostics
Even when a department administrator is granted access to Permission Insight endpoints, all user searches, holder lists, and user-side health counts enforce `IDataScopeContext`, preventing visibility into sibling or parent organization accounts.
:::

`PermissionInsightService` (implementing `IPermissionInsightService`) is registered via `TryAddScoped` with `virtual` steps and natively accounts for both temporary role expirations (`SysUserRole.ExpiresAt`) and secondary organization memberships (`SysUserOrg`). Register a subclass or custom implementation before `AddTenonAdmin()` if your domain adds further rules; see [Replace Built-in Services](/guide/replace-service) for the override pattern.
