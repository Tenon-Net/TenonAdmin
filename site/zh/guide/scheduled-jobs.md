# 定时任务

日报生成、过期数据清理和外部接口巡检等周期性工作，都可以交给内置的定时任务模块执行。调用 `AddTenonAdmin()` 后，调度器默认随 API 进程自动启动，支持本地代码任务、HTTP 回调和 SQL 脚本三种类型，并提供管理界面、执行日志、失败重试和异常告警。

## 编写并注册本地任务

需要访问数据库或复用业务服务时，实现 `IAdminJob` 接口：

```csharp
using TenonAdmin.Core;

public class DailyReportJob(IOrderReportService reports) : IAdminJob
{
    public async Task ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken)
    {
        // 从后台配置的任务参数中读取自定义值
        var scope = context.Properties.TryGetValue("scope", out var v) && !string.IsNullOrWhiteSpace(v)
            ? v
            : "all";

        var count = await reports.GenerateDailyAsync(scope, cancellationToken);
        context.Log?.Invoke($"日报生成完成（范围：{scope}，统计单据：{count} 条）");
    }
}
```

在 `Program.cs` 中注册该处理器，注册方式与内置任务一致：

```csharp
using Microsoft.Extensions.DependencyInjection.Extensions;
using TenonAdmin.Core;

builder.Services.TryAddEnumerable(ServiceDescriptor.Scoped<IAdminJob, DailyReportJob>());
```

处理器标识默认取类型全名（可重写 `IAdminJob.Name` 自定义）。重启后端后，进入后台「系统 → 任务调度」，新建一条「编译类」任务，在处理器下拉框中即可选到 `DailyReportJob`。建议先点「执行一次」验证逻辑，再到执行记录里确认状态和输出日志，最后开启定时调度。如果下拉框里找不到新增的处理器，先检查 `TryAddEnumerable` 注册代码是否执行。

在任务列表中可以先看「状态」确认任务是否启用，再结合运行统计与执行记录排查结果。点击图片可放大查看：

[![任务列表与执行统计](/screenshots/scheduled-jobs.png)](/screenshots/scheduled-jobs.png)

## 三种任务类型与参数传递

除了编写 `IAdminJob` 编译类任务，还可以在后台直接配置免代码的 HTTP 任务和 SQL 任务：

| 任务类型 | 参数来源 | 适用场景 |
|---|---|---|
| 编译类（`IAdminJob`） | 任务属性包 + 依赖注入的业务服务 | 需要读写数据库、复用业务服务逻辑 |
| HTTP 回调 | 属性包中的 `url`、`method`、`headers`、`body` | 调用其他微服务接口、触发外部钩子或健康巡检 |
| SQL 脚本 | 属性包中的 `sql` | 定期归档或数据订正（**默认关闭**） |

**读取任务参数（`context.Properties`）**：每条任务记录都可以维护一组键值参数（属性包），运行时作为只读字典 `context.Properties` 传入处理器。它适合存放报表范围、目标地址、批次大小等可配置参数；数据库连接和业务服务仍应通过构造函数依赖注入获取。

**SQL 任务安全开关**：SQL 任务默认关闭，如需启用须在 `appsettings.json` 中显式配置 `TenonAdmin:Jobs:Sql:Enabled` 为 `true`。开启后，任务会使用当前应用配置的数据库账号直接执行 SQL，务必严格限制定时任务的编辑权限。

**HTTP 任务目标地址安全限制**：默认拦截云服务元数据网段（`169.254.0.0/16`、`fd00:ec2::/32`、`fe80::/10`），允许访问普通内网服务。如需进一步收紧，可在 `TenonAdmin:Jobs:Http:AllowedHosts` 中配置允许访问的域名白名单。系统会在保存任务、开始执行以及建立连接解析 DNS 后重复校验目标 IP，防止通过域名重绑定绕过限制。

## Cron 表达式与执行频率

定时任务采用 6 段式 Cron 表达式，秒位在最前面（如果只填 5 段，系统会自动在最前面补秒位）：

```text
秒 分 时 日 月 周
0  30 3  *  *  ?     每天 03:30
*/5 *  *  *  *  ?     每 5 秒
0  0  0  L  *  ?     每月最后一天 00:00
0  0  9  ?  *  5L    每月最后一个周五 09:00
```

表达式支持常用通配符 `* , - / ?`，日段支持 `L`（月末）、`L-3`（月末前三天）、`15W`（离 15 号最近的工作日）、`LW`（月末最后一个工作日），周段支持 `5L`（最后一个周五）、`5#3`（第三个周五）。

::: tip 日和周不能同时指定
遵循 Quartz 规范，「日」和「周」不能同时填具体值，必须将其中一侧设为 `?`，否则保存时会返回错误码 `47003`。
:::

管理界面内置了可视化的 Cron 编辑器，支持按「每 / 区间 / 步长 / 指定」填写各段，并实时预览未来 5 次执行时间（调用 `POST /api/v1/sys/job/preview-cron`，已登录用户均可使用，无需单独授权）。

**频率下限与执行日志保留**：

- 固定间隔任务的最小间隔为 5 秒，填入小于 5 的值会返回错误码 `47004`。
- Cron 表达式虽然允许秒位写 `*`，但每秒执行一次每天会产生约 8.6 万条执行记录，界面预览区会给出提示，请按实际需要设置合理间隔。
- 执行日志默认保留 30 天，可在「系统 → 配置中心」修改 `sys.job.logRetentionDays`。内置的日志清理任务每天 03:30 自动分批清理过期记录，在任务列表中可以查看、暂停或调整它的执行时间。

## 失败重试、超时与告警

每条任务都可以独立配置失败处理策略：

| 配置项 | 行为说明 |
|---|---|
| 重试次数 / 重试间隔 | 同一次触发内自动重试，各次尝试共享同一个 `FireInstanceId` 方便在日志中归组 |
| 超时秒数 | 超时后通过 `CancellationToken` 取消本次执行并记为超时；超时或人工终止后不再重试 |
| 连续失败阈值 | 连续失败达到阈值时发送告警，并将任务置为崩溃暂停态，停止后续自动调度 |
| 站内信 / 邮件告警 | 站内信定向发送给任务创建人和超级管理员；任务未填邮件收件人时，回退使用配置中心的 `sys.job.alertEmails` |

任务进入崩溃暂停态后，需要人工排查原因并在界面重新启用才会恢复调度，避免持续报错刷爆日志；告警也只在刚达到阈值时触发一次。

::: warning 任务处理器必须使用异步 I/O
请将 `cancellationToken` 透传给所有数据库和网络异步调用，不要在任务中使用 `Thread.Sleep`、`.Result` 或 `.Wait()` 阻塞线程池。配置项 `TenonAdmin:Jobs:MaxConcurrentRuns`（默认 `8`）仅限制同时执行的任务数，无法消除同步阻塞带来的线程池耗尽问题。
:::

## 多节点防重与独立 Worker 进程

随着系统规模增长，定时任务无需改动业务代码，即可平滑适配三种运行方式：

### 1. 重启自动续跑与错过策略

所有任务配置和下次执行时间都保存在数据库中，进程重启不会丢失计划。如果服务停机错过了触发时间，重启后会按任务上的错过策略（Misfire）处理：

- `Skip`（默认）：忽略停机期间错过的时刻，直接推进到下一个未来时间点。
- `FireOnceNow`：立即补跑一次（即使错过了多次也只补一次）。如果业务需要按天逐日补账，请在业务代码中根据日期检查缺失数据并补算。

### 2. 多副本部署自动防重

多个 API 实例连接同一个数据库时，定时任务通过两层机制保证同一计划时刻全集群只执行一次：

1. **数据库租约选主**：各节点通过 `sys_job_lock` 竞争主节点租约，只有主节点负责扫描到期任务。主节点失联后，备节点最迟约 40 秒（租约 30 秒 + 心跳 10 秒）自动接管。多节点部署必须使用 MySQL、PostgreSQL 或 SQL Server，不能使用 SQLite。
2. **数据库乐观锁防重**：真正触发任务前，调度器会对任务行执行一次带条件的原子更新：

```sql
UPDATE sys_job SET NextRunTime = @next
WHERE Id = @id AND NextRunTime = @expected AND Status = 1
```

只有影响行数为 1 的节点才允许执行本次任务。即使旧主节点发生长时间卡顿或网络抖动，恢复后再次扫描时该时刻的 `NextRunTime` 已被新主节点推进，条件无法匹配，不会重复触发。

需要注意，调度层保证的是「同一计划时刻不被多个节点重复触发」；失败重试、人工点击重跑或外部接口超时仍可能引发业务重复调用，涉及资金、短信或外部同步的任务应在业务层按业务键做好幂等。

### 3. 独立 Worker 进程部署

如果希望 API 升级停机期间定时任务继续运行，或者想把耗时任务与 Web 接口流量隔离，可以单独部署一个后台 Worker 进程（参考 `backend/samples/WorkerHost`）：

```csharp
using TenonAdmin.Services;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.TryAddEnumerable(ServiceDescriptor.Scoped<IAdminJob, DailyReportJob>());
builder.Services.AddTenonAdminWorker(builder.Configuration);

await builder.Build().RunAsync();
```

独立 Worker 与 API 节点连接同一个数据库时，请确认下面三项配置：

- **关闭 API 节点调度**：在 API 节点的配置中将 `TenonAdmin:Jobs:SchedulerEnabled` 设为 `false`，由 Worker 专门负责调度执行；API 节点仍可正常查看日志、编辑任务和手动触发。
- **表结构与机器号**：关闭 Worker 侧的自动建表和种子数据，由 API 节点统一维护表结构。未显式配置 `TenonAdmin:Id:WorkerId` 时，各进程会通过共享数据库租约自动分配不冲突的机器号；如果手动指定，必须确保每个进程互不相同。
- **统一时区**：调度模块使用服务器本地时间，请确保所有 API 节点和 Worker 进程处于同一时区。使用容器部署时记得配置 `TZ` 环境变量（参见[容器部署](/zh/guide/deployment/docker)）。

## 常用运维开关

| 配置项 | 默认值 | 说明 |
|---|---|---|
| `TenonAdmin:Jobs:SchedulerEnabled` | `true` | 当前进程是否参与选主与任务调度；设为 `false` 仅保留管理接口，不执行后台调度 |
| `TenonAdmin:Api:DisabledModules` | `[]` | 加入 `"Job"` 可禁用任务管理 HTTP 路由（不影响后台调度器，需彻底停用请同时将 `SchedulerEnabled` 设为 `false`） |
| `TenonAdmin:Jobs:MaxConcurrentRuns` | `8` | 单节点允许同时执行的最大任务数 |
| `TenonAdmin:Jobs:Http:AllowedHosts` | `null` | HTTP 任务域名白名单，留空则仅按黑名单拦截元数据网段 |
| `TenonAdmin:Jobs:Sql:Enabled` | `false` | 是否允许执行 SQL 类型任务 |

另外，开启演示模式后，系统会自动拦截「执行一次」操作，防止外部访客利用 HTTP 任务发起任意请求。
