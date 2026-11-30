# 事件总线

当某个业务动作完成后需要异步通知同一进程内的其他模块，又不希望发布方直接依赖订阅方时，可以使用内置事件总线 `IEventBus`。例如更新系统字典后，服务清理缓存并发布 `DictChangedEvent`，后续日志记录或模块联动由订阅者自行处理，发布方无需关心谁在监听。

## 适用场景与边界

内核默认注册的 `ChannelEventBus` 基于 `System.Threading.Channels` 无界内存通道。发布方把事件写入通道后立即返回，后台循环按顺序取出并分发给订阅者。

选型前请了解默认实现的四条边界：

- **异步不阻塞请求**：`PublishAsync` 写入通道即返回，不会等待订阅者执行完成，慢订阅者不会拖慢接口响应。
- **单进程内存态**：事件不落盘、不重试，也不跨进程传播。应用重启时通道中尚未消费的事件会丢失；多副本部署下，副本 A 发布的事件不会传到副本 B。
- **顺序派发**：同一事件若有多个订阅者，后台循环会依次调用它们，而不是并发执行。排在前面的慢订阅者会延后同事件的其他订阅者，但不会阻塞发布方。
- **异常隔离**：单个订阅者抛出异常会被派发循环吞掉，不会外抛给发布方，也不会阻断其他订阅者或后续事件。由于派发层不负责记录异常日志，订阅者内部必须自行使用 `try/catch` 捕获并记录错误。

因此，默认事件总线适合缓存失效联动、本地审计日志、调度器即时唤醒等轻量场景。如果是订单状态同步、财务通知或第三方回调等要求持久化与可靠送达的跨系统场景，请改用[第三方集成与可靠投递](/zh/guide/integration)。

## 内核内置事件

内核自带三个内置事件（均位于 `TenonAdmin.Services` 命名空间），业务模块可以直接订阅：

| 事件类型 | 触发时机 | 内置订阅行为 |
| --- | --- | --- |
| `DictChangedEvent(string TypeCode)` | 字典类型或字典项增删改、缓存失效后由 `DictService` 发布 | `CacheChangeLogSubscriber` 订阅并记录字典缓存失效日志 |
| `ConfigChangedEvent(string Key)` | 系统配置增删改、缓存失效后由 `ConfigService` 发布 | `CacheChangeLogSubscriber` 记日志；限流模块 `RuntimeRateLimit` 订阅后实时刷新限流配置 |
| `JobChangedEvent(long JobId)` | 定时任务新增、修改、删除或启停后由 `JobService` 发布（`JobId` 为 `0` 表示批量变更） | `JobSchedulerService` 订阅后立即唤醒本进程调度器重载任务计划 |

## 接口契约

`IEventBus` 以单例（`Singleton`）注册，仅包含发布与订阅两个方法：

```csharp
public interface IEventBus
{
    ValueTask PublishAsync<TEvent>(TEvent @event, CancellationToken cancellationToken = default) where TEvent : notnull;
    IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, Task> handler) where TEvent : notnull;
}
```

`Subscribe` 返回一个 `IDisposable` 句柄，调用其 `Dispose()` 即退订，无需单独的退订方法。

## 完整使用示例

下面演示如何在业务模块中定义事件、发布事件，并通过 `IHostedService` 编写一个安全退订的订阅者。

### 1. 定义事件

推荐使用不可变 `record` 承载事件数据，只放必要标识或精简字段：

```csharp
namespace MyApp.Events;

public sealed record OrderPaidEvent(long OrderId, decimal Amount);
```

### 2. 发布事件

在业务服务中注入 `IEventBus`，完成主业务操作后发布事件：

```csharp
using TenonAdmin.Core;
using MyApp.Events;

public class OrderService(IRepository<Order> repo, IEventBus events)
{
    public async Task MarkPaidAsync(long orderId, CancellationToken ct)
    {
        var order = await repo.GetByIdAsync(orderId)
            ?? throw new AdminException(ErrorCode.NotFound);

        order.Status = 2;
        await repo.UpdateAsync(order);

        await events.PublishAsync(new OrderPaidEvent(order.Id, order.Amount), ct);
    }
}
```

### 3. 编写 `IHostedService` 订阅者并注册

后台订阅者应在 `StartAsync` 中建立订阅、在 `StopAsync` 中释放句柄退订。由于 `IHostedService` 是单例生命周期，如果处理器内需要访问数据库或其他 `Scoped` 服务，应通过 `IServiceScopeFactory` 为每次事件处理创建独立作用域，并做好 `try/catch` 日志记录：

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TenonAdmin.Core;
using MyApp.Events;

public sealed class OrderPaidSubscriber(
    IEventBus events,
    IServiceScopeFactory scopeFactory,
    ILogger<OrderPaidSubscriber> logger) : IHostedService
{
    private IDisposable? _subscription;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _subscription = events.Subscribe<OrderPaidEvent>(async (e, ct) =>
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var notifier = scope.ServiceProvider.GetRequiredService<INotifier>();
                await notifier.SendPaidNoticeAsync(e.OrderId, e.Amount, ct);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "处理 OrderPaidEvent 失败，OrderId={OrderId}", e.OrderId);
            }
        });

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _subscription?.Dispose();
        _subscription = null;
        return Task.CompletedTask;
    }
}
```

在 `Program.cs` 中注册该托管服务：

```csharp
builder.Services.AddHostedService<OrderPaidSubscriber>();
```

::: tip 订阅没有触发时的排查重点
如果发布方已正常执行但订阅者没有反应，优先检查三点：订阅者是否已通过 `AddHostedService` 注册到容器；`Subscribe` 返回的 `IDisposable` 句柄是否被字段长期持有而非提前释放；订阅者内部是否抛出了未捕获异常但未写日志。
:::

## 替换为跨进程消息总线

多副本部署下，如果需要把字典或配置变更事件跨节点广播到所有实例，可以实现自定义的 `IEventBus`（如接入 RabbitMQ、Kafka 或 Redis Pub/Sub），并在调用 `AddTenonAdmin()` 之前注册：

```csharp
builder.Services.AddSingleton<IEventBus, RabbitMqEventBus>();
builder.Services.AddTenonAdmin(builder.Configuration);
```

内核使用 `TryAddSingleton` 注册默认总线，前置注册会自动接管，`DictService`、`ConfigService`、`JobService` 以及业务代码中的发布逻辑无需修改。更多扩展方式见[服务替换](/zh/backend/replaceability)。
