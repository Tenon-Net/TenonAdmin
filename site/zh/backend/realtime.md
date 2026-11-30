# 实时通知（SignalR）

当系统公告角标和强制下线需要秒级推送到浏览器时，可以开启内置的 SignalR 实时通知。该功能默认关闭（`TenonAdmin:Realtime:Enabled` 为 `false`），关闭时前端已有完整降级方案：未读公告每 30 秒轮询一次，被强制下线的会话会在下一次接口请求时收到 401 并跳转登录页。

## 开启与配置

在 `appsettings.json` 中启用实时通知：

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

- `Enabled`：是否开启 SignalR 实时推送，默认 `false`。关闭时内核不调用 `AddSignalR()`、不映射 Hub 路由，`IRealtimePublisher` 绑定到空实现 `NoopRealtimePublisher`，业务代码照常调用不会报错。
- `HubPath`：Hub 路由地址，默认 `/hub/realtime`。如果修改该路径，需要同步修改前端连接地址。

## 鉴权与连接机制

`TenonHub` 带有 `[Authorize]` 特性，复用系统的 JWT 认证，但浏览器 WebSocket 握手请求不支持自定义 `Authorization` 请求头，因此前端通过查询参数传递访问令牌：

```text
/hub/realtime?access_token=<token>
```

后端在 `JwtBearerEvents.OnMessageReceived` 中对查询参数做了路径限制，仅当请求路径匹配 `TenonAdmin:Realtime:HubPath` 时才读取 `access_token`：

```csharp
var accessToken = ctx.Request.Query["access_token"];
if (!string.IsNullOrEmpty(accessToken) &&
    ctx.HttpContext.Request.Path.StartsWithSegments(options.Realtime.HubPath))
    ctx.Token = accessToken;
```

普通业务 API 仍只接受请求头中的 Bearer 令牌，避免令牌出现在其他接口的 URL 和网关访问日志中。

建立连接时，`TenonHub.OnConnectedAsync` 还会通过 `ISessionService.IsActiveAsync(sid)` 校验会话是否依然活跃。已登出或被强退的令牌即便尚未过期，也会立即断开连接。校验通过后，连接会自动加入两个分组：

- `user-{sub}`：按用户分组，用于向该用户的所有在线端推送消息。
- `session-{sid}`：按单次登录会话分组，用于向指定会话定向推送。

`TenonHub` 仅用于服务端向客户端单向推送，不暴露任何客户端可调用的 Hub 方法。

## 内置推送事件

内核内置推送的都是轻量信号，不携带敏感业务正文，前端收到后再按既有接口回查最新数据：

| 事件名 | 触发来源 | 前端收到后的动作 |
| --- | --- | --- |
| `notice-changed` | `NoticeService` 发布公告 | 立即重拉未读公告数量并更新角标 |
| `force-logout` | `SessionService.RevokeAsync` 吊销会话 | 清理本地会话状态、弹出提示并跳转登录页 |

此外，工作流模块也复用同一连接推送待办变更信号（`workflow-task-assigned`、`workflow-task-recalled`、`workflow-task-sign-changed`），触发待办列表刷新。

只推信号、不推正文的好处在于：即使长连接断开退回轮询，数据来源仍完全一致，不会出现前端展示了服务端查不到的状态。

## 服务端推送用法（`IRealtimePublisher`）

内核通过 `IRealtimePublisher` 暴露推送能力，业务服务直接构造注入即可：

```csharp
public interface IRealtimePublisher
{
    Task NotifyUserAsync(long userId, string @event, object? data = null, CancellationToken cancellationToken = default);
    Task NotifyAllAsync(string @event, object? data = null, CancellationToken cancellationToken = default);
    Task NotifySessionAsync(string sessionId, string @event, object? data = null, CancellationToken cancellationToken = default);
}
```

在业务服务中推送自定义事件的示例：

```csharp
public class ReportService(IRealtimePublisher realtime)
{
    public async Task FinishExportAsync(long userId, long taskId, CancellationToken ct)
    {
        // 生成导出文件后，通知发起用户在前端刷新下载列表
        await realtime.NotifyUserAsync(userId, "report-ready", new { taskId }, ct);
    }
}
```

### 强制下线按会话推送，而不是按用户推送

`SessionService.RevokeAsync` 触发 `force-logout` 时使用的是 `NotifySessionAsync`，只推送给 `session-{sid}` 分组。这样管理员在「在线用户」中踢出某一次具体登录时，同一账号在其他设备上保持活跃的会话不会受到牵连。主动登出、超并发挤出、刷新令牌复用检测以及停用或删除账号时的全量吊销，最终都会汇聚到同一入口处理。

## 前端接入入口

Vue 与 React 两套前端模板均已内置 SignalR 客户端封装（基于 `@microsoft/signalr`），初次建连如果遇到 404（后端未开启实时通知），会静默降级为轮询与下次请求 401，不会在控制台刷屏报错。

### Vue 模板（`web/`）

- 客户端封装：`web/src/composables/useRealtime.ts`
- 生命周期挂载：鉴权布局 `web/src/layouts/default.vue` 在挂载时调用 `start()`，卸载时调用 `stop()`。
- 内部事件联动：收到 `notice-changed` 后通过 `noticeBus` 通知顶栏 `web/src/layouts/NoticeBell.vue` 刷新角标；收到工作流事件后通过 `workflowTodoBus` 通知待办页 `web/src/views/workflow/todo/index.vue` 刷新列表。
- 主动退出静默处理：主动登出或修改密码前会调用 `beginVoluntaryLogout()` 先断开当前标签页的连接，避免本页收到自己的 `force-logout` 信号后误弹「您已被强制下线」提示。

### React 模板（`web-react/`）

- 客户端封装：`web-react/src/composables/useRealtime.ts`
- 生命周期挂载：鉴权布局 `web-react/src/layouts/LayoutShell.tsx` 直接调用 `useRealtime()` 管理连接与释放，并针对 React StrictMode 的二次挂载做了连接释放防抖，避免协商阶段被误中断。
- 内部事件联动：同样导出 `noticeBus`、`workflowTodoBus` 与 `beginVoluntaryLogout()`，分别供 `web-react/src/layouts/NoticeBell.tsx`、待办页 `web-react/src/views/workflow/todo/index.tsx` 及登出流程调用。

### 代理与路径注意事项

开发环境代理已在 `web/vite.config.ts` 与 `web-react/vite.config.ts` 中默认配置 `/hub` 转发并开启 `ws: true`。生产环境使用 Nginx 等反向代理时，也需要为 `/hub/realtime` 配置 WebSocket 协议升级头，详见[传统部署](/zh/guide/deployment/traditional)。

::: warning 修改 `HubPath` 需同步修改前端
两套前端的 `useRealtime.ts` 当前均按 `${VITE_API_BASE}/hub/realtime` 建立连接。如果调整了后端的 `TenonAdmin:Realtime:HubPath`，必须同步修改对应前端的连接路径，否则前端会因 404 静默降级回轮询模式。
:::

## 单机与多副本部署

默认的 `SignalRRealtimePublisher` 通过进程内的 `IHubContext<TenonHub>` 推送，只能送达连接到当前服务实例的客户端。

在多副本部署下，如果未接入背板（Backplane），副本 A 发布的公告无法即时推送给连在副本 B 上的浏览器（公告仍会在 30 秒轮询内同步，跨副本强退会在下次接口请求返回 401）。如需多副本跨节点即时送达，可在消费方宿主项目中为 SignalR 叠加 Redis Backplane：

```csharp
builder.Services.AddSignalR().AddStackExchangeRedis("localhost:6379");
```

同时确保前端负载均衡支持 WebSocket 透传，并在需要时配置会话黏性。

## 替换推送实现

如果需要将实时推送接入消息队列或第三方推送平台，可在调用 `AddTenonAdmin()` 之前注册自己的 `IRealtimePublisher` 实现：

```csharp
builder.Services.AddSingleton<IRealtimePublisher, MyMqPublisher>();
builder.Services.AddTenonAdmin(builder.Configuration);
```

内核使用 `TryAddSingleton` 注册默认实现，前置注册会自动生效，业务代码无需改动。更多替换约定见[服务替换](/zh/backend/replaceability)。

## 功能验证清单

开启实时通知并配置好代理后，可按以下步骤验收：

1. **鉴权检查**：不带令牌直接请求 `/hub/realtime`，应返回 `401`；若返回 `404`，请检查 `TenonAdmin:Realtime:Enabled` 是否已开启以及反向代理是否正确转发了 `/hub`。
2. **公告推送**：打开两个已登录浏览器窗口，在其中一个窗口发布公告，另一个窗口的未读角标应立即刷新，无需等待 30 秒轮询。
3. **精准强退**：同一账号在两个浏览器窗口分别登录，在「在线用户」列表中踢出其中一个会话；被踢窗口应立即提示并跳回登录页，另一个窗口保持正常在线。
4. **多副本验证**：若启用了多副本与 Redis Backplane，确认发布请求与接收连接落在不同副本上，再重复上述公告与强退验收。
