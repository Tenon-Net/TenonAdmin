# Docker & Multi-Replica Scaling

Docker lets you run the backend, frontend, MySQL, and Redis as a single coordinated stack, and gives you a clear path to multi-replica deployments when concurrency grows or high availability is required. Review the required production settings in [Production Config & Security Baseline](/guide/deployment/) before getting started.

## Part 1: Single-Host Docker & Docker Compose

::: tip Picking the Right Dockerfile
The `Dockerfile` at the repository root builds the built-in sample host `MinimalHost` from source. If you created your project with `dotnet new tenon-app`, the generated project already includes a NuGet-consumer `Dockerfile` at its root for building your own host project. The runtime and configuration practices below apply to both.
:::

### 1. Start the Full Stack

Run from the project root:

```bash
docker compose up -d --build
```

The repository's `docker-compose.yml` starts four services: `db` (MySQL 8.0), `redis` (Redis 7), `app` (ASP.NET Core backend), and `web` (Caddy serving the frontend static bundle and proxying `/api` and `/health`). Verify the stack once the containers are up:

```bash
open http://localhost:8080                  # Open the frontend UI
curl http://127.0.0.1:8081/health/ready     # Check backend dependency readiness
docker compose logs app                     # Inspect backend startup logs
```

### 2. Replace Demo Passwords and Secrets

The `app` container runs with `ASPNETCORE_ENVIRONMENT=Production` by default. To make local evaluation quick, the sample `docker-compose.yml` provides shell fallback values (`${VAR:-default}`) for secrets and initial credentials—such as the default password for `superAdmin`:

```yaml
TenonAdmin__Seed__AdminPassword: ${TENON_ADMIN_PASSWORD:-Tenon@123456}
```

::: warning Replace Every Default Secret Before Going Live
The fallback values for `TENON_JWT_SECRET`, `TENON_DB_PASSWORD`, and `TENON_ADMIN_PASSWORD` are strictly for local testing. Before deploying to production, inject real random secrets via a local `.env` file or your platform's secret manager—never reuse demo defaults, and never commit `.env` to source control.

If you prefer a random super-admin password generated on first boot, remove the `TenonAdmin__Seed__AdminPassword` line. When the database is first seeded, the backend prints the generated 16-character password once to stdout, which you can retrieve with `docker compose logs app`.
:::

### 3. Frontend Proxy & HTTPS Inside Containers

The sample `web` service runs Caddy. For production, change the site address in `web/Caddyfile` from `:80` to your real domain and remove `auto_https off` so Caddy obtains and renews Let's Encrypt certificates automatically. If your team prefers nginx, the repository keeps `web/nginx.conf`—switch the runtime stage of `web/Dockerfile` back to `nginx:alpine`. For complete nginx and Caddy proxy configuration details, see [Traditional Deployment](/guide/deployment/traditional#reverse-proxy-deployment).

### 4. Container Packaging & Runtime Notes

| Topic | Details & Practice |
| --- | --- |
| **Keep local secrets out of images with `.dockerignore`** | A local `data/` directory can hold your dev SQLite database (`admin.db`) and auto-generated dev JWT key (`dev-jwt.key`). The repository's `.dockerignore` excludes `data/`. Never remove this exclusion, or `COPY . .` will bake secrets into the image and expose them if pushed to a registry. |
| **Make sure mounted volumes are writable** | The image runs as a non-root user by default. Docker named volumes (such as `app-data` and `upload-data`) automatically inherit ownership and write permissions from the image directory on first mount. If you switch to host bind mounts, ensure the container user has write permission on the host directory. |
| **Run health checks from the orchestrator** | The official `aspnet` runtime image does not include `curl` or `wget`, so the Dockerfile omits `HEALTHCHECK`. Let Docker Compose, Kubernetes, or your load balancer probe `/health` (liveness) and `/health/ready` (database and cache readiness) directly. |

## Part 2: Multi-Replica Horizontal Scaling

Running active-active replicas or scaling horizontally requires more than raising the replica count. You must handle five things together: shared caching, unique Snowflake `WorkerId` values, shared file storage, trusted reverse-proxy headers, and serialized cold-start schema initialization.

The repository ships a two-replica Compose override and a smoke-test script so you can rehearse the setup in staging before going live:

```bash
docker compose -f docker-compose.yml -f docker-compose.scale.yml up -d --build
bash scripts/smoke-multi-replica.sh http://localhost:8080
```

### 1. Switch to Shared Redis Cache

The in-process `Memory` cache lives inside a single container. Running multiple replicas without switching to shared Redis causes serious state drift:

| Symptom | Cause |
| --- | --- |
| **Forced logout does not take effect** | Session cache entries live for days. Replica A clears its own memory on revocation, while Replica B still holds the session as active and keeps allowing requests. |
| **Revoked permissions or data scopes still apply** | Permission and data-scope caches live for 20 minutes by default, so replicas that did not see the invalidation keep authorizing old access. |
| **Login lockout and rate limits double** | Each replica tracks counters independently—two replicas allow twice as many failed attempts. |
| **Image or SMS captchas fail intermittently** | A captcha generated on Replica A cannot be found when the verification request lands on Replica B. |

Integrating Redis in your own host project requires all three steps:

1. Install the `TenonAdmin.Caching.Redis` NuGet package.
2. Call `builder.Services.AddTenonAdminRedisCache(builder.Configuration)` in `Program.cs` **before** `AddTenonAdmin()`.
3. Set `TenonAdmin:Cache:Provider=Redis` and `TenonAdmin:Cache:RedisConnectionString`.

### 2. Assign a Unique `WorkerId` per Replica

The Snowflake ID generator distinguishes nodes with `TenonAdmin:Id:WorkerId` (`0`–`63`). Two replicas sharing the same `WorkerId` can generate colliding primary keys within the same millisecond.

- **Automatic allocation when omitted**: containers cannot coordinate via host file locks, so the framework claims an unused ID from the shared `sys_worker_lease` database table and renews the lease periodically.
- **Explicit assignment recommended for restart stability**: if two instances are explicitly given the same `WorkerId`, the second instance refuses to start.
  - **Docker Compose**: because `docker compose --scale` cannot pass distinct environment variables to each replica, `docker-compose.scale.yml` defines a separate `app2` service with `TenonAdmin__Id__WorkerId: "1"` (distinct from `app`'s `"0"`).
  - **Kubernetes**: use a `StatefulSet` and extract the stable ordinal suffix from the Pod name (such as `app-0`, `app-1`) to populate `TenonAdmin__Id__WorkerId`.

### 3. Use Shared File Storage

Both the default `LocalFileStorage` and the chunked-upload temporary directory `ChunkStorage` write to local disk. In a multi-replica deployment, either switch file persistence to object storage (for example with `TenonAdmin.Storage.S3`; see [Object Storage (S3 / OSS / MinIO)](/guide/object-storage)) or mount the same shared writable volume across all replicas (such as a shared Compose named volume or a Kubernetes `ReadWriteMany` PersistentVolume), so download requests landing on any replica can find uploaded files.

::: warning Chunk Storage Still Matters with Object Storage
Even after enabling `TenonAdmin.Storage.S3` or replacing `IFileStorage` with Alibaba Cloud OSS, AWS S3, or MinIO, large chunked uploads still stage chunks in `ChunkStorage` before merging. If chunked uploads are enabled, either mount shared writable storage for `ChunkStorage` or configure sticky sessions on the load balancer for upload traffic.
:::

### 4. Configure Trusted Proxies & Isolate Backend Ports

Every backend replica must trust the proxy network so it can read the real client IP behind a gateway or load balancer (see [Getting the Real Client IP Behind a Reverse Proxy](/guide/deployment/#getting-the-real-client-ip-behind-a-reverse-proxy)):

```yaml
TenonAdmin__Api__ForwardedHeaders__Enabled: "true"
TenonAdmin__Api__ForwardedHeaders__KnownNetworks__0: 172.16.0.0/12
```

In the sample Compose file, the backend debug port binds strictly to loopback:

```yaml
ports:
  - "127.0.0.1:${TENON_API_PORT:-8081}:8080"
```

Do not change this to `0.0.0.0`—doing so lets LAN or internet hosts bypass the reverse proxy and spoof forwarded IP headers. In production, remove the host port mapping altogether so all traffic enters through the reverse proxy or gateway.

### 5. Avoid Concurrent Cold-Start Schema Creation

Automatic table creation and seed insertion follow a check-then-insert pattern and are not atomic across processes. Starting multiple replicas simultaneously against an empty database can trigger unique-key conflicts and crash some instances on boot.

- **Docker Compose**: use `depends_on` with `condition: service_healthy` so the first instance finishes initialization and passes its health check before additional replicas start.
- **Kubernetes**: run a dedicated init Job or apply DBA scripts before launching the multi-replica application workload.

If you are not deploying with containers, see [Traditional Deployment (Monolith / Proxy / CDN)](/guide/deployment/traditional).
