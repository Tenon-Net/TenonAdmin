# Docker 部署与多副本扩容

使用 Docker 可以把后端、前端、MySQL 和 Redis 统一编排运行；当业务并发增长或需要高可用时，可以在此基础上平滑扩展为多副本部署。开始前请先了解[生产配置与安全基线](/zh/guide/deployment/)中的必填配置项。

## 第一部分：单机 Docker 与 Docker Compose 部署

::: tip 选择对应的 Dockerfile
仓库根目录的 `Dockerfile` 用于从源码构建内置示例宿主 `MinimalHost`。如果你是通过 `dotnet new tenon-app` 创建的项目，模板根目录已经自带面向 NuGet 消费者的 `Dockerfile`，用于构建你自己的宿主项目，下面的运行与配置原则同样适用。
:::

### 1. 一键启动全栈

在项目根目录执行：

```bash
docker compose up -d --build
```

仓库自带的 `docker-compose.yml` 会拉起四个服务：`db`（MySQL 8.0）、`redis`（Redis 7）、`app`（ASP.NET Core 后端）和 `web`（Caddy，托管前端静态产物并反代 `/api` 与 `/health`）。启动后可以快速检查状态：

```bash
open http://localhost:8080                  # 打开前端页面
curl http://127.0.0.1:8081/health/ready     # 检查后端依赖就绪状态
docker compose logs app                     # 查看后端启动日志
```

### 2. 替换演示密码与密钥

`app` 容器默认运行在 `ASPNETCORE_ENVIRONMENT=Production` 下。为了便于本地快速体验，示例 `docker-compose.yml` 给密钥和初始密码加了 shell 默认值（`${VAR:-默认值}`），例如超级管理员 `superAdmin` 的默认密码：

```yaml
TenonAdmin__Seed__AdminPassword: ${TENON_ADMIN_PASSWORD:-Tenon@123456}
```

::: warning 正式部署前必须替换全部默认值
`TENON_JWT_SECRET`、`TENON_DB_PASSWORD`、`TENON_ADMIN_PASSWORD` 的默认值仅用于本地体验。上线前请通过同目录的 `.env` 文件或平台的密钥管理服务注入真实随机值，严禁沿用默认密码，也不要把 `.env` 提交到代码库。

如果希望首次启动由框架自动生成随机密码，删除 `TenonAdmin__Seed__AdminPassword` 这一行即可。首次建表写入种子时，应用会在控制台打印一次 16 位随机超管密码，可通过 `docker compose logs app` 查看并留存。
:::

### 3. 容器内前端与 HTTPS

示例中的 `web` 服务使用 Caddy。正式上线时，把 `web/Caddyfile` 中的站点地址从 `:80` 改为你的真实域名，并去掉 `auto_https off`，Caddy 会自动申请并续期 Let's Encrypt 证书。如果团队更习惯 nginx，仓库保留了 `web/nginx.conf`，将 `web/Dockerfile` 的运行阶段切回 `nginx:alpine` 即可。完整的 nginx 与 Caddy 代理说明见[传统部署](/zh/guide/deployment/traditional#反向代理部署)。

### 4. 容器打包与运行注意事项

| 注意事项 | 说明与做法 |
| --- | --- |
| **用 `.dockerignore` 防止本地密钥进入镜像** | 开发环境的 `data/` 目录里可能存有本地 SQLite 数据库（`admin.db`）和开发期自动生成的 JWT 密钥（`dev-jwt.key`）。仓库根的 `.dockerignore` 已排除该目录。切勿删除这项排除规则，否则 `COPY . .` 会把密钥打包进镜像，一旦推送镜像就会造成严重泄露。 |
| **确保数据卷目录可写** | 镜像默认以非 root 用户运行。使用 Docker 具名卷（如 `app-data`、`upload-data`）时，首次挂载会自动继承镜像目录的属主与写权限；若改为挂载宿主机目录（bind mount），需确保容器内运行用户对该目录有写入权限。 |
| **通过编排层执行健康检查** | 官方 `aspnet` 运行时镜像不包含 `curl` 或 `wget`，因此镜像内不定义 `HEALTHCHECK` 指令。请由 Docker Compose、Kubernetes 或负载均衡器直接探测 `/health`（存活）和 `/health/ready`（数据库与缓存就绪）。 |

## 第二部分：多副本水平扩容

当系统需要双机热备或横向扩容时，不能只简单增加容器数量，还必须同时解决共享缓存、雪花 ID 实例编号、共享文件存储、反向代理信任和冷启动初始化五个问题。

仓库提供了双副本编排示例和冒烟脚本，上线前可先在测试环境完整演练一遍：

```bash
docker compose -f docker-compose.yml -f docker-compose.scale.yml up -d --build
bash scripts/smoke-multi-replica.sh http://localhost:8080
```

### 1. 接入 Redis 共享缓存

进程内 `Memory` 缓存只在单个容器内有效。多副本场景下如果不切换为共享 Redis，会出现严重的状态不一致：

| 问题现象 | 产生原因 |
| --- | --- |
| **强制下线失效** | 会话缓存有效期长达数天。副本 A 吊销会话后清除了自己的内存，副本 B 的内存里仍保留「活跃」状态，导致请求打到副本 B 时继续放行。 |
| **回收权限或数据范围后仍生效** | 权限与数据范围缓存默认保留 20 分钟，未失效的副本仍按旧权限放行查询。 |
| **登录锁定与限流阈值翻倍** | 各副本独立计数，例如两副本时允许连续输错的次数会翻倍。 |
| **图形或短信验证码偶发校验失败** | 验证码在副本 A 生成，用户提交校验落在副本 B，导致找不到对应记录。 |

在自有宿主项目中接入 Redis 需要完成三步，缺一不可：

1. 安装 NuGet 包 `TenonAdmin.Caching.Redis`。
2. 在 `Program.cs` 中，于 `AddTenonAdmin()` **之前**调用 `builder.Services.AddTenonAdminRedisCache(builder.Configuration)`。
3. 配置 `TenonAdmin:Cache:Provider=Redis` 与 `TenonAdmin:Cache:RedisConnectionString`。

### 2. 为每个副本分配唯一的 `WorkerId`

雪花 ID 生成器使用 `TenonAdmin:Id:WorkerId`（范围 0–63）区分实例。如果两个副本使用相同的 `WorkerId`，在同一毫秒内生成主键可能发生冲突。

- **未显式配置时的自动分配**：容器之间无法通过宿主机文件锁协调编号，框架会通过共享数据库表 `sys_worker_lease` 按序自动申请未占用的编号并定时续租。
- **推荐显式指定以保证重启稳定**：若显式配置了重复编号，后启动的实例会直接拒绝启动。
  - **Docker Compose**：由于 `docker compose --scale` 无法为每个副本传入不同的环境变量，`docker-compose.scale.yml` 将第二个实例拆为独立的 `app2` 服务，显式分配 `TenonAdmin__Id__WorkerId: "1"`（与 `app` 的 `"0"` 区分）。
  - **Kubernetes**：推荐使用 `StatefulSet`，从 Pod 名称后缀（如 `app-0`、`app-1`）提取稳定序号注入 `TenonAdmin__Id__WorkerId`。

### 3. 使用共享文件存储

默认的本地文件存储 `LocalFileStorage` 和分片上传临时目录 `ChunkStorage` 都读写本地磁盘。多副本部署时，要么把正式文件存储切换到对象存储（例如安装可选包 `TenonAdmin.Storage.S3`，配置方式见[对象存储（S3 / OSS / MinIO）](/zh/guide/object-storage)），要么让所有后端副本挂载同一个共享可写存储（例如 Compose 共享具名卷，或 Kubernetes 的 `ReadWriteMany` 持久卷），否则下载请求落到另一台副本时会找不到文件。

::: warning 替换对象存储时仍需注意分片临时目录
即使你已启用 `TenonAdmin.Storage.S3` 或自行把 `IFileStorage` 替换为阿里云 OSS、AWS S3、MinIO，大文件分片上传在合并前仍会使用 `ChunkStorage`。如果业务开启了分片上传，仍需为 `ChunkStorage` 配置共享可写目录，或由负载均衡为上传会话配置黏性路由。
:::

### 4. 配置反向代理信任与端口隔离

多副本部署中，每个后端实例都必须配置受信代理，以便在经过网关或负载均衡后仍能拿到真实客户端 IP（详见[反向代理获取客户端真实 IP](/zh/guide/deployment/#反向代理获取客户端真实-ip)）：

```yaml
TenonAdmin__Api__ForwardedHeaders__Enabled: "true"
TenonAdmin__Api__ForwardedHeaders__KnownNetworks__0: 172.16.0.0/12
```

示例中后端的调试端口仅绑定在回环地址：

```yaml
ports:
  - "127.0.0.1:${TENON_API_PORT:-8081}:8080"
```

不要把它改成 `0.0.0.0`，否则局域网或公网主机可以绕过反向代理直接访问后端并伪造 IP 请求头。生产环境建议直接移除这个端口映射，所有流量统一经由反向代理或网关进入。

### 5. 冷启动避免多副本并发建表

自动建表与种子写入属于「检查后插入」，并非跨进程原子操作。如果多个副本同时在空库上首次启动，可能触发唯一键冲突导致其中部分实例启动失败。

- **Docker Compose**：通过 `depends_on` 配合 `condition: service_healthy`，等首个实例完成初始化并通过健康检查后再启动其余副本。
- **Kubernetes**：通过独立的初始化 Job 或手工 DBA 脚本先完成建表与迁移，再启动多副本业务工作负载。

如果不打算使用容器，可以参考[传统部署（单体 / 反向代理 / CDN）](/zh/guide/deployment/traditional)。
