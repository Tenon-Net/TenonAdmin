# TenonAdmin.Mcp 接入与授权设计

2026-12-21 根据 [Issue #91](https://github.com/Tenon-Net/TenonAdmin/issues/91) 和客户补充的开发诊断场景确定设计方向，决策见 [ADR 0009](adr/0009-mcp-user-delegation.md)。本文对应仓库中的[卫星包实现](../backend/src/TenonAdmin.Mcp/)和[示例宿主](../backend/samples/MinimalHost/Program.cs)。

## 开发机快速接入

1. 在仓库根目录运行 `dotnet run --project backend/samples/MinimalHost`。默认启动配置使用 Development 和 `http://localhost:5100`。在 `web/` 或 `web-react/` 启动已安装依赖的模板（`npm run dev`），用自己的后台账号登录。
2. 进入「个人资料」并展开「MCP 客户端授权」（React 为「MCP 授权」）。填写可辨认的客户端名，例如「Qoder CN 工作电脑」。先只勾选 `get_current_user`，核对有效期和退出网页后的影响，再生成个人令牌。
3. 在支持自定义请求头的 AI 客户端中新增 Streamable HTTP 服务。复制页面显示的服务地址，默认是 `http://localhost:5100/mcp`。将令牌保存到客户端的凭据存储，配置请求头 `Authorization: Bearer <个人 MCP 令牌>`。明文只显示一次，关闭提示后无法找回。请勿写入项目配置、URL 或对话。
4. 让客户端列出工具并调用 `get_current_user`，应只看到自己的摘要和已批准的工具权限。为另一个客户端签发单独的授权，按需选择权限诊断或日志工具。回到个人资料撤销第一份授权，再次请求应收到 HTTP 401，第二份仍可用。

## 用户体验

例如，开发人员想知道某个用户为什么看不到导出按钮，可以让客户端调用 `inspect_user_permissions`，传入目标 `userId` 和按钮的 `menuId` 或 `permission`，在本人可见范围内查找授权来源。换到另一个 AI 客户端时，可以只批准它查看近期异常。两份授权分别显示在个人中心，撤销其中一份，另一份仍按原范围工作。

首版提供通用 MCP Server、个人授权管理、内置只读诊断和消费者注册业务查询工具的入口。内置工具不接受账号密码、验证码、任意 SQL、表名或文件路径，不提供配权、改菜单、清日志和执行命令。生产环境默认关闭内置诊断，启用业务工具不会顺带开放诊断。

## 客户端如何接入

所有客户端共用 Streamable HTTP 端点 `/mcp`。支持 2025-03-26、2025-06-18、2025-11-25 的初始化协商，以及 2026-07-28 的逐请求版本声明和 `server/discover`。客户端名称和版本不参与权限判断。仅支持 stdio 的客户端暂时无法直连。

使用 2026-07-28 协议时，通过 `server/discover` 发现能力，跳过 `initialize`。用 `POST /mcp` 调用 `subscriptions/listen` 时，发送 `Accept: application/json, text/event-stream`。只声明 `text/event-stream` 会收到 HTTP 406。旧版客户端通过 `GET /mcp` 订阅时，使用 `Accept: text/event-stream` 即可。

| 客户端能力 | 用户操作 | 服务端约束 |
|---|---|---|
| 支持 MCP OAuth | 填写服务地址，在浏览器登录 TenonAdmin 并确认客户端、工具、期限和退出行为 | 首选 OAuth 2.1 授权码流程，使用 PKCE S256。校验回调地址、客户端和目标资源，取消授权不发凭据 |
| 支持自定义 HTTP 请求头 | 从个人中心按客户端签发个人 MCP 令牌，保存到该客户端的秘密存储 | 使用 `Authorization: Bearer`，明文仅展示一次，服务端只存校验摘要。每份令牌对应一份授权，客户端标签由用户填写 |
| 两种方式都不支持 | 提示该版本暂时无法连接 | 禁止将令牌拼入 URL、降级为匿名或通过 Tool 登录 |

OAuth 路径遵守 [MCP 授权规范](https://modelcontextprotocol.io/specification/2026-07-28/basic/authorization)。MCP 服务作为受保护资源，提供资源元数据和认证质询。授权服务器负责客户端登记、授权码交换和刷新轮换。授权服务器由宿主接入，具体契约见下文。未配置时仅支持个人令牌。

每个 HTTP 请求独立认证。只接受签发给本 MCP 资源的凭据，验证签发方、受众、有效期及授权归属。个人令牌和 OAuth 令牌按各自的校验规则处理，校验失败即拒绝。网页 JWT、网页刷新令牌和接入应用 API Key 禁止用于 MCP，MCP 凭据也不能访问后台管理或开放接口。远程连接使用 HTTPS，校验来源，开发机本地监听默认限回环地址。

Qoder CN 的 [IDE 指南](https://docs.qoder.cn/user-guide/guide-for-using-mcp) 已列出 Streamable HTTP，[CLI 参考](https://docs.qoder.cn/cli/mcp-reference) 另列 `headers` 和 `oauth`。IDE 的认证能力以对应版本联调为准。个人令牌属于持有者凭据，审计可定位到授权记录，无法仅凭令牌证明具体软件或设备。

## 授权与会话

每次批准生成一份可单独撤销的授权记录，保存用户、客户端标识或标签、批准的工具清单、授权方式、会话策略、签发和到期时间、最近使用时间及撤销状态。绑定授权还保存原会话标识。MCP 连接标识不能充当身份或网页会话标识。创建授权不占用网页并发登录名额。

普通用户默认独立授权。超管发起授权或申请中包含宿主标为高权限的诊断工具时，默认整份授权都绑定会话。宿主可以要求所有授权绑定。每次调用按当前策略复核，若用户升为超管或工具改为需要绑定，原独立授权无法满足新条件时要求重新批准。

**开启 `RequireSession` 会永久撤销已有的独立授权。** 宿主启动并完成数据库初始化后，分批撤销未到期的独立个人令牌和 OAuth 授权，逐份记录审计。即使客户端一直离线，之后关闭强制绑定也须重新授权。已有的会话绑定授权继续按原会话和期限校验。多副本部署时应统一更新配置，避免仍运行宽松配置的副本继续签发独立授权。

| 事件 | 独立授权 | 会话绑定授权 |
|---|---|---|
| 关闭浏览器或重新连接 MCP | 在授权期内可用 | 原会话有效时可用 |
| 原网页访问令牌过期或轮换，同一会话仍有效 | 不受影响 | 不受影响 |
| 原会话登出、闲置或绝对过期、被强退或被单端策略挤下线 | 不受影响 | 失效，再次登录不能恢复旧授权 |
| 退出另一个网页会话 | 不受影响 | 不受影响 |
| 撤销一份 MCP 授权 | 该授权及其凭据失效 | 该授权及其凭据失效，网页保持登录 |
| 启用强制会话绑定后再关闭 | 旧授权永久失效，须重新批准 | 原会话和授权仍有效时可用 |
| 管理员撤销该用户全部 MCP 授权、重置密码、停用或删除账号 | 全部失效 | 全部失效 |
| 角色、菜单权限或机构范围变化 | 按最新权限与范围重新判断 | 按最新权限与范围重新判断 |

**生效点是变更提交后开始的下一次鉴权。** 包括已有客户端连接发出的新调用和工具发现。授权服务器在换发凭据时也须核对授权状态。无需等待令牌到期、前端刷新或通知送达。已经交给客户端的数据无法追回。撤销后重新启用账号、客户端重连或刷新旧凭据均不能恢复旧授权。

| 时限 | 默认值 | 到期行为 |
|---|---|---|
| OAuth 访问令牌 | 15 分钟 | 仅有效授权可换发新令牌 |
| OAuth 刷新令牌（授权服务器负责） | 自批准起最长 7 天 | 每次使用轮换，复用旧令牌时撤销对应授权，轮换不重置绝对期限 |
| 独立个人 MCP 令牌 | 7 天 | 到期后重新签发，不自动续期 |
| 超管及高权限诊断授权 | 自批准起最长 8 小时 | 同时受原网页会话约束，任一条件先失效即停止访问 |

宿主可配置时限，禁止永久令牌。每次访问必须同时满足凭据、授权和适用的会话期限。例如，超管 09:00 授权，网页会话 11:00 被撤销，即使访问令牌到 11:10 才过期，11:00 撤销提交后的新调用也会被拒绝。

### 网页闲置计时

网页按原有规则更新活动时间。MCP 的心跳、`tools/list`、工具调用和令牌刷新均不得更新网页的 `LastActivityAt`。个人中心的 MCP 最近使用时间单独记录，工具发现和心跳不计入。

网页通过 [SessionService.IsActiveAsync](../backend/src/TenonAdmin.Services/Session/SessionService.cs) 更新活动。MCP 使用同一服务的 `IsActiveWithoutTouchAsync`，核实用户归属、吊销、闲置和绝对期限。数据库中的吊销状态始终优先，计算闲置时会合并缓存中该会话较新的网页活动。自定义会话服务无法提供该检查时拒绝绑定授权，禁止静默改成独立授权。

## 工具发现与执行

**可用工具 = 宿主当前开放的工具 ∩ 用户批准给该客户端的工具 ∩ 用户当前有权使用的工具。**

1. `tools/list` 和 `tools/call` 共用上述判定。每次请求重新解析用户、授权和适用的会话，凭据本身的权限范围只能进一步缩小可用清单。宿主后来新增的工具须经用户批准，客户端传入的目标用户 ID 只作查询参数。
2. 除仅查看本人摘要的工具外，按工具绑定的规范化路由检查权限。超管只豁免 RBAC 判断，仍受宿主开关、授权范围、只读和字段限制。工具名和 `POST /mcp` 都不能替代具体权限码。
3. 执行前写入本次调用的用户和[数据范围上下文](../backend/src/TenonAdmin.Core/Security/IDataScopeContext.cs)。范围解析失败即拒绝。目标记录的归属在查询阶段检查，分页和统计也受约束。
4. 客户端支持且已订阅时发送 [工具清单变更通知](https://modelcontextprotocol.io/specification/2026-07-28/server/tools)。旧版客户端通过 GET 订阅 SSE，新版使用 `subscriptions/listen` 并开启 `toolsListChanged`。服务端每 5 秒复查清单，变化时发送 `notifications/tools/list_changed`，授权失效后结束流。客户端收到通知后应重新请求 `tools/list`。即使客户端仍展示旧工具，直接调用也会重新鉴权。

### 内置工具

权限码对齐[现有菜单种子](../backend/src/TenonAdmin.Services/Seed/DefaultMenuSeed.cs#L91)。权限查询复用 [IPermissionInsightService](../backend/src/TenonAdmin.Services/Rbac/IPermissionInsightService.cs)，按专用输出模型裁剪。

| 工具 | 用户权限条件 | 查询及返回边界 |
|---|---|---|
| `get_current_user` | 有效本人授权，沿用[个人中心](../backend/src/TenonAdmin.AspNetCore/Controllers/PersonalController.cs#L13)的本人限制 | 无目标用户参数，仅返回本人身份摘要、生效角色及本次授权内的权限，不返回联系方式 |
| `inspect_user_permissions` | `GET:/api/v1/sys/rbac/insight/user/{id}` | 指定可见用户，按菜单或权限码解释角色贡献和数据范围，拒绝越界目标 |
| `inspect_role_permissions` | `GET:/api/v1/sys/rbac/insight/role/{id}` | 指定角色，返回授权项和范围规则，隐藏范围外持有人信息 |
| `trace_menu_permissions` | `GET:/api/v1/sys/rbac/insight/menu/{id}` | 指定菜单或按钮，返回授予角色及范围内生效情况 |
| `query_exception_logs` | `GET:/api/v1/sys/log/exception/page` | 按时间、路径或异常类型筛选，返回时间、脱敏路径、类型、追踪号 |
| `query_operation_logs` | `GET:/api/v1/sys/log/op/page` | 按时间、路径或成败筛选，返回时间、操作摘要、结果码和耗时 |

新库中如果还没有给角色分配菜单，`inspect_role_permissions` 的 `menuIds` 和 `trace_menu_permissions` 的 `grantingRoles` 都会返回空数组。超管可以直接访问菜单，这两项只反映显式分配的权限。验证授权来源时，可先在角色管理中为测试角色分配一个菜单，再用对应的角色 ID 和菜单 ID 查询。

[异常日志](../backend/src/TenonAdmin.Services/Entities/SysExceptionLog.cs#L16)和[操作日志](../backend/src/TenonAdmin.Services/Entities/SysOpLog.cs#L16)没有自动机构过滤。默认只向具备对应权限且数据范围不受限的调用者开放系统日志。宿主若要按机构开放，须提供能在分页前验证记录归属的查询实现。无法确认归属时拒绝返回。两类查询默认取最近 1 小时、最多 20 条，`lookbackHours` 上限 168，`limit` 上限 50。`path` 只接受已注册的路由模板。服务端按时间倒序分批读取候选日志，精确匹配路由模板后再计算 `limit`，单个工具结果上限 64 KiB。设置 `TenonAdmin:Api:DisabledModules` 包含 `Log` 时同时关闭两种日志工具。禁止返回原始参数、异常消息、堆栈、IP、User-Agent 或凭据。范围限定为系统已记录的异常和操作，不读取服务器日志文件。

## 宿主接入与扩展

在宿主中引用 `TenonAdmin.Mcp`。保留原有 `MapTenonAdmin()`。仅引用程序集不会建表或挂载端点。下面的配置只在开发环境默认开放六个诊断工具。

```csharp
using TenonAdmin.AspNetCore;
using TenonAdmin.Mcp;

builder.Services.AddTenonAdminMcp(builder.Configuration, options =>
    options.EnableDiagnostics ??= builder.Environment.IsDevelopment());
builder.Services.AddTenonAdmin(builder.Configuration, options => options.UseMcp());
```

`UseMcp()` 将卫星包加入 `ApplicationAssemblies`。启用 CodeFirst 时会创建 `mcp_grant` 与 `mcp_audit` 两张表。手动管理数据库的宿主应按[实体定义](../backend/src/TenonAdmin.Mcp/Entities/)准备表和索引。所有配置键位于 `TenonAdmin:Mcp` 下。

| 配置 | 默认值 | 作用 |
|---|---|---|
| `Enabled` | 仅示例宿主在 Development 为 true | 示例宿主根据它决定是否执行上面的两步装配。自行装配的宿主由代码决定是否启用 |
| `EnableDiagnostics` | 卫星包默认关闭，示例宿主在 Development 默认开启 | 控制全部内置工具，不影响自定义业务查询 |
| `RequireSession` | false | 开启后所有授权都必须绑定原网页会话，启动时永久撤销已有独立授权 |
| `TokenHours` / `BoundHours` | 168 / 8 | 个人令牌与会话绑定的绝对期限，绑定时取两者中较短者 |
| `ResourceUrl` | 由当前请求推导 | 反向代理后应显式指定以 `/mcp` 结尾的外部 HTTPS 地址，并配置受信代理转发头 |
| `AllowedOrigins` | 空数组 | 有 Origin 的请求须精确命中允许来源。浏览器跨域还应配置宿主 CORS |
| `RequestsPerIpPerMinute` / `RequestsPerMinute` | 300 / 120 | 按来源 IP、用户及授权分别限流，超限返回 HTTP 429 |
| `Authority` | 留空 | 外部 OAuth 授权服务器的 HTTPS 颁发者地址。启用时必须指定 `ResourceUrl` |
| `OAuthAccessMinutes` / `OAuthGrantHours` | 15 / 168 | 访问令牌和本地 OAuth 授权的最大时长。会话绑定仍受 `BoundHours` 限制 |

### 注册业务查询

实现 [IMcpTool](../backend/src/TenonAdmin.Mcp/Tools/IMcpTool.cs)，在装配前调用 `builder.Services.AddScoped<IMcpTool, InventorySummaryTool>()`。可参考[消费者工具集成测试](../backend/tests/TenonAdmin.Tests/McpReplaceabilityTests.cs)中的 `ConsumerTool`，将其示例权限换成业务查询实际使用的规范化 GET 路由权限码。

- 每个工具提供稳定且唯一的 `Name`、`Description`、对象类型的 `InputSchema`，声明 `RequiresSession` 和 `RequiresUnrestrictedScope`。名称、权限和输入定义在启动时校验。已经授权过的工具名不得改作其他用途。
- 处理器必须只读，框架向客户端声明 `readOnlyHint=true`。处理器负责校验参数、执行目标归属检查和选择返回字段。可以通过 `McpToolContext`、`ICurrentUser` 和 `IDataScopeContext` 获取本次调用的用户和数据范围。框架不自动发布后台控制器或实体。
- 生产环境仅开放业务查询时启用卫星包并保持 `EnableDiagnostics=false`。用户须自行批准新增的工具。

### 接入外部 OAuth 授权服务器

卫星包实现资源服务器，不包含授权服务器或客户端注册页面。宿主负责授权码流程、PKCE S256、客户端登记、目标资源与回调地址校验、登录确认页、刷新轮换和复用检测。

1. 浏览器登录 TenonAdmin 后，受信的批准处理器应使用 `[ActiveSession]`、`[RequireReauth]` 和宿主 CSRF 策略。用户确认后调用 `IMcpGrantService.ApproveOAuthAsync(clientId, new McpIssueInput(clientName, selectedTools), ct)`，从返回值取得授权 ID。用户取消时不调用。
2. 授权服务器签发 JWT，`iss` 与 `Authority` 精确一致，`aud` 为 `ResourceUrl`，`sub` 为本地用户 ID，`client_id` 与批准的客户端一致，`mcp_grant_id` 为授权 ID。用十进制字符串传递两个 ID。提供 `iat`、`exp` 和空格分隔的 `scope`，例如 `mcp:get_current_user mcp:inspect_user_permissions`。每次刷新核验原授权与绑定会话，检测到旧刷新令牌复用时由受信服务调用 `IMcpGrantService.RevokeAsync(userId, grantId)`，并在授权服务器记录异常。
3. 未认证请求的 `WWW-Authenticate` 返回元数据地址。若外部资源为 `https://admin.example.org/tenant/mcp`，代理应把资源路径转发到宿主的 `/mcp`，并原样转发站点根下的 `/.well-known/oauth-protected-resource/tenant/mcp`。只缺访问令牌范围时返回 HTTP 403 和 `insufficient_scope`，已批准且当前仍有权使用的工具可据此请求追加范围。

### 替换服务与响应

授权存储、凭据校验、会话检查、工具授权、审计通过接口和 `TryAdd*` 注册，长流程拆成可覆写步骤。保留消费者前置注册和现有会话服务的兼容性。独立授权不伪造网页 `sid`，所有 MCP 授权均不继承网页再次认证窗口。

启用强制绑定时，自定义 `IMcpGrantStore` 需要实现 `ListIndependentAsync`，按 ID 升序分页返回未撤销且未过期的独立授权的 ID 和用户 ID。若存储无法提供这项查询，宿主拒绝启动，避免遗留可恢复的旧授权。

管理 API 使用后台信封。MCP 端点遵循 HTTP 鉴权和 MCP JSON-RPC 规范，协议响应不再套后台信封。凭据无效返回 HTTP 401，OAuth 权限范围不足按规范返回 403。工具业务错误只返回数字错误码和 `msgKey` 等安全字段。ID 遵守 [ApiId 约定](../CONTEXT.md)，超出 JS 安全范围时传十进制字符串。

### 管理和审计

Vue 和 React 的个人中心均提供授权列表、签发、查看范围和单独撤销。授权确认页显示客户端、每项工具能读取的数据、有效期和退出网页后的影响。个人令牌明文不进入管理列表、浏览器持久存储或审计日志。签发和扩大范围遵循宿主[高危操作再次认证策略](../backend/src/TenonAdmin.AspNetCore/Security/RequireReauthAttribute.cs)，Cookie 模式下的管理写请求沿用 CSRF 防护。

授权清单用 `active` 表示当前能否使用，用 `revocable` 表示授权本身是否仍可撤销。例如宿主暂停 OAuth 时，尚未到期且未撤销的 OAuth 授权显示为「当前不可用」，用户仍能主动撤销。已经撤销或到期的授权显示为「已失效」。管理员还须具备相应的撤销权限。

个人授权列表和签发分别使用 `GET /api/v1/personal/mcp` 与 `POST /api/v1/personal/mcp`，撤销使用 `DELETE /api/v1/personal/mcp/{id}`。管理员在同一页面按用户 ID 管理授权，目标用户须在本人管理范围内。查询、单份撤销、全部撤销的权限分别为 `GET:/api/v1/sys/mcp/{userid}`、`DELETE:/api/v1/sys/mcp/{userid}/{id}` 和 `DELETE:/api/v1/sys/mcp/{userid}`。卫星包不添加菜单种子。给普通管理角色分配权限时，在菜单管理中从可授权路由清单选择相应权限码，再为角色分配对应的菜单按钮。撤销 MCP 授权不影响网页会话。

[用户服务](../backend/src/TenonAdmin.Services/User/UserService.cs)在停用、删除（含批量）及管理员重置密码的事务内调用 `IUserAccessRevocationHandler`。卫星包同步撤销该用户的全部 MCP 授权，恢复账号后旧凭据继续失效。

授权审批、撤销和工具调用通过 `mcp_audit` 留痕。使用授权 ID 关联客户端信息，未认证请求仅记录可用的安全信息。未知或未获准的工具名不写入审计。审计不记录凭据、授权码、原始参数、完整返回值及异常堆栈。

### 多副本一致性

所有副本以已提交的授权、用户和会话状态为准。撤销和刷新并发时，换发的凭据仍受原授权约束。已有的[权限提供者](../backend/src/TenonAdmin.Services/Security/RbacPermissionProvider.cs#L26)和[数据范围提供者](../backend/src/TenonAdmin.Services/Security/DataScopeProvider.cs#L26)会读缓存，分别在事务内支持直接查询。MCP 在短事务内取得本次鉴权需要的最新状态，结束后再执行工具，不持有事务等待客户端。替换实现须保证同样的生效点。无法确认状态时拒绝访问，不凭旧缓存、长连接或客户端通知放行。

## 验收场景

下表用于部署验收。本地已用 SQLite 测试授权、会话到期、两副本权限回收、SSE 通知和签名 JWT 的资源服务器校验。两套前端均有浏览器端到端用例（[Vue](../web/e2e/mcp.spec.ts)、[React](../web-react/e2e/mcp.spec.ts)）。官方 TypeScript SDK 1.30.0 已通过 2025-11-25 协议握手、工具发现、调用和撤销检查。Qoder CN 具体版本、外部授权服务器的浏览器与刷新流程、其他数据库仍需在目标环境验证。

| 场景 | 可观察结果 |
|---|---|
| 同一用户在 Qoder CN 与另一款客户端分别授权 | 分别记录可用版本与流程。两端清单按授权区分，撤销一端后另一端可继续。覆盖 OAuth 和个人令牌两条路径 |
| 客户端取消批准、令牌用于错误资源、跨用后台或接入应用凭据 | 不创建有效授权或直接拒绝，工具处理器没有执行 |
| 普通用户登出，超管绑定会话被强退，另一个网页会话仍在线 | 普通用户独立授权可用，超管旧授权在下一次请求失效。重登或换连接均不能恢复 |
| 只做 MCP 心跳、列表刷新、工具调用或 OAuth 刷新 | 网页闲置到期时间不变。覆盖 15 分钟访问令牌、8 小时诊断授权和 7 天绝对期限的到期边界 |
| A 副本撤销授权、收回角色或缩小范围，B 副本持有旧清单和缓存 | B 下一次请求按新状态判断。直接调用旧工具、并发刷新、跨机构查询均不能越权 |
| 账号停用后恢复，管理员撤销全部 MCP 授权，刷新令牌被重复使用 | 分别验证对应旧授权持续失效，不误撤其他用户的授权 |
| 受限用户查日志，超管查含敏感字段的异常 | 默认拒绝受限用户读取全局日志。允许的查询只返回摘要，响应与审计均无敏感原文 |
| 生产环境启用业务查询，超管直接调用未开放的诊断工具 | 只发现显式授权的业务工具，未开放工具无法执行。消费者自定义查询仍受范围和审计约束 |
| 卫星包未启用、前置替换服务、双前端管理授权 | 未启用时后台保持原行为。替换实现被实际调用。Vue 和 React 的授权、撤销及大整数 ID 行为一致 |
