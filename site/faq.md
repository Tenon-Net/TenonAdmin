# FAQ

When sign-in fails, start by checking how you launched the app and where the initial password came from. When startup fails, read the console error for the specific config key, database table, or column mentioned. Below are the most common issues during development and deployment along with where to dig deeper.

## Which account and password should I use on first launch?

The default super administrator account is `superAdmin`, and its initial password depends on how you started the backend:

- **Running MinimalHost from a fresh repository clone**: the repo only commits `appsettings.Development.json.example`; the real `appsettings.Development.json` is listed in `.gitignore`. Because of that, a fresh clone generates a random password on first launch (see next bullet). If you prefer a fixed local password, copy the example file to `appsettings.Development.json` and set `Seed:AdminPassword` (the repo's local dev convention is `Aa123456`, which the frontend dev mode pre-fills automatically). Once configured, no random password is printed and the console only logs `已按配置创建超级管理员`.
- **Zero-config or production first launch (no `Seed:AdminPassword` configured)**: the backend generates a 16-character random password (excluding easily confused characters such as `0/O` and `1/l/I`) and prints it in a bordered `Warning`-level banner. **This password is displayed only on the initial launch that creates the admin account**:

```text
╔══════════════════════════════════════════════════════╗
║  TenonAdmin 首次启动,已创建超级管理员                  ║
║  账号: superAdmin
║  密码: xxxxxxxxxxxxxxxx
║  此密码仅本次显示,请登录后立即修改!                    ║
╚══════════════════════════════════════════════════════╝
```

- **Docker Compose demo (`docker-compose.yml` at the repository root)**: controlled by the `TENON_ADMIN_PASSWORD` environment variable, defaulting to `Tenon@123456`, which you can override in a `.env` file in the same directory.

For CI or automated tests that need a predictable password, set `Seed:AdminPassword` before starting the app:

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

Random generation only triggers when `AdminPassword` is left blank. In addition, admin seeding runs only once when the `sys_user` table is empty—as soon as any user exists in the table, changing this setting will not overwrite or reset existing passwords.

## What if I missed the first-run log and lost the random password?

The database stores only password hashes, so the plaintext password cannot be recovered. How to recover depends on the environment:

- **Environments where data must be kept (staging, production)**: never truncate `sys_user` or drop the database. If another administrator account is available, sign in and reset the password from the UI. If no administrator account is accessible, take a database backup first and have an operator follow your security recovery procedure.
- **Throwaway local test environments**: stop the backend process, delete the local SQLite database file (such as the `.db` file under `backend/samples/MinimalHost/data/`), configure `Seed:AdminPassword` in `appsettings.Development.json`, and restart to reinitialize.

## Why is `appsettings.Development.json` not in the repository?

It is excluded by `.gitignore` so developers do not accidentally commit local database connection strings, JWT secrets, or other sensitive settings to version control.

You do not need this file to run the app: it defaults to local SQLite and automatically initializes tables and seed data. Whenever you want a fixed password, a local MySQL connection, or custom debug secrets, copy `backend/samples/MinimalHost/appsettings.Development.json.example` and rename it.

## Where do I find guides on databases, frontend type generation, CORS, and deployment?

These frequent topics each have dedicated documentation—jump straight to the one you need:

| Question or task | Documentation |
|---|---|
| Switch from SQLite to MySQL / SqlServer / PostgreSQL | [Quick Start: Switch to a production database](/guide/getting-started) |
| Connect to a log database or legacy business database in the same process | [Configure Multiple Databases](/guide/multi-database) |
| `npm run gen:api` fails or misses new endpoints (backend must be running first) | [Vue API Contract](/frontend/api-contract) / [React API Contract](/frontend-react/api-contract) |
| How the local `/api` proxy works and whether production needs CORS | [Vue Requests & Error Handling](/frontend/request) / [React Requests & Error Handling](/frontend-react/request) |
| Difference between `/health` and `/health/ready`, or why `/openapi` returns 404 in production | [Production Config & Security Baseline](/guide/deployment/) and [Health Checks & Ops Endpoints](/backend/ops) |
| `WorkerId` conflicts or out-of-sync caches in multi-replica deployments | [Docker & Multi-Replica Scaling](/guide/deployment/docker) |
| Enable graphical CAPTCHA, login lockout, or multi-factor authentication (MFA) | [Security Hardening & MFA](/backend/security-hardening) |

If these pages do not answer your question, search or open a thread in [GitHub Issues](https://github.com/Tenon-Net/TenonAdmin/issues). Including your .NET and Node.js versions, `TenonAdmin:Database:DbType`, whether you run single-instance or multi-replica, and a redacted stack trace helps narrow down the cause much faster.
