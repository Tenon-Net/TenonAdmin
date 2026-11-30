# 生产配置与安全基线

本地开发跑通后，把应用发布到生产环境需要做好两件事：选定前后端的托管方式，并逐项落实生产安全配置。开发阶段用来转发接口的 Vite 代理不会进入打包产物，因此线上环境必须明确由后端服务或反向代理把 `/api` 请求转发给后端。

下面的前端构建命令以 Vue 模板 `web/` 为例；使用 React 模板时将目录换成 `web-react/`，构建产物同样在 `dist/` 下。

## 先选择部署形态

四种常见部署方式的主要区别在于「谁托管前端静态文件」以及「前后端是否同源」：

| 部署形态 | 谁托管前端 | 前后端同源 | 适用场景 | 详细步骤 |
| --- | --- | --- | --- | --- |
| 单体部署 | ASP.NET Core 后端进程 | 是 | 内部系统，只维护一个进程和一个端口 | [传统部署](/zh/guide/deployment/traditional#单体部署) |
| 反向代理 | nginx 或 Caddy | 是 | 已有网关，或需要由代理统一管理 HTTPS 证书 | [传统部署](/zh/guide/deployment/traditional#反向代理部署) |
| CDN 跨源部署 | CDN 或独立静态域名 | 否 | 前端静态资源托管在 CDN，需配置 CORS | [传统部署](/zh/guide/deployment/traditional#前后端分离跨源部署) |
| Docker 与多副本 | 容器内 Caddy / 独立网关 | 是 | 使用 Docker、Kubernetes，或需要水平扩容 | [Docker 部署与多副本扩容](/zh/guide/deployment/docker) |

前端模板默认按同源方式请求后端（`src/api/client.ts` 中的 `baseUrl` 留空，接口路径自带 `/api/v1`），因此单体、反向代理和常规容器部署都不需要配置 CORS。只有前后端域名不同时才需要开启 CORS。

开始部署前，先在本地或 CI 中构建前端静态文件：

```bash
cd web
npm ci
npm run build     # 产物输出在 web/dist/
```

## 生产必查配置与安全基线

以下配置项在上线前必须逐项核对，其中 JWT 密钥缺失会直接阻止非开发环境启动：

| 配置项 | 生产要求与说明 |
| --- | --- |
| `TenonAdmin:Jwt:SecretKey` | **必填**。非 Development 环境未配置会直接拒绝启动（开发期会自动生成密钥写入 `./data/dev-jwt.key`）。生产需配置至少 32 字节的随机字符串，通过环境变量或密钥管理服务注入，严禁提交到代码库。 |
| `TenonAdmin:Database` | 默认使用 SQLite（`./data/admin.db`），适合单机低并发场景。生产有并发写入或多副本部署时，应切换为 MySQL、SqlServer 或 PostgreSQL（配置 `DbType` 和 `ConnectionString`）。 |
| `TenonAdmin:Seed:AdminPassword` | 首次写入内置种子时生效。若不配置，应用会生成一个 16 位随机超管密码并在启动日志中打印一次，请及时保存；如需指定初始密码，可显式配置该项。 |
| `TenonAdmin:Upload:RootPath` | 默认为 `./wwwroot/upload`。生产必须挂载到持久化存储目录，避免重新部署丢失文件；若使用单体部署（后端开启静态文件托管），**必须移出 `wwwroot`**，防止上传文件被匿名直接访问。 |
| `TenonAdmin:Cache:Provider` | 单实例可保留默认的 `Memory`。多副本部署必须改为 `Redis`，同时在宿主项目中安装 `TenonAdmin.Caching.Redis` 并在 `AddTenonAdmin()` 之前调用 `AddTenonAdminRedisCache(builder.Configuration)`，缺一不可。 |
| `TenonAdmin:Id:WorkerId` | 雪花 ID 实例编号（范围 0–63）。单机可不配；多副本部署需确保各实例编号不重复，详见[Docker 部署与多副本扩容](/zh/guide/deployment/docker)。 |
| HTTPS 与 OpenAPI | 生产环境必须通过反向代理、网关或证书配置启用 HTTPS。`/openapi/v1.json` 仅在 Development 环境挂载，生产环境默认关闭并返回 404，属于正常安全行为。 |
| `TenonAdmin:Database:SlowSqlMillis` | 慢 SQL 告警阈值，默认 `1000` 毫秒。超过阈值的 SQL 会输出 `Warning` 级别日志；执行失败的 SQL 始终输出 `Error` 日志且不可关闭。日志类别为 `TenonAdmin.Sql`，可按需调整日志级别。 |

在 Linux 服务器或容器中，以上配置均可通过双下划线格式的环境变量注入：

```bash
TenonAdmin__Jwt__SecretKey='请替换为至少32字节的随机密钥'
TenonAdmin__Database__DbType='MySql'
TenonAdmin__Database__ConnectionString='Server=db;Port=3306;Database=tenon;User ID=app;Password=***;'
TenonAdmin__Upload__RootPath='/data/upload'
```

## 反向代理获取客户端真实 IP

只要后端部署在任何反向代理或负载均衡器（nginx、Caddy、Traefik、云厂商 SLB、Kubernetes Ingress 等）之后，都必须配置 `TenonAdmin:Api:ForwardedHeaders`：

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

等价的环境变量写法（常用于容器部署）：

```bash
TenonAdmin__Api__ForwardedHeaders__Enabled='true'
TenonAdmin__Api__ForwardedHeaders__KnownNetworks__0='172.16.0.0/12'
```

为什么必须正确配置这一项：

- **不开启的后果**：后端看到的请求来源永远是代理服务器的 IP。这会导致所有用户共用同一个按 IP 限流额度、按 IP 的登录暴力破解防护失效，登录日志与审计日志里也无法记录真实用户地址。
- **为什么默认关闭且必须指定受信代理**：如果无条件信任客户端传来的 `X-Forwarded-For` 请求头，攻击者可以每次请求伪造不同 IP，从而绕过限流或嫁祸他人。因此开启 `Enabled: true` 后，必须至少填写一个 `KnownProxies`（精确代理 IP）或 `KnownNetworks`（代理所在 CIDR 网段，适合容器网络），留空会在启动时直接报错。
- **必须限制后端端口直连**：受信校验只认来源地址，如果公网或不可信内网能绕过代理直接连到后端端口，依然可能伪造转发头。反代之后的后端端口应仅监听内网或回环地址，不要暴露给外部网络。

## 数据库表结构升级与种子数据

### 生产环境默认禁止自动建表

当 `ASPNETCORE_ENVIRONMENT=Production` 时，即便配置了 `EnableCodeFirst: true`，框架默认也不会自动执行建表或修改表结构，以尊重生产数据库由 DBA 统一审核变更的流程。如果希望在特定发布中允许框架自动建表或补列，需要显式开启：

```json
{
  "TenonAdmin": {
    "Database": {
      "EnableCodeFirstInProduction": true
    }
  }
}
```

常见两种场景的处理方式：

- **空库首次上线**：可以临时开启 `EnableCodeFirstInProduction: true`，待首次启动完成建表与种子写入后再关闭；也可以按启动报错中提示的缺失表名，由 DBA 提前建表后再启动。
- **升级版本新增字段**：新版内核可能会给已有表新增字段（只加列，不删列也不缩窄列宽）。同样可以备份后临时开启 `EnableCodeFirstInProduction: true` 自动补列，或根据启动错误日志里的表名和列名由 DBA 执行 `ALTER TABLE ... ADD COLUMN`。

::: tip 为什么升级新增字段保持可空
框架向已有表新增字段时，数据库列一律定义为可空。以 SQL Server 为例，对已有数据的表直接追加没有默认值的 `NOT NULL` 列会执行失败；使用可空列后，历史记录值为 `NULL`，代码读取时会自动按默认逻辑兜底。DBA 手工加列时也建议保持可空，除非同时指定了 `DEFAULT` 并完成历史数据回填。
:::

::: warning 启动结构检查的适用范围
如果生产数据库缺表或缺列且未开启自动建表，应用会在启动阶段明确报错并指出缺失的表或列，避免把隐患拖到线上请求时才暴露。但启动检查只核对缺表和缺列，不检查列类型、长度或约束差异，因此数据库升级前仍应做好备份与变更审核。
:::

### 升级时的种子数据同步

内置种子数据默认按主键判断，只插入库里不存在的新记录，所以升级带来的新菜单或新配置项会自动写入。如果新版本调整了内置菜单的层级结构或模块配置，框架会通过 `sys_schema_version` 表记录的种子版本号触发一次内置结构同步。

::: warning 内置菜单改动可能在升级时被还原
执行内置结构同步时，你对框架自带菜单标题、排序或图标的手工修改可能会被新版本重置。业务自建菜单不受影响。升级前请务必阅读目标版本的[更新日志](/zh/changelog)并先备份数据库。
:::

## 上线自检与回滚建议

### 上线后快速自检

发布完成后，先依次执行以下检查，再打开浏览器登录后台验证菜单和核心业务：

```bash
curl https://<你的域名>/health          # 预期：Healthy（进程存活）
curl https://<你的域名>/health/ready    # 预期：Healthy（数据库与缓存连接正常）
curl -i https://<你的域名>/api/v1/ping  # 预期：401（API 路由转发正常，接口要求登录）
```

注意区分两个健康检查端点：

- `/health` 只检查应用进程本身是否存活，适合配置为 Kubernetes 的 `livenessProbe`。
- `/health/ready` 会实际检查数据库和缓存连通性，适合配置为 `readinessProbe` 或负载均衡摘除节点的依据。

最后确认访问 `https://<你的域名>/openapi/v1.json` 返回 `404`（确认生产已关闭 OpenAPI 文档），再登录后台检查菜单、接口与文件上传功能。

### 发布备份与回滚建议

生产发布前建议固定执行三步：备份数据库快照、确认上传目录已持久化并备份、在测试环境验证过当前升级包。

需要回滚应用版本时，请按以下顺序操作：

1. **评估数据库兼容性**：虽然内核升级以追加可空列为主，通常能兼容上一版代码，但如果本次发布包含业务自定义表结构修改、历史数据清洗或种子结构变更，回滚前必须确认旧版程序能否正常读取当前数据，必要时从发布前快照恢复数据库。
2. **回退部署产物**：传统发布切回上一版本的发布包与前端 `dist/` 产物；Docker 或 Kubernetes 部署切回上一版本的镜像标签。
3. **复核健康检查与核心流程**：回滚启动后重新检查 `/health/ready`、登录及关键写操作，确认服务恢复正常。
