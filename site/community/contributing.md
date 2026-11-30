# Contributing and Testing Guide

All day-to-day pull requests to TenonAdmin target the `dev` branch (`main` is reserved for release merges) and must pass the build, lint, and automated tests covering the changed areas. Whenever backend OpenAPI contracts change, verify both the `web/` and `web-react/` frontend templates.

## Setting Up the Development Environment

The repository consists of three parts that can be developed and verified independently: `backend/` (the .NET 10 kernel and extension packages), `web/` (the Vue 3 + Naive UI template), and `web-react/` (the React 19 + Ant Design 6 template). Both frontends consume the same backend API without sharing source code.

1. Fork the repository, clone it locally, and cut your feature or fix branch from `dev`.
2. Report bugs or propose features through GitHub Issues using the appropriate template (Bug report, Feature request, or Question). For security vulnerabilities, use the private reporting channel at the bottom of this page.

To start the backend and both frontends together, run the helper script from the repository root: `./dev.sh` on macOS/Linux (stop with `./stop.sh`) or `dev.bat` on Windows (stop with `stop.bat`). The scripts start the backend on port `5100`, React on `5174`, and Vue on `5175`, writing logs to `.dev/`.

## Common Build and Verification Commands

### Backend (Run from the Repository Root)

The solution uses the `.slnx` format rather than `.sln`:

```bash
dotnet build backend/TenonAdmin.slnx -c Release
dotnet test backend/TenonAdmin.slnx                                              # uses SQLite by default
dotnet test backend/TenonAdmin.slnx --filter "FullyQualifiedName~DataScopeTests" # run a single test class
dotnet run --project backend/samples/MinimalHost                                 # zero-config run on http://localhost:5100
```

### Vue Frontend (Run from `web/`, Default Port `5175`)

```bash
npm run dev          # start Vite, proxying /api and /openapi to backend :5100 (override via TENON_API_TARGET)
npm run lint         # oxlint static check (npm run lint:fix to autofix)
npm run typecheck    # vue-tsc --noEmit type check
npm test             # vitest run unit tests
npm run build        # type check + production build
npm run gen:api      # regenerate src/api/schema.d.ts from a running backend's /openapi/v1.json
```

### React Frontend (Run from `web-react/`, Default Port `5174`)

```bash
npm run dev
npm run lint
npm run typecheck
npm test
npm run build        # tsc --noEmit && vite build
npm run gen:api
```

::: warning Do Not Hand-Edit `schema.d.ts`
Both `web/src/api/schema.d.ts` and `web-react/src/api/schema.d.ts` are generated from the backend OpenAPI specification. After modifying backend endpoints or DTOs, run `node scripts/check-contract-drift.mjs` from the repository root; it starts a test host and verifies that both frontend schemas are up to date.
:::

## Dependency Versioning and Build Configuration

Two MSBuild files at the root of `backend/` centralize dependency versions and packaging properties:

- **`backend/Directory.Packages.props`**: Enables Central Package Management (`ManagePackageVersionsCentrally=true`). Individual `.csproj` files declare `<PackageReference Include="..." />` without version attributes, while versions live in `<PackageVersion>` entries here. Some transitive dependencies are explicitly pinned to patched versions for security fixes—check the comments before upgrading them.
- **`backend/Directory.Build.props`**: Configures `TargetFramework` (`net10.0`), nullable reference types (`Nullable`), implicit global usings (`ImplicitUsings`), XML documentation generation (with `CS1591` suppressed), NuGet metadata, and SourceLink symbol packages. It sets `IsPackable` to `false` by default so only published packages under `src/` opt into packing while samples and test projects are excluded.

## Backend Test Infrastructure and Multi-Database Matrix

### Test Project Roles

`backend/tests/` contains the main test suite alongside several minimal hosts that simulate real consumers:

- **`TenonAdmin.Tests`**: The xUnit + `WebApplicationFactory` suite covering authentication, RBAC, data permissions, caching, import/export, scheduled jobs, replaceability, and extension package regressions.
- **`TenonAdmin.TestHost`**: A minimal business host that registers its own entities, seed data, and controllers (`SampleWidget`, `SampleDoc`, `CustomDictController`) through `options.ApplicationAssemblies.Add(typeof(Program).Assembly)` to verify real consumer mounting end to end.
- **`TenonAdmin.WorkflowTestHost` / `TenonAdmin.IntegrationTestHost`**: Dedicated test hosts verifying host integration and regressions for the optional workflow (`TenonAdmin.Workflow`) and system integration (`TenonAdmin.Integration`) packages.

### Multi-Database Testing and Database Isolation

`backend/tests/TenonAdmin.Tests/TestDb.cs` selects the test database from environment variables. Leaving them unset defaults to SQLite; to test another database, set `TENON_TEST_DBTYPE` and a server-level connection string without a `Database` segment:

| Database | `TENON_TEST_DBTYPE` | Connection String Environment Variable |
| --- | --- | --- |
| SQLite (default) | *(empty)* | Not required |
| MySQL | `MySql` | `TENON_TEST_MYSQL` |
| PostgreSQL | `PostgreSQL` | `TENON_TEST_POSTGRESQL` |
| SQL Server | `SqlServer` | `TENON_TEST_SQLSERVER` (include `TrustServerCertificate=True;Encrypt=False` locally if no trusted certificate is installed) |

Example running the full test suite locally against MySQL:

```bash
TENON_TEST_DBTYPE=MySql \
TENON_TEST_MYSQL="Server=127.0.0.1;Port=3306;User ID=root;Password=root;AllowPublicKeyRetrieval=true;SSL Mode=None;" \
dotnet test backend/TenonAdmin.slnx
```

For non-SQLite databases, `TestDb` derives a separate database per test context to keep runs isolated:

- **Deterministic database names**: Each name is hashed with SHA-256 from the test's `identity` string and formatted as `tenon_it_<first 16 hex chars>`. Identical `identity` values always map to the same database—allowing tests such as second-startup idempotency to run reliably—while distinct cases never collide.
- **Automatic create and drop**: Because SqlSugar CodeFirst creates tables but not databases, `TestDb` connects directly to the database server using the native driver (`MySqlConnection`, `NpgsqlConnection`, or `SqlConnection`) to create and drop test databases before and after framework initialization.
- **Optional template-database acceleration**: When running full external database suites, you can set `TENON_TEST_MYSQL_TEMPLATE=1`, `TENON_TEST_POSTGRESQL_TEMPLATE=1`, or `TENON_TEST_SQLSERVER_TEMPLATE=1` so regular integration tests clone or restore from a pre-initialized template schema, cutting execution time substantially.

### Replaceability Contract Tests

`backend/tests/TenonAdmin.Tests/ReplaceabilityTests.cs` maintains **17 core replaceability contract tests** to ensure future refactoring never breaks consumer extension paths, covering:

- Replacing infrastructure and notification providers (`IPasswordHasher`, `ISmsSender`, `IEmailSender`, `IRealtimePublisher`).
- Pre-registration precedence for core services and scheduled jobs (verifying `TryAdd*` semantics and automatic discovery of business `IAdminJob` implementations).
- Replacing core Excel import/export interfaces (`IExcelReader`, `IExcelWriter`, `IExcelTemplateBuilder`, `IImportRunner`, `IDictTextResolver`).
- Subclassing built-in services to override individual `virtual` steps, and appending multiple `IExternalAuthProvider` implementations.
- Disabling built-in modules via `DisabledModules`, taking over built-in routes with consumer controllers, and verifying first-run business seeding plus second-startup idempotency.

Optional extension packages maintain their own replaceability suites as well: `WorkflowReplaceabilityTests` verifies `TenonAdmin.Workflow` service replacement, and `IntegrationReplaceabilityTests` verifies `TenonAdmin.Integration` service replacement. If any of these tests fail after changing DI registration or `TenonAdminSetup`, a consumer replacement contract has likely been broken—investigate the root cause rather than bypassing or removing assertions. See [Replaceability Design](/backend/replaceability) for the full design.

## CI Pipeline Coverage

Opening a PR triggers path-filtered GitHub Actions workflows (the required checks displayed on the PR page are authoritative):

- **Backend matrix (`backend-ci.yml`)**: Builds and tests in parallel across SQLite, MySQL, PostgreSQL, and SQL Server (`fail-fast: false`, so one failing database does not cancel the others), runs `RedisCacheTests` against a Redis container, and runs `template-smoke` to confirm a freshly scaffolded `dotnet new tenon-app` project restores and builds cleanly. Before pushing backend changes, aim to pass at least SQLite and MySQL locally.
- **Frontend checks (`web-ci.yml`, `web-react-ci.yml`)**: Run `lint`, Vitest unit tests, production builds, and dev-server smoke checks whenever `web/**` or `web-react/**` changes.
- **API contract check (`contract-drift.yml`)**: Verifies that generated `schema.d.ts` files in both frontends stay in sync whenever backend OpenAPI output changes.
- **End-to-end and container smoke tests (`frontend-e2e.yml`, `docker-smoke.yml`)**: Cover Vue and React browser integration plus single-replica empty-database initialization and two-replica cross-instance session revocation, rate-limit counters, and node ID allocation.

## Pull Request Workflow

1. Create a working branch from `dev` and keep each PR focused on a single topic.
2. Write commit messages in English following Conventional Commits (such as `fix(web): hide permission-gated buttons for users without access`); see [Git Commit Conventions](/standard/commit).
3. Run the build, static checks, and tests locally for every affected area.
4. Open a PR targeting `dev` describing the motivation, scope of impact, and local verification performed. If you collaborate with an AI coding assistant, see [AI-Assisted Development (Agent Skills)](/community/agent-skills).

## Reporting Security Vulnerabilities

**Do not report security vulnerabilities through public issues.** Because TenonAdmin ships as NuGet packages with built-in authentication, RBAC, and data permissions, publicly disclosing an unpatched flaw puts every downstream deployment at risk.

Submit vulnerability reports through [GitHub private vulnerability reporting](https://github.com/Tenon-Net/TenonAdmin/security/advisories/new). Maintainers will respond within 7 days to coordinate remediation and disclosure. See [SECURITY.md](https://github.com/Tenon-Net/TenonAdmin/blob/main/SECURITY.md) for the full policy.

## Open Source License

TenonAdmin is licensed under the [Apache License 2.0](https://github.com/Tenon-Net/TenonAdmin/blob/main/LICENSE). Contributions submitted to the repository are licensed under the same terms by default.
