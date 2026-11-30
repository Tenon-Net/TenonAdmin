# Core Concepts

Mixing framework code with business code is the fastest way to make an admin system painful to upgrade later. In TenonAdmin, the framework owns shared infrastructure—accounts, roles, menus, and permissions—while your project owns business fields, rules, and pages. Getting clear on the five concepts below makes everything that follows much easier.

## What the framework handles vs. what you write

Many open-source admin projects expect you to clone the entire repository and edit its source code directly. TenonAdmin ships its backend capabilities as NuGet packages instead: you install them into your own ASP.NET Core project and write only your business code.

- **Provided by the framework**: user and organization management, role and menu permissions, data-scope filtering, JWT authentication and session management, dictionaries and system settings, operation logs, and scheduled jobs.
- **Owned by your project**: business entities such as customers, orders, and products, along with their service logic, API controllers, and frontend pages.

Upgrading the backend usually means bumping the NuGet package version. The frontend ships as two independent source templates—Vue and React. Pick one, add your business pages inside it, and ignore the other.

You will see three terms come up throughout the documentation:

- **Kernel**: the set of backend NuGet packages provided by TenonAdmin.
- **Host**: your own ASP.NET Core startup project (the one containing `Program.cs`).
- **Application assemblies**: the assemblies containing your own entities, services, and controllers. Once you register them in `ApplicationAssemblies`, the framework discovers your tables and controller routes automatically. See [Build a Backend Module](/guide/business-module).

## Role permissions and data permissions

Admin systems have two distinct permission layers that must be understood and configured separately:

- **Role permissions (what a user can do)**: controls whether a user can open a page, click a button, or call an endpoint.
- **Data permissions (which rows a user can see)**: controls which database records are returned when calling the same query endpoint.

Take a Customer Management screen as an example: both a sales rep and a sales manager can open the same customer list and create customers. However, the sales rep only sees customers they created, the sales manager sees everyone's customers in their department, and the finance director sees customers across the entire company. Same role permissions, different data permissions.

| Business question | Concept | Customer Management example |
|---|---|---|
| Who is signing in? | User | Login account of a sales rep or manager |
| Which pages and APIs can they access? | Roles, menus, and API permissions | Can view and create customers, but cannot delete them |
| Which rows appear in the same list? | Role data scope | Self only, own org, own org and sub-orgs, selected orgs, or all |
| Which department owns this record? | Creator org and creator user | Automatically populated from the current user's org and ID on insert |

TenonAdmin uses Role-Based Access Control (RBAC): you assign menus, buttons, and data scopes to roles, then assign roles to users.

::: tip Hiding a button is not security
Frontend menus and buttons only control what appears in the UI. Every protected backend endpoint verifies permissions independently, so anyone bypassing the UI with direct HTTP requests is still blocked. During development and testing, always test permissions with a regular user account—the super administrator bypasses role permission checks.
:::

## What happens during a request

When a user opens the customer list in the browser, the request moves through four stages on the backend:

1. **Authentication**: the frontend sends the `Bearer` token obtained at sign-in. The backend validates the token and session state, returning `401` immediately if the token has expired or the session has been revoked.
2. **Role authorization**: controller actions marked with `[RolePermission]` automatically use their normalized route as the permission code, such as `GET:/api/v1/sample/doc`. If none of the user's roles has been granted that route, the backend returns `403`.
3. **Data scope calculation**: the framework merges the data scopes of all roles assigned to the user and writes the result to `IDataScopeContext`. Subsequent queries against protected business tables automatically append the corresponding filter conditions.
4. **Uniform response wrapping**: standard endpoints return a `Result<T>` envelope, and business errors return numeric `ErrorCode` values that the frontend translates into localized messages. Binary endpoints such as file downloads return the file stream directly.

For the full pipeline order and middleware extension points, see [Request Pipeline](/backend/request-pipeline).

## Entity base classes, automatic auditing, and soft delete

At the data layer, TenonAdmin accesses the database through `SqlSugarScope`. When creating a new business entity, choose its base class based on whether records need organization-level isolation:

- **Inherit `BaseEntity`**: for globally shared tables such as dictionaries, system settings, and product categories. Provides primary key `Id`, soft-delete flag, and creation/update audit fields.
- **Inherit `DataEntity`**: for organization-scoped business tables such as customers, contracts, and expense claims. Extends `BaseEntity` with `CreateOrgId`, so queries automatically filter rows according to the current user's data scope.

Your business code only needs to set domain fields like customer name or amount. The framework automatically populates and maintains these fields on insert and update:

- Primary key `Id` (generated with the Snowflake algorithm)
- `CreateTime`, `CreateUserId`, `CreateOrgId`
- `UpdateTime`, `UpdateUserId`

Soft delete is enabled by default: deleting a record sets its deletion flag, and normal queries automatically exclude soft-deleted rows.

::: warning Write operations also need protection against unauthorized access
Global query filters apply only to `SELECT` queries. When updating or deleting a `DataEntity` through the framework repository (`IRepository<T>`), the framework verifies that the target record falls within the current user's data scope. If you bypass the repository and write raw SQL or call `Db.Updateable` / `Db.Deleteable` directly, you must verify data ownership yourself. See [Multi-Org Data Permissions](/backend/data-scope) and [Data Layer, Entities & Auditing](/backend/data-layer).
:::

Because primary keys use Snowflake IDs, multi-instance backend deployments must assign a distinct `WorkerId` to each instance to prevent ID collisions. See [Docker & Multi-Replica Scaling](/guide/deployment/docker) for setup details.

## Replacing default behavior without modifying source code

As your system grows, you may want to swap local file storage for object storage or write an extra third-party audit entry after sign-in. TenonAdmin supports customization without touching framework source code through three standard mechanisms:

| Common need | Extension approach |
|---|---|
| Replace an entire implementation (e.g., store files in Alibaba Cloud OSS or MinIO) | Implement the corresponding service interface to replace the default |
| Keep the main flow and adjust a single step (e.g., extra logging after sign-in) | Inherit the built-in service class and override its `virtual` method |
| Add your own business tables and endpoints | Write them in your own project and register the assembly in `ApplicationAssemblies` |

The underlying mechanism is straightforward: every built-in service is registered with `TryAdd*`, meaning "register the default implementation only if no implementation for this interface is already in the container." Registering your own service in `Program.cs` before calling `AddTenonAdmin()` makes your implementation win automatically. See [Replace Built-in Services](/guide/replace-service) for patterns and examples.

## Package layering overview

Most business projects only need to install the entry package `TenonAdmin` and never need to worry about internal sub-packages. When troubleshooting dependencies or building framework-level extensions, use the table below as a map:

| NuGet package | Responsibility |
|---|---|
| `TenonAdmin.Core` | Interfaces, options, common result types, and error codes; no dependency on SqlSugar or ASP.NET Core |
| `TenonAdmin.SqlSugar` | Database access wrappers, entity base classes, CodeFirst table creation, and seed initialization |
| `TenonAdmin.Services` | Built-in domain entities, business services, role permissions, and data-scope implementation |
| `TenonAdmin.AspNetCore` | DI registration, authentication, built-in controllers, and request filters |
| `TenonAdmin` | Entry meta-package referencing the host integration layer and bringing in all required dependencies |

Dependencies always flow in one direction: `AspNetCore → Services → SqlSugar → Core`. See [Architecture & Project Structure](/backend/architecture) for full details.

If your application also needs to integrate with an ERP, warehouse system, or external partner, you can install the optional [System Integration](/guide/integration) extension package to issue dedicated app credentials, assign API permissions, and reliably deliver messages with retries inside transactions.
