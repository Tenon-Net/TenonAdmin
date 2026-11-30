# Realtime Notifications (SignalR)

Enable the built-in SignalR realtime notification channel when announcement badges and forced logouts need to reach browsers within seconds. It is disabled by default (`TenonAdmin:Realtime:Enabled` is `false`), and both frontends already include full fallbacks when it is off: unread notices poll every 30 seconds, and revoked sessions receive a 401 on their next API request and redirect to the login page.

## Enabling and Configuring

Turn on realtime notifications in `appsettings.json`:

```json
{
  "TenonAdmin": {
    "Realtime": {
      "Enabled": true,
      "HubPath": "/hub/realtime"
    }
  }
}
```

- `Enabled`: Enables SignalR push delivery (default `false`). When disabled, the kernel skips `AddSignalR()` and does not map the hub route; `IRealtimePublisher` resolves to `NoopRealtimePublisher`, so business code can still call it without error.
- `HubPath`: Hub endpoint path (default `/hub/realtime`). If you change this path, update the frontend connection URL to match.

## Authentication and Connection Lifecycle

`TenonHub` is decorated with `[Authorize]` and reuses the system's JWT authentication. Because browser WebSocket handshakes cannot send custom `Authorization` headers, the frontend passes the access token via a query parameter:

```text
/hub/realtime?access_token=<token>
```

On the server, `JwtBearerEvents.OnMessageReceived` restricts query-string token extraction strictly to requests matching `TenonAdmin:Realtime:HubPath`:

```csharp
var accessToken = ctx.Request.Query["access_token"];
if (!string.IsNullOrEmpty(accessToken) &&
    ctx.HttpContext.Request.Path.StartsWithSegments(options.Realtime.HubPath))
    ctx.Token = accessToken;
```

Ordinary API endpoints still accept Bearer tokens only in the `Authorization` header, keeping tokens out of URLs and gateway access logs elsewhere.

When a connection is established, `TenonHub.OnConnectedAsync` also verifies that the session is still active via `ISessionService.IsActiveAsync(sid)`. Tokens belonging to logged-out or force-revoked sessions are disconnected immediately even if they have not expired yet. Once validated, the connection joins two groups automatically:

- `user-{sub}`: Per-user group for pushing messages to all active clients of that user.
- `session-{sid}`: Per-session group for targeting a specific login session.

`TenonHub` is strictly one-way (server-to-client push) and exposes no client-callable hub methods.

## Built-in Push Events

Built-in pushes are lightweight signals with no sensitive business payloads; on receipt, the frontend re-fetches fresh state from the standard HTTP endpoints:

| Event | Trigger | Frontend action on receipt |
| --- | --- | --- |
| `notice-changed` | `NoticeService` publishes a notice | Immediately re-fetch the unread notice count and update the badge |
| `force-logout` | `SessionService.RevokeAsync` revokes a session | Clear local session state, display a prompt, and redirect to login |

The workflow module also reuses the same connection to push todo change signals (`workflow-task-assigned`, `workflow-task-recalled`, `workflow-task-sign-changed`) that trigger a todo list refresh.

Pushing signals instead of full payloads keeps the source of truth identical whether realtime is active or degraded to polling, avoiding UI states that the server cannot reproduce.

## Publishing from Server Code (`IRealtimePublisher`)

The kernel exposes push capabilities through `IRealtimePublisher`, which business services inject directly via constructor injection:

```csharp
public interface IRealtimePublisher
{
    Task NotifyUserAsync(long userId, string @event, object? data = null, CancellationToken cancellationToken = default);
    Task NotifyAllAsync(string @event, object? data = null, CancellationToken cancellationToken = default);
    Task NotifySessionAsync(string sessionId, string @event, object? data = null, CancellationToken cancellationToken = default);
}
```

Example of pushing a custom event from a business service:

```csharp
public class ReportService(IRealtimePublisher realtime)
{
    public async Task FinishExportAsync(long userId, long taskId, CancellationToken ct)
    {
        // Notify the requesting user to refresh their downloads list after export completes
        await realtime.NotifyUserAsync(userId, "report-ready", new { taskId }, ct);
    }
}
```

### Targeting Sessions Instead of Users for Force-Logout

When `SessionService.RevokeAsync` triggers `force-logout`, it calls `NotifySessionAsync` so the signal only goes to the `session-{sid}` group. When an administrator kicks a specific login from the Online Users page, other active sessions for the same account on different devices remain unaffected. Voluntary logouts, concurrency-limit evictions, refresh-token reuse detection, and full revocations when disabling or deleting an account all flow through this same entry point.

## Frontend Integration

Both the Vue and React frontend templates ship with a built-in SignalR client wrapper based on `@microsoft/signalr`. If the initial connection receives a 404 (realtime disabled on the backend), the client silently degrades to polling and next-request 401 handling without flooding the console with errors.

### Vue Template (`web/`)

- Client wrapper: `web/src/composables/useRealtime.ts`
- Lifecycle hook: The authenticated layout `web/src/layouts/default.vue` calls `start()` on mount and `stop()` on unmount.
- Internal event wiring: On `notice-changed`, `noticeBus` notifies `web/src/layouts/NoticeBell.vue` in the top bar to refresh the unread badge; on workflow events, `workflowTodoBus` notifies `web/src/views/workflow/todo/index.vue` to reload the todo list.
- Voluntary logout suppression: Before logging out voluntarily or changing a password, the client calls `beginVoluntaryLogout()` to disconnect the current tab first so it does not receive its own `force-logout` signal and show a misleading "you have been forced offline" notice.

### React Template (`web-react/`)

- Client wrapper: `web-react/src/composables/useRealtime.ts`
- Lifecycle hook: The authenticated layout `web-react/src/layouts/LayoutShell.tsx` invokes `useRealtime()` directly to manage connection setup and teardown, including debounced cleanup for React StrictMode's double mount so negotiation is not interrupted prematurely.
- Internal event wiring: Exports the same `noticeBus`, `workflowTodoBus`, and `beginVoluntaryLogout()` helpers, consumed by `web-react/src/layouts/NoticeBell.tsx`, `web-react/src/views/workflow/todo/index.tsx`, and the logout flow.

### Proxy and Path Considerations

Development proxies in `web/vite.config.ts` and `web-react/vite.config.ts` already forward `/hub` with `ws: true`. In production behind Nginx or another reverse proxy, configure WebSocket protocol upgrade headers for `/hub/realtime` as described in [Traditional Deployment](/guide/deployment/traditional).

::: warning Updating `HubPath` requires matching frontend changes
Both frontends' `useRealtime.ts` currently connect to `${VITE_API_BASE}/hub/realtime`. If you change `TenonAdmin:Realtime:HubPath` on the backend, update the corresponding frontend path as well—otherwise the client hits a 404 and silently falls back to polling.
:::

## Single-Instance and Multi-Replica Deployment

The default `SignalRRealtimePublisher` pushes through the in-process `IHubContext<TenonHub>`, which only reaches clients connected to the current service instance.

In a multi-replica deployment without a backplane, a notice published on replica A will not push immediately to a browser connected to replica B (notices still sync via the 30-second poll, and cross-replica revocations still return 401 on the next API request). For instant cross-replica delivery, layer a Redis backplane onto SignalR in your host application:

```csharp
builder.Services.AddSignalR().AddStackExchangeRedis("localhost:6379");
```

Make sure your load balancer also supports WebSocket passthrough and, where needed, session stickiness.

## Replacing the Publisher

To route realtime pushes through a message queue or third-party push provider instead, register your own `IRealtimePublisher` before calling `AddTenonAdmin()`:

```csharp
builder.Services.AddSingleton<IRealtimePublisher, MyMqPublisher>();
builder.Services.AddTenonAdmin(builder.Configuration);
```

Because the kernel registers its default with `TryAddSingleton`, your prior registration wins automatically without changing any business code. See [Service Replaceability](/backend/replaceability) for more replacement conventions.

## Verification Checklist

After enabling realtime notifications and configuring your proxy, verify the setup with these checks:

1. **Auth check**: Request `/hub/realtime` without a token and confirm it returns `401`. If it returns `404`, check that `TenonAdmin:Realtime:Enabled` is `true` and your reverse proxy forwards `/hub`.
2. **Notice push**: Open two logged-in browser windows, publish a notice from one, and confirm the unread badge in the other updates immediately without waiting 30 seconds.
3. **Targeted force-logout**: Sign in with the same account in two browser windows and kick one session from Online Users; the kicked window should prompt and redirect to login immediately while the other remains active.
4. **Multi-replica check**: If running multiple replicas with a Redis backplane, confirm the publisher request and receiving connection land on different replicas, then repeat the notice and force-logout checks above.
