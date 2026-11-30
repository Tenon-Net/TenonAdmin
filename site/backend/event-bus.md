# Event Bus

Use the built-in `IEventBus` when a completed business action needs to notify other modules in the same process asynchronously without coupling the publisher to its subscribers. For example, after updating a system dictionary, `DictService` invalidates the cache and publishes `DictChangedEvent`; logging or downstream reactions are handled by subscribers without the publisher knowing who is listening.

## Use Cases and Boundaries

The default `ChannelEventBus` is backed by an unbounded in-memory `System.Threading.Channels` channel. Publishers write an event to the channel and return immediately while a background loop reads events in order and dispatches them to subscribers.

Before choosing it, keep four boundaries of the default implementation in mind:

- **Asynchronous and non-blocking**: `PublishAsync` returns as soon as the event enters the channel without waiting for subscribers to finish, so slow handlers never delay HTTP responses.
- **Single-process and in-memory**: Events are neither persisted nor retried, and they do not cross process boundaries. Unconsumed events in the channel are lost on restart, and in multi-replica deployments an event published on replica A never reaches replica B.
- **Sequential dispatch**: When multiple subscribers listen to the same event, the background loop invokes them one by one rather than concurrently. A slow subscriber delays later subscribers for that event, though it never blocks the publisher.
- **Isolated exceptions**: An exception thrown by one subscriber is caught and swallowed by the dispatch loop—it never propagates back to the publisher and does not block other subscribers or subsequent events. Because the dispatch layer does not log exceptions, every subscriber must wrap its own logic in `try/catch` and log failures itself.

That makes the default event bus a good fit for lightweight work such as cache-invalidation reactions, local audit logging, and immediate scheduler wake-ups. For cross-system workflows that require persistence and guaranteed delivery—such as order status sync, financial notifications, or third-party callbacks—use [Third-Party Integrations and Reliable Delivery](/guide/integration) instead.

## Built-in Kernel Events

The kernel ships three built-in events (all under the `TenonAdmin.Services` namespace) that business modules can subscribe to directly:

| Event type | Published when | Built-in subscriber behavior |
| --- | --- | --- |
| `DictChangedEvent(string TypeCode)` | Published by `DictService` after creating, updating, or deleting a dictionary type/item and invalidating cache | `CacheChangeLogSubscriber` logs the dictionary cache invalidation |
| `ConfigChangedEvent(string Key)` | Published by `ConfigService` after creating, updating, or deleting a system config and invalidating cache | `CacheChangeLogSubscriber` logs the change; `RuntimeRateLimit` refreshes rate-limit rules in real time |
| `JobChangedEvent(long JobId)` | Published by `JobService` after adding, editing, deleting, or toggling a scheduled job (`JobId == 0` indicates a batch change) | `JobSchedulerService` wakes the in-process scheduler immediately to reload job schedules |

## Interface Contract

`IEventBus` is registered as a `Singleton` with just two methods—publish and subscribe:

```csharp
public interface IEventBus
{
    ValueTask PublishAsync<TEvent>(TEvent @event, CancellationToken cancellationToken = default) where TEvent : notnull;
    IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, Task> handler) where TEvent : notnull;
}
```

`Subscribe` returns an `IDisposable` handle; calling `Dispose()` unsubscribes, so there is no separate unsubscribe method.

## Complete Usage Example

Below is an end-to-end example showing how to define an event, publish it, and implement an `IHostedService` subscriber that unsubscribes cleanly on shutdown.

### 1. Define an Event

Use an immutable `record` holding only the identifiers or minimal fields subscribers need:

```csharp
namespace MyApp.Events;

public sealed record OrderPaidEvent(long OrderId, decimal Amount);
```

### 2. Publish the Event

Inject `IEventBus` into your business service and publish after completing the primary operation:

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

### 3. Implement and Register an `IHostedService` Subscriber

Background subscribers should subscribe in `StartAsync` and dispose the subscription handle in `StopAsync`. Because `IHostedService` has singleton lifetime, create a fresh DI scope via `IServiceScopeFactory` for each event if the handler needs database access or other `Scoped` services, and log exceptions inside a `try/catch` block:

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
                logger.LogError(ex, "Failed to handle OrderPaidEvent for OrderId={OrderId}", e.OrderId);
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

Register the hosted service in `Program.cs`:

```csharp
builder.Services.AddHostedService<OrderPaidSubscriber>();
```

::: tip Troubleshooting when a subscriber never fires
If the publisher completes normally but nothing happens on the subscriber side, check three things first: whether the subscriber is registered via `AddHostedService`, whether the `IDisposable` handle returned by `Subscribe` is stored in a field rather than disposed prematurely, and whether the handler threw an unhandled exception without logging it.
:::

## Replacing with a Cross-Process Message Bus

In a multi-replica deployment, if dictionary or config change events need to fan out across every instance, implement your own `IEventBus` (backed by RabbitMQ, Kafka, or Redis Pub/Sub) and register it before calling `AddTenonAdmin()`:

```csharp
builder.Services.AddSingleton<IEventBus, RabbitMqEventBus>();
builder.Services.AddTenonAdmin(builder.Configuration);
```

Because the kernel registers its default with `TryAddSingleton`, your registration takes over automatically—`DictService`, `ConfigService`, `JobService`, and your business publishers require no code changes. See [Service Replaceability](/backend/replaceability) for more details.
