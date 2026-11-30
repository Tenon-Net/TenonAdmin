# 健康检查与运维监控

服务上线后，容器编排平台需要判断实例是否存活与就绪，管理员也需要快速查看运行资源、排查 500 异常以及手动清理缓存。TenonAdmin 内置了匿名健康检查探针，以及受角色权限保护的服务器监控、异常日志与缓存清理端点。

## 排障入口速查

| 场景 | 使用端点或功能 | 排查方式 |
| --- | --- | --- |
| 容器或负载均衡探测服务状态 | `/health`、`/health/ready` | 存活探针看进程响应，就绪探针看数据库与缓存连通性 |
| 页面普遍变慢、怀疑资源不足 | 服务器监控 | 查看一次 CPU、内存、磁盘快照；长期趋势交给外部监控系统 |
| 接口返回 500 | 异常日志 | 复制记录中的 `TraceId`，在应用日志中检索同一次请求全过程 |
| 手工改库后页面仍显示旧数据 | 缓存清理 | 清理对应类型的缓存；若仍无变化再继续核查数据库与应用日志 |

内置运维端点用于快速获取第一手诊断信息，不替代 Prometheus、Grafana、ELK 等专业监控与日志平台。

## 健康检查探针

`MapTenonAdmin()` 会自动映射两个匿名健康检查端点，无需登录令牌，可直接配置给 Kubernetes、Docker Compose 或反向代理使用：

| 端点 | 用途 | 检查项 | 异常状态码 |
| --- | --- | --- | --- |
| `GET /health` | 存活探针（Liveness） | 仅确认进程能正常响应 HTTP，不检查外部依赖 | 进程无响应或非 200 |
| `GET /health/ready` | 就绪探针（Readiness） | 执行带 `ready` 标签的依赖检查，包括 `db` 与 `cache` | 任一依赖失败返回 `503` |

就绪探针包含两项实际依赖检查：

- **`db`（`DatabaseHealthCheck`）**：向主库执行轻量查询 `select 1`，数据库连接异常或超时即返回 `Unhealthy`。
- **`cache`（`CacheHealthCheck`）**：向当前 `ICacheProvider` 写入并回读探针键 `health:ready:probe`（过期时间 5 秒），验证缓存读写链路畅通；接入 Redis 时可直接检测 Redis 可用性。

快速命令行检查示例：

```bash
curl -i http://localhost:5100/health
curl -i http://localhost:5100/health/ready
```

正常情况下两个端点均返回 `200 OK` 与 `Healthy`。部署环境中的探针配置示例见[容器部署](/zh/guide/deployment/docker)与[传统部署](/zh/guide/deployment/traditional)。

## 服务器运行监控

`GET /api/v1/sys/monitor/server`（控制器 `MonitorController`，模块名 `Monitor`，需要 `[RolePermission]` 授权）返回当前进程与主机的实时运行快照，包含 CPU 使用率、内存占用、磁盘空间与 .NET 运行时信息。所有数据均直接读取系统运行状态，不落库，也不保存历史时间序列。

```csharp
public class MonitorService(TimeProvider time, ILogger<MonitorService> logger) : IMonitorService
{
    protected virtual TimeSpan CpuSampleWindow => TimeSpan.FromMilliseconds(500);

    public virtual async Task<ServerInfoOutput> GetServerInfoAsync(CancellationToken cancellationToken = default)
    {
        // 读取主机、内存、磁盘信息，并进行一次进程 CPU 采样
        // ProcessCpuPercent = await SampleCpuPercentAsync(proc, cancellationToken)
    }
}
```

CPU 使用率并非操作系统直接提供的静态值，而是通过采样计算得出：在 `CpuSampleWindow`（默认 500 毫秒）前后各读取一次 `Process.TotalProcessorTime`，用两次的差值除以两次采样间隔时间与 CPU 核心数，换算为 0 到 100 的百分比。

因此前端监控页（Vue 与 React 模板均位于 `views/system/monitor`）只提供手动刷新按钮，不开启自动轮询，避免持续采样反而额外消耗 CPU。若发现 CPU 或内存异常偏高，请结合部署环境的应用日志定位具体慢请求或高负载接口；如需连续指标曲线与阈值告警，建议接入外部监控系统。

## 异常日志

异常日志存储在 `sys_exception_log` 表中，与操作日志、登录日志共用控制器 `SysLogController`（模块名 `Log`），提供两个端点：

- `GET /api/v1/sys/log/exception/page`：按时间倒序分页查询异常日志。
- `DELETE /api/v1/sys/log/exception`：清空异常日志（物理删除且不可恢复，清空动作本身会记入操作日志）。

与业务代码主动记录的操作日志不同，异常日志由全局过滤器 `ExceptionLogFilter` 自动捕获未处理异常并写入：

```csharp
internal sealed class ExceptionLogFilter(ILogService logService) : IAsyncExceptionFilter
{
    public async Task OnExceptionAsync(ExceptionContext context)
    {
        if (context.Exception is AdminException) return; // 业务异常不写入异常日志表

        await logService.RecordExceptionAsync(new ExceptionLogEntry { /* 方法、路径、TraceId、异常类型、消息与堆栈 */ });
        // 不设置 ExceptionHandled，异常继续沿框架标准流程返回 500
    }
}
```

使用异常日志时需注意以下约定：

- **跳过可预期的业务异常**：主动抛出的 `AdminException` 属于正常业务分支（响应中已有明确 `ErrorCode`），不会写入异常日志表，避免冲淡真正的程序崩溃记录。
- **不改变原始异常处理流程**：过滤器不设置 `ExceptionHandled`，请求仍按标准行为返回 500。落库过程本身采用容错处理，即便写库失败也不会覆盖原始异常。
- **长度截断与敏感信息保护**：异常消息最多保存 2000 字符，堆栈最多保存 8000 字符，且**绝不记录请求体与响应体**，避免明文密码、令牌等敏感信息落库。
- **关联应用日志排查**：每条异常记录都带有 `TraceId`（对应 `HttpContext.TraceIdentifier`），用该编号在应用日志中检索，即可串联出异常发生前后的完整请求上下文。

## 缓存清理

`CacheController`（路由前缀 `/api/v1/sys/cache`，模块名 `Cache`）提供四个定向清理端点，全部需要 `[RolePermission]` 授权并自动记录 `[OperationLog]`：

| 端点 | 作用 | 返回值 |
| --- | --- | --- |
| `POST /api/v1/sys/cache/flush-auth` | 清理全部用户的权限与数据范围缓存 | 清理的用户数 |
| `POST /api/v1/sys/cache/flush-dict` | 清理全部字典项缓存 | 清理的字典类型数 |
| `POST /api/v1/sys/cache/flush-config` | 清理全部系统配置缓存 | 清理的配置项数 |
| `POST /api/v1/sys/cache/rebuild-portal` | 刷新菜单缓存版本号，令所有用户的门户菜单与模块缓存立即失效 | 递增后的最新版本号 |

刷新菜单缓存版本号的实现方式如下：

```csharp
public virtual Task<long> RebuildPortalAsync(CancellationToken cancellationToken = default) =>
    // 递增菜单缓存版本号，旧版本键不再被读取，等待过期时间自然回收
    cache.IncrementAsync(CacheKeys.PortalGeneration, cancellationToken: cancellationToken);
```

通过管理界面或内置服务修改授权、字典与配置时，内核会自动失效对应缓存；以上清理端点主要用于手工修改数据库或排障后的强制刷新。如果清理缓存后页面仍显示旧数据，问题通常不在缓存，请回到数据库与应用日志继续排查。

缓存管理模块只提供清理功能，不提供查看缓存键列表或读取缓存值的接口，主要基于两点原因：

- 默认的内存缓存（`IMemoryCache`）本身不支持安全枚举所有键。
- 缓存键中可能包含手机号、IP 等敏感信息，缓存值中可能存有明文验证码或一次性令牌，开放查看接口会带来安全风险（详见[安全防护](/zh/backend/security-hardening)）。

## 按需关闭运维模块

服务器监控、缓存清理与日志管理都是独立的业务辅助模块，如果不希望在线上暴露其中某些端点，可以通过 `TenonAdmin:Api:DisabledModules` 整体关闭：

```json
{
  "TenonAdmin": {
    "Api": {
      "DisabledModules": ["Monitor", "Cache"]
    }
  }
}
```

健康检查探针 `/health` 与 `/health/ready` 独立映射，不受 `DisabledModules` 影响。

::: tip 内核不内置字段级变更日志（DiffLog）
内核提供请求级操作日志与行级审计字段，不自动保存每个字段修改前后的完整快照。如需字段级变更审计，可接入 SqlSugar 的 `Aop.OnDiffLogEvent`，并按业务合规要求自行决定审计的实体范围、字段和保留周期。
:::
