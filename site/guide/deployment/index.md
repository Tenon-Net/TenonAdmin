# Production Config & Security Baseline

Moving from local development to production comes down to two tasks: choosing how to host the frontend and backend, and working through the production security settings. The Vite dev proxy used during local development is not included in the production build, so your production deployment must explicitly route `/api` requests to the backend via either the backend process itself or a reverse proxy.

Frontend build commands below use the Vue template (`web/`); for the React template, replace `web/` with `web-react/`. Both templates output static assets to `dist/`.

## Choose a Deployment Model

The four common deployment models differ mainly in who serves the frontend static files and whether the frontend and backend share the same origin:

| Deployment Model | Who Serves Frontend | Same Origin | Best Fit | Detailed Steps |
| --- | --- | --- | --- | --- |
| Monolith | ASP.NET Core backend process | Yes | Internal systems where one process and one port are preferred | [Traditional Deployment](/guide/deployment/traditional#monolith-deployment) |
| Reverse proxy | nginx or Caddy | Yes | Existing reverse proxy/gateway, or centralized HTTPS certificate management | [Traditional Deployment](/guide/deployment/traditional#reverse-proxy-deployment) |
| Split cross-origin (CDN) | CDN or separate static domain | No | Static assets hosted on a CDN with CORS enabled on the API | [Traditional Deployment](/guide/deployment/traditional#split-cross-origin-deployment) |
| Docker & multi-replica | Containerized Caddy / external gateway | Yes | Docker, Kubernetes, or horizontal scaling | [Docker & Multi-Replica Scaling](/guide/deployment/docker) |

Both frontend templates send API requests to the same origin by default (`baseUrl` in `src/api/client.ts` is empty, and endpoint paths already start with `/api/v1`), so monolith, reverse-proxy, and standard container deployments do not require CORS. Enable CORS only when the frontend and API live on different origins.

Before deploying, build the frontend static assets locally or in CI:

```bash
cd web
npm ci
npm run build     # Outputs static files to web/dist/
```

## Production Checklist & Security Baseline

Verify every item below before going live. Missing a JWT secret will stop the application from starting outside the `Development` environment:

| Setting | Production Requirement & Notes |
| --- | --- |
| `TenonAdmin:Jwt:SecretKey` | **Required.** Outside `Development`, the app refuses to start if this is missing (in development, a key is auto-generated and saved to `./data/dev-jwt.key`). Provide a random string of at least 32 bytes via environment variables or a secret manager; never commit it to source control. |
| `TenonAdmin:Database` | Defaults to SQLite (`./data/admin.db`), which fits single-node, low-concurrency setups. For concurrent production writes or multi-replica deployments, switch `DbType` and `ConnectionString` to MySQL, SqlServer, or PostgreSQL. |
| `TenonAdmin:Seed:AdminPassword` | Applies when built-in seed data is first written. If omitted, the app generates a random 16-character super-admin password and prints it once in the startup log—save it immediately. Set this explicitly if you want a known initial password. |
| `TenonAdmin:Upload:RootPath` | Defaults to `./wwwroot/upload`. Mount it on persistent storage so redeployments do not wipe uploaded files. In monolith deployments (where the backend serves static files), you **must move it outside `wwwroot`** so uploaded files cannot be downloaded anonymously. |
| `TenonAdmin:Cache:Provider` | Single-instance deployments can stay on the default `Memory` cache. Multi-replica deployments must switch to `Redis`, install `TenonAdmin.Caching.Redis`, and call `AddTenonAdminRedisCache(builder.Configuration)` before `AddTenonAdmin()`—all three steps are required. |
| `TenonAdmin:Id:WorkerId` | Snowflake ID node number (`0`–`63`). Optional for a single node; multi-replica deployments must ensure every instance has a unique ID. See [Docker & Multi-Replica Scaling](/guide/deployment/docker). |
| HTTPS & OpenAPI | Always enable HTTPS in production via a reverse proxy, gateway, or TLS certificates. `/openapi/v1.json` is mounted only in `Development`; returning `404` in production is expected security behavior. |
| `TenonAdmin:Database:SlowSqlMillis` | Slow SQL warning threshold in milliseconds (default `1000`). Queries exceeding this threshold log at `Warning` level; failed SQL statements always log at `Error` level and cannot be turned off. Logs are emitted under category `TenonAdmin.Sql`. |

On Linux hosts and in containers, inject these settings using double-underscore environment variables:

```bash
TenonAdmin__Jwt__SecretKey='<replace-with-at-least-32-byte-random-secret>'
TenonAdmin__Database__DbType='MySql'
TenonAdmin__Database__ConnectionString='Server=db;Port=3306;Database=tenon;User ID=app;Password=***;'
TenonAdmin__Upload__RootPath='/data/upload'
```

## Getting the Real Client IP Behind a Reverse Proxy

Whenever the backend sits behind a reverse proxy or load balancer (nginx, Caddy, Traefik, cloud SLB, Kubernetes Ingress, etc.), configure `TenonAdmin:Api:ForwardedHeaders`:

```json
{
  "TenonAdmin": {
    "Api": {
      "ForwardedHeaders": {
        "Enabled": true,
        "KnownProxies": [ "10.0.0.8" ],
        "KnownNetworks": [ "172.16.0.0/12" ]
      }
    }
  }
}
```

Equivalent environment variables (commonly used in container deployments):

```bash
TenonAdmin__Api__ForwardedHeaders__Enabled='true'
TenonAdmin__Api__ForwardedHeaders__KnownNetworks__0='172.16.0.0/12'
```

Why this configuration matters:

- **What breaks if it is disabled**: every request appears to come from the proxy's IP address. All users end up sharing one per-IP rate-limit bucket, IP-based brute-force protection stops working properly, and login/audit logs record the proxy IP instead of the real client IP.
- **Why it is off by default and requires trusted proxies**: unconditionally trusting `X-Forwarded-For` lets an attacker spoof a fresh IP on every request to bypass rate limits or forge audit trails. When `Enabled: true`, you must configure at least one entry in `KnownProxies` (exact proxy IP) or `KnownNetworks` (CIDR range for the proxy network, useful in container networks); leaving both empty fails fast at startup.
- **Block direct access to the backend port**: trusted-proxy validation checks the immediate peer IP. If external clients or untrusted internal hosts can reach the backend port directly, they can still spoof forwarded headers. Bind the backend to a private network or loopback interface behind the proxy.

## Schema Upgrades & Seed Data

### CodeFirst Is Disabled by Default in Production

When `ASPNETCORE_ENVIRONMENT=Production`, the framework will not create or alter database tables even if `EnableCodeFirst: true` is set, respecting production DBA review workflows. If you want a specific rollout to allow automatic table creation or column additions, opt in explicitly:

```json
{
  "TenonAdmin": {
    "Database": {
      "EnableCodeFirstInProduction": true
    }
  }
}
```

Two common rollout scenarios:

- **First deployment against an empty database**: temporarily enable `EnableCodeFirstInProduction: true`, let the first boot create tables and seed data, then turn it back off—or let a DBA pre-create the missing tables reported in the startup error before starting the app.
- **Upgrading to a newer version that adds columns**: new kernel versions may add columns to existing tables (additive only—columns are never dropped or narrowed). Either back up the database and temporarily enable `EnableCodeFirstInProduction: true`, or have a DBA run `ALTER TABLE ... ADD COLUMN` based on the missing tables and columns listed in the startup error log.

::: tip Why Upgrade Columns Stay Nullable
Whenever the framework adds a column to an existing table, it defines the column as nullable. On databases such as SQL Server, adding a `NOT NULL` column without a default value to a populated table fails. Nullable columns leave historical rows as `NULL`, and application code falls back to default behavior on read. When a DBA adds columns manually, keep them nullable as well unless a `DEFAULT` constraint is included and historical rows are backfilled.
:::

::: warning Scope of Startup Schema Validation
If a production database is missing required tables or columns and CodeFirst is disabled, the app fails fast at startup and names the missing tables or columns rather than failing later during live traffic. However, startup validation only checks for missing tables and columns—it does not compare column types, lengths, or constraints. Always back up and review schema changes before upgrading.
:::

### Seed Data Sync on Upgrade

Built-in seed data checks records by primary key and only inserts rows that do not yet exist, so newly added menus and config entries are inserted automatically on upgrade. When a new version restructures built-in menus or module definitions, the framework uses the seed version stored in `sys_schema_version` to run a one-time built-in structure sync.

::: warning Built-in Menu Customizations May Be Reset on Upgrade
During a built-in structure sync, manual edits you made to built-in menu titles, sort order, or icons may be reset by the new version. Your custom business menus are not affected. Always read the target version's [Changelog](/changelog) and back up the database before upgrading.
:::

## Post-Deployment Checks & Rollback

### Quick Post-Deployment Checks

Right after deploying, run these checks before signing in through the browser to test menus and core workflows:

```bash
curl https://<your-domain>/health          # Expected: Healthy (process is alive)
curl https://<your-domain>/health/ready    # Expected: Healthy (database and cache are reachable)
curl -i https://<your-domain>/api/v1/ping  # Expected: 401 (API routing works; endpoint requires auth)
```

Note the difference between the two health endpoints:

- `/health` only checks that the application process is alive—use it for a Kubernetes `livenessProbe`.
- `/health/ready` checks actual database and cache connectivity—use it for a `readinessProbe` or load-balancer target health check.

Finally, verify that `https://<your-domain>/openapi/v1.json` returns `404` (confirming OpenAPI is disabled in production), then sign in to the admin UI and test navigation, API calls, and file uploads.

### Backup & Rollback Recommendations

Make three steps part of every production release: take a database snapshot, confirm the upload directory is persistent and backed up, and validate the release package in a staging environment first.

If you need to roll back a release, follow this order:

1. **Check database compatibility**: kernel upgrades mainly add nullable columns and are usually backward-compatible with the previous binary, but if the release included custom schema migrations, data backfills, or seed-structure changes, verify whether the previous version can safely read the current database and restore the pre-release snapshot if needed.
2. **Revert deployment artifacts**: switch back to the previous published binary and frontend `dist/` bundle for traditional deployments, or roll back to the previous image tag in Docker / Kubernetes.
3. **Re-verify health and core flows**: after the rollback starts, re-check `/health/ready`, login, and key write operations to confirm recovery.
