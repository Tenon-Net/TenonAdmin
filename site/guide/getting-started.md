# Quick Start

You do not need a database server installed locally—with the .NET 10 SDK and Node.js, you can get TenonAdmin running in a few minutes. The backend defaults to SQLite and automatically creates the database, tables, starter menus, and a super administrator account on first launch.

Make sure you have the following tools ready before you begin:

- **.NET 10 SDK** and **Git**
- **Node.js 22.12 or later** (to run a frontend template)

Keep the frontend and backend on the same release version. If you install optional extension packages such as workflows or Excel import/export, match their version to the main `TenonAdmin` package as well. Release history is tracked in the [Changelog](/changelog); the repository's `dev` branch may include unreleased changes.

## Step 1: Run the sample and sign in

### 1. Start the sample backend

Run the following commands in a terminal (subsequent backend commands run from the repository root):

```bash
git clone --branch dev --single-branch https://github.com/Tenon-Net/TenonAdmin.git
cd TenonAdmin
dotnet run --project backend/samples/MinimalHost
```

Keep this terminal running. Once the console prints the `http://localhost:5100` listening address, the backend is ready. SQLite data files are stored under `backend/samples/MinimalHost/data/`.

On the first launch when the user table is empty, the console prints the super administrator account `superAdmin` along with a 16-character random password (excluding easily confused characters such as `0/O` and `1/l/I`):

```text
╔══════════════════════════════════════════════════════╗
║  TenonAdmin 首次启动,已创建超级管理员                  ║
║  账号: superAdmin
║  密码: xxxxxxxxxxxxxxxx
║  此密码仅本次显示,请登录后立即修改!                    ║
╚══════════════════════════════════════════════════════╝
```

::: warning The random password is printed only once
Copy and save this password right away. As long as at least one user exists in the database, subsequent restarts will neither generate another password nor overwrite existing accounts.

If you missed the password in a throwaway local test environment, stop the server, delete the database files under `backend/samples/MinimalHost/data/`, and run `dotnet run` again to reinitialize. Never delete databases in production—reset the password using an existing administrator account, and always take a backup first.
:::

### 2. Start a frontend and sign in

Open a second terminal at the repository root and start either frontend template. The Vue template uses Naive UI and the React template uses Ant Design. Both connect to the same backend, so you only need one:

::: code-group

```bash [Vue (web/)]
cd web
npm install
npm run dev
```

```bash [React (web-react/)]
cd web-react
npm install
npm run dev
```

:::

Once started, open the matching URL in your browser:

- Vue template: `http://localhost:5175`
- React template: `http://localhost:5174`

Sign in with `superAdmin` and the password you saved, and change the initial password after signing in. Open **User Management** in the left menu—seeing the administrator account listed confirms that the frontend and backend are wired up.

[![Vue User Management page, click to view full image](/screenshots/vue-admin.png)](/screenshots/vue-admin.png)

The local dev server automatically proxies `/api` and `/openapi` requests to `http://localhost:5100`, so no extra CORS setup is needed. If your backend runs on a different host or port, set the proxy target with the `TENON_API_TARGET` environment variable. If sign-in fails or the connection breaks, check that the backend terminal is still running and verify the password; see the [FAQ](/faq) for more troubleshooting steps.

## Step 2: Add TenonAdmin to your own project in three lines

After trying the sample, you can add TenonAdmin directly to your own ASP.NET Core project via NuGet:

```bash
dotnet add package TenonAdmin
```

Open `Program.cs`, register services before `Build()`, and map endpoints before `Run()`. The minimal working setup looks like this:

```csharp
using TenonAdmin.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddTenonAdmin(builder.Configuration);

var app = builder.Build();

app.MapTenonAdmin();

app.Run();
```

These two calls wire up the core setup:

- `AddTenonAdmin`: reads configuration and registers all built-in services, including database access, JWT authentication, role permissions, data permissions, caching, and audit logging.
- `MapTenonAdmin`: mounts the admin API routes, health check endpoints, and the OpenAPI document (exposed only in the `Development` environment).

Without any database configuration, TenonAdmin defaults to SQLite with in-memory caching, which works well for local development or single-instance deployments. If you plan to scale horizontally across multiple instances, see [Docker & Multi-Replica Scaling](/guide/deployment/docker) to configure Redis, shared storage, and instance worker IDs.

If you need finer-grained control over package dependencies, you can reference `TenonAdmin.AspNetCore`, `TenonAdmin.Services`, `TenonAdmin.SqlSugar`, or `TenonAdmin.Core` individually. See [Core Concepts](/guide/concepts) and [Architecture & Project Structure](/backend/architecture) for each layer's responsibilities.

> Before 1.0, some APIs may still evolve. Any breaking changes are documented in the [Changelog](/changelog).

## Step 3: Switch to a production database

By default, TenonAdmin uses SQLite with `Data Source=./data/admin.db` (resolved relative to the application root directory). Switching to a production database requires no C# changes—just set `DbType` and `ConnectionString` under `TenonAdmin:Database` in `appsettings.json`. Four databases are currently supported: `Sqlite`, `MySql`, `SqlServer`, and `PostgreSQL`.

```json
{
  "TenonAdmin": {
    "Database": {
      "DbType": "MySql",
      "ConnectionString": "Server=127.0.0.1;Port=3306;Database=tenon;User ID=root;Password=root;AllowPublicKeyRetrieval=true;SSL Mode=None;"
    }
  }
}
```

In containers or Linux environments, overriding settings with environment variables is often simpler (using double underscores `__` for nested keys):

```bash
TenonAdmin__Database__DbType='MySql'
TenonAdmin__Database__ConnectionString='Server=db;Port=3306;Database=tenon;User ID=...;Password=...'
```

This switches the primary database connection. If the same process also needs to connect to a separate log database or an existing business database, see [Configure Multiple Databases](/guide/multi-database).

::: warning Production never creates tables automatically
When `ASPNETCORE_ENVIRONMENT=Production`, the framework will **not** create or alter tables automatically even if CodeFirst is configured, preventing accidental schema changes against live data.

For an initial production deployment on an empty database, you can temporarily set `EnableCodeFirstInProduction: true` for the first run and then disable it, or have a DBA run the DDL scripts. See [Production Config & Security Baseline](/guide/deployment/) for the full go-live checklist.
:::

## Next steps

Once the basic setup is running, pick your next step:

- Understand the boundary between framework and business code: [Core Concepts](/guide/concepts)
- Copy a frontend template into your own project: [Choosing a Frontend Template](/guide/frontend-templates)
- Build your first CRUD feature end to end: [Build a Backend Module](/guide/business-module)

## Appendix: Health endpoints and manual sign-in debugging

In automated deployments, CI pipelines, or connectivity troubleshooting, you can verify backend health and authentication directly with `curl`.

### 1. Check the three basic endpoints

```bash
# Liveness probe: checks only that the process is alive, without touching external dependencies
curl http://localhost:5100/health

# Readiness probe: returns Healthy when both database and cache are reachable
curl http://localhost:5100/health/ready

# OpenAPI document: mounted only in Development, used by the frontend to generate API types
curl http://localhost:5100/openapi/v1.json
```

The first two endpoints return `Healthy` when everything is working; `/openapi/v1.json` returns the OpenAPI specification JSON. In production, OpenAPI is disabled by default, so receiving `404` there is expected security behavior.

### 2. Set a fixed initial password for local development or CI

In shared team environments, CI pipelines, or workflows where you frequently reset the local database, you can avoid copying the random password from the console by creating a local config file from the example:

1. Copy `backend/samples/MinimalHost/appsettings.Development.json.example` and rename it to `appsettings.Development.json`.
2. Set `Seed:AdminPassword` inside it:

```json
{
  "TenonAdmin": {
    "Seed": {
      "AdminAccount": "superAdmin",
      "AdminPassword": "your-password"
    }
  }
}
```

`appsettings.Development.json` is listed in `.gitignore` and will not be committed to version control. With this set, first launch skips random password generation and creates the super administrator with your configured credentials. As before, this setting only runs when the `sys_user` table is empty and cannot reset an existing account's password.

### 3. Sign in and call a protected endpoint with curl

Graphical CAPTCHA is off by default (`Security:Captcha:Enabled` defaults to `false`), so you can sign in with just an account and password:

```bash
curl -X POST http://localhost:5100/api/v1/auth/login \
  -H "Content-Type: application/json" \
  -d '{"account":"superAdmin","password":"<your-password>"}'
```

On success, `data.accessToken` in the response body is your access token:

```json
{
  "code": 0,
  "data": {
    "accessToken": "eyJ...",
    "expiresAt": "...",
    "refreshToken": "...",
    "mustChangePassword": false
  }
}
```

The seeded super administrator is not forced to change its password on first login, so `mustChangePassword` is `false`. For regular users created by an administrator or accounts whose password was reset, this field is `true` and the frontend redirects them to the change-password screen.

Pass `accessToken` to call the built-in minimal protected endpoint `GET /api/v1/ping`:

```bash
curl http://localhost:5100/api/v1/ping \
  -H "Authorization: Bearer <accessToken>"
```

A successful response looks like this:

```json
{
  "code": 0,
  "data": {
    "pong": true,
    "account": "superAdmin",
    "at": "2026-07-01T08:00:00Z"
  }
}
```

If the token is missing, expired, or revoked by an administrator via forced logout, the API returns HTTP `401` with business error code `40006`. The super administrator token carries the `sadm` claim and bypasses role permission checks; regular users must have the route configured in **Menu Management** and granted in **Role Management** before calling protected endpoints.
