# 系统集成：开发参考

编写开放接口控制器、自定义数据范围策略、出站 HTTP 客户端或可靠投递适配器时，可以直接查阅下面的代码契约、配置项与错误码。如果是第一次安装模块或在后台管理应用与凭据，请先阅读[系统集成：快速上手](./integration.md)。

启用模块后，框架会自动注册独立的开放接口认证方案 `TenonOpenApp`，并随种子新增两个后台定时任务：`itg-delivery`（每 5 秒扫描到期投递任务）和 `itg-retention`（每天 03:30 清理过期记录）。如需替换模块的任意内置服务，请在 `AddTenonAdminIntegration()` **之前**注册自定义实现。

完整可运行的参考代码有两处：`dotnet new tenon-app --integration` 生成的 `Integrations/` 目录，以及源码仓库中的 `backend/samples/IntegrationSample`（配合本地模拟服务 `backend/samples/IntegrationMockPartner`）。使用 AI 辅助开发时，可参考 `skills/wire-integration.md`。

## 开放接口开发

### 编写开放端点

开放接口就是一个普通 ASP.NET Core 控制器，额外标记 `[OpenApi]` 和 `[OpenApiDataScope]` 即可：

```csharp
using Microsoft.AspNetCore.Mvc;
using TenonAdmin.Core;
using TenonAdmin.Integration;
using TenonAdmin.SqlSugar;

public sealed record SampleDocDto(long Id, string Title, DateTimeOffset CreatedAt);

[ApiController]
[Route("api/open/v1/sample-docs")]
[OpenApi]
[OpenApiDataScope(OpenApiDataScopes.Org)]
public class SampleDocOpenController(IRepository<SampleDoc> docs) : ControllerBase
{
    [HttpGet]
    public async Task<Result<PagedList<SampleDocDto>>> Page([FromQuery] OpenApiPageInput input) =>
        Result<PagedList<SampleDocDto>>.Ok(
            await docs.AsQueryable()
                .OrderBy(d => d.Id)
                .ToOpenPagedListAsync(input, d => new SampleDocDto(
                    d.Id,
                    d.Title,
                    new DateTimeOffset(d.CreateTime, TimeZoneInfo.Local.GetUtcOffset(d.CreateTime)))));
}
```

应用启动时会逐一校验所有开放接口，以下四条规范任意一条不满足都会拒绝启动：

1. 路由必须以 `api/open/v{n}/` 开头，且 `api/open/` 下的所有动作都必须标注 `[OpenApi]`。
2. 必须显式标注 HTTP 方法（如 `[HttpGet]`、`[HttpPost]`）以及 `[OpenApiDataScope]`，且数据范围键已注册对应策略。
3. 返回值必须为 `Result<T>`，且 `T` 中（含嵌套属性）**禁止直接包含数据库实体**，必须使用专门的对外 DTO，避免泄露审计列或内部字段。
4. 禁止混用 `[RolePermission]`、`[ActiveSession]`、`[RequireReauth]` 或 `[AllowAnonymous]`。开放接口仅接受 `TenonOpenApp` 机器凭据，与后台用户会话完全隔离。

分页参数使用 `OpenApiPageInput`（沿用 `current`、`size` 命名，单页上限 100 条）。开放接口的写操作不记入后台用户操作日志，而是统一记入「开放接口调用记录」。

### 数据范围隔离与自定义策略

每个开放接口都必须明确自己的数据隔离方式。应用未绑定接口所需范围时，请求直接返回 `403`（`49003`），绝不退化为放开全部数据。

| 数据范围键 | 含义 | 业务代码要求 |
|---|---|---|
| `none` | 接口不读取受范围约束的数据 | 无需额外代码；内置组织机构维度默认按拒绝处理 |
| `org` | 按组织机构及全部下级隔离 | 无需额外代码；`DataEntity` 的查询和按主键修改删除自动受内核数据范围约束 |
| 自定义键 | 按业务维度隔离（如对接方编码、仓库编号） | 实现自定义策略；查询调用 `WhereInScope`，写入前调用 `EnsureAllowed` |

**关于 `ResolveKernelScope` 的作用**：当接口使用自定义数据范围（例如 `partner`）时，出于安全兜底，框架默认会对内置的「组织机构数据范围」采用**拒绝访问**策略，防止业务表忘了做机构过滤而越权。如果你的业务表本身就完全按自定义字段（如 `PartnerCode`）隔离、不需要再叠加组织机构过滤，就在自定义策略中重写 `ResolveKernelScope` 返回 `DataScopeResult.Unrestricted`，显式放开机构维度：

```csharp
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.Integration;

public sealed class PartnerScopePolicy(ISqlSugarClient db) : OpenApiDataScopePolicyBase
{
    public override string Key => "partner";
    public override string Name => "工单对接方";

    public override async Task<IReadOnlyList<OpenApiScopeOption>> ListOptionsAsync(
        string? keyword, CancellationToken cancellationToken = default)
    {
        var kw = keyword?.Trim();
        return (await db.Queryable<PartnerTicket>()
            .WhereIF(!string.IsNullOrEmpty(kw), t => t.PartnerCode.Contains(kw!))
            .Select(t => t.PartnerCode)
            .Distinct()
            .Take(200)
            .ToListAsync(cancellationToken))
            .Select(code => new OpenApiScopeOption(code, code))
            .ToList();
    }

    // 默认按拒绝处理机构维度；如果当前业务表完全由自定义字段隔离，显式放开即可
    protected override DataScopeResult ResolveKernelScope(OpenAppDataScope scope)
        => DataScopeResult.Unrestricted;
}
```

在 `Program.cs` 中以集合方式注册策略（同 `Key` 多个实现时**先注册者生效**，在 `AddTenonAdminIntegration()` 之前注册同 `Key` 策略即可覆盖内置 `org`；保留键 `none` 不可注册）：

```csharp
builder.Services.TryAddEnumerable(
    ServiceDescriptor.Scoped<IOpenApiDataScopePolicy, PartnerScopePolicy>());
```

在开放接口控制器中注入 `IOpenAppContext`，查询时使用 `WhereInScope`，写入前使用 `EnsureAllowed`（值不在允许范围内会直接抛出业务错误码 `49004`）：

```csharp
// 查询过滤
var list = await query
    .WhereInScope(app.DataScope, t => t.PartnerCode)
    .ToListAsync(cancellationToken);

// 写入前校验，越界抛出 49004
app.DataScope.EnsureAllowed(input.PartnerCode);
```

::: tip 注意数据库排序规则大小写
`WhereInScope` 最终翻译为 SQL 条件，遵循数据库默认排序规则（MySQL、SQL Server 默认不区分大小写），而 `EnsureAllowed` 在内存中按精确字符串比对。为避免 `ab` 与 `AB` 行为不一致，建议统一将范围编码规范为全小写或全大写，或给对应列设置区分大小写的排序规则。
:::

### 调用约定、限流与版本管理

- **请求头与追踪**：调用方通过 `X-Api-Key` 传递凭据（不支持从 URL 查询串传递）；可选传入 `X-Request-Id`（合法时响应原样回显）；所有响应均返回 `X-Trace-Id`，用于在调用记录与异常日志中关联排查。
- **凭据即时失效**：每个开放请求均按 `keyId` 查库校验凭据与应用状态，无进程内缓存，撤销凭据或停用应用在多副本下均即时生效。
- **应用限流与防暴力探测**：每个应用默认每分钟 600 次（`OpenApi:DefaultRateLimitPerMinute`，应用级可单独调整，`0` 为不限）。认证失败按来源计数（格式合法的凭据按「IP + `keyId`」计数，格式错误的按 IP 计数），超过 `OpenApi:AuthFailuresPerMinutePerIp`（默认 30 次/分）后在查库前直接返回 `429`。部署在反向代理后须启用转发头配置；多副本如需共享限流计数，请启用 Redis 缓存。
- **版本演进**：同一版本内仅做向后兼容变更（新增可选字段或端点）；破坏性变更应发布新版本并在 `TenonAdmin:Integration:OpenApi:Versions` 追加（如 `["v1", "v2"]`）。每个版本通过后台受保护接口 `GET /api/v1/integration/catalog/open-api/{version}` 提供独立 OpenAPI 文档。

开放接口公共响应错误码如下：

| HTTP 状态 | 业务错误码 | 说明 |
|---|---|---|
| `401` | `49001` | 凭据缺失、错误、过期、已撤销或应用已停用（对外不泄露具体原因，后台调用记录可见详情） |
| `403` | `49002` | 应用未获授权访问该端点 |
| `403` | `49003` | 应用未绑定该端点声明的数据范围 |
| `403` | `49004` | 请求数据中的业务范围值超出应用绑定范围（由 `EnsureAllowed` 抛出） |
| `429` | `49005` | 超过该应用的每分钟调用上限 |
| `429` | `49006` | 同一来源认证失败次数过多，触发临时拦截 |
| `400` | `49007` | 请求参数校验失败，`args.errors` 包含字段明细 |

## 出站 HTTP 客户端（普通调用）

不需要和本地事务强绑定、仅需即时查询或调用外部接口时，使用普通出站客户端。

### 目标认证与地址安全

在 `TenonAdmin:Integration:Outbound:Targets` 下定义目标后，`Auth.Type` 支持四种方式：

- `None`：不附加认证头。
- `Bearer`：附加 `Authorization: Bearer {Secret}`。
- `Header`：附加自定义头 `{Auth.HeaderName}: {Secret}`。
- `Basic`：附加 `Authorization: Basic base64({Auth.Username}:{Secret})`。

密钥默认从 `Targets:{name}:Secret` 配置项动态读取（由环境变量或密钥管理服务注入），修改配置后下一次调用即生效。如需对接自有密钥库，可在 `AddTenonAdminIntegration()` 之前注册自定义 `IOutboundCredentialProvider`。

地址安全规则在每次建连前按真实 DNS 解析结果执行：

- 回环、私网与 CGNAT 地址默认拒绝，仅当解析 IP 落在目标的 `TrustedCidrs` 网段内才放行。
- 链路本地（含云元数据地址）、未指定、组播与保留地址恒拒绝，即使写入 `TrustedCidrs` 也不放行。
- 禁用自动重定向（3xx 视作拒绝）并绕过系统代理；如果 `BaseUrl` 直接写 IP，启动时即完成校验。

### 编写客户端与结果分类

继承 `OutboundAdapterBase`，只需关注相对路径和响应解析：

```csharp
using TenonAdmin.Integration;

public class PartnerClient(OutboundAdapterServices services) : OutboundAdapterBase(services)
{
    protected override string TargetName => "partner";

    public virtual async Task<PartnerInfo?> FindAsync(
        string code, CancellationToken cancellationToken = default)
    {
        var response = await GetAsync(
            $"partners/{Uri.EscapeDataString(code)}",
            new OutboundCallOptions { Operation = "partner.get" },
            cancellationToken);

        if (response.StatusCode == 404) return null;

        // 未成功时按结果分类抛出 49030~49034 业务码
        response.EnsureSucceeded(allowAccepted: false);
        return ReadJson<PartnerInfo>(response);
    }
}
```

注册客户端：

```csharp
builder.Services.TryAddScoped<PartnerClient>();
```

内置辅助方法 `GetAsync`、`PostJsonAsync`、`PutJsonAsync`、`DeleteAsync` 均要求传入相对路径（禁止绝对地址或 `../` 越出 `BaseUrl`），且每次调用会自动携带当前调用标识作为 `X-Request-Id`。对方需要签名或换取临时 Token 时重写 `AuthenticateAsync`（可用 `GetCredentialAsync` 取密钥）；对方使用 HTTP 200 响应体表达业务失败或异步受理时重写 `Classify`。

普通出站调用**不做任何自动重试**（写请求每次使用独立连接并携带 `Connection: close`，防止传输层隐式重发）。调用结果默认按以下规则分类：

| 结果类别 | 默认判定条件 | 对方是否可能已执行 |
|---|---|---|
| `Succeeded` | 2xx（`202` 除外） | 是 |
| `Accepted` | `202` | 已受理，最终结果待确认 |
| `AuthenticationFailed` | `401`、`403` | 否 |
| `Rejected` | 其他 4xx、3xx | 否 |
| `NotSent` | DNS、建连、TLS 失败、目标被拦截、凭据缺失、`429` | 否 |
| `Unknown` | 超时、连接中断、`408`、所有 5xx（含带 `Retry-After` 的 `503`） | 可能已执行 |
| `Cancelled` | 调用方取消 | 可能已执行 |

`NotSent` 带有 `Transient` 标记：网络故障和 `429` 限流属于暂时性问题（`Transient = true`），稍后重发可能成功；目标被拦截或凭据缺失属于配置错误，重发无意义。网关在上游执行完毕后仍可能返回 `503`，因此所有 5xx 一律归类为 `Unknown`（保留 `Retry-After` 供参考）。

调用 `response.EnsureSucceeded(...)` 时对应的错误码：目标未配置 `49030`、未发出 `49031`、对方拒绝 `49032`、结果未知 `49033`、已受理但未完成 `49034`（仅在 `allowAccepted: false` 时抛出）。

## 事务内入队与可靠投递

当业务要求「本地数据提交成功，外部系统就必须可靠收到」时，在业务事务内入队，交由后台投递器负责发送、重试与状态追踪。

### 1. 在业务事务中入队

注入 `IDeliveryOutbox`，将业务表写入与 `EnqueueAsync` 放在同一个数据库事务里：

```csharp
using System.Globalization;
using TenonAdmin.Integration;

var tran = await docs.Db.Ado.UseTranAsync(async () =>
{
    var doc = new SampleDoc { Title = title };
    await docs.InsertAsync(doc);

    await outbox.EnqueueAsync(new DeliveryRequest
    {
        Adapter = SampleDocSyncAdapter.AdapterName,
        Operation = "doc.create",
        DeliveryKey = $"sample-doc:{doc.Id}",
        BusinessKey = doc.Id.ToString(CultureInfo.InvariantCulture),
        Payload = new SampleDocPayload(doc.Title),
    }, cancellationToken);
});
if (!tran.IsSuccess) throw tran.ErrorException;
```

入队必须遵守四条规则：

- **必须在活动事务内调用**，否则返回错误码 `49041`；如果确实不需要伴随本地业务表写入，显式设置 `Standalone = true`。
- **幂等键一致性**：相同的 `DeliveryKey` 搭配完全相同的适配器、操作与业务数据重复入队时，直接返回原记录；若内容不一致则返回错误码 `49042`。
- **数据脱敏**：`Payload` 只存放业务数据，不要放入任何密钥或凭据。
- **同库且无网络请求**：事务内禁止直接发起 HTTP 请求；业务数据与投递表须在同一个主数据库中，跨库无法共享本地事务。

### 2. 实现投递适配器

继承 `DeliveryAdapterBase` 并以集合方式注册到依赖注入容器：

```csharp
using TenonAdmin.Integration;

public class SampleDocSyncAdapter(OutboundAdapterServices services) : DeliveryAdapterBase(services)
{
    public const string AdapterName = "sample-doc-sync";
    public override string Name => AdapterName;
    protected override string TargetName => "partner";

    // 必须如实声明对方能力；拿不准时保持 false
    public override bool SupportsIdempotency => true;
    public override bool SupportsQuery => true;

    public override async Task<DeliverySendResult> SendAsync(
        DeliveryContext context, CancellationToken cancellationToken)
    {
        var response = await PostJsonAsync(
            "tickets",
            context.ReadPayload<SampleDocPayload>(),
            context.SendOptions,
            cancellationToken);

        return DeliverySendResult.From(response, ReadJson<PartnerTicketStatus>(response)?.TicketNo);
    }

    // SupportsQuery 为 true 时重写 QueryAsync，把对方状态映射为 Succeeded、Accepted、Failed 或 NotFound
}
```

注册适配器：

```csharp
builder.Services.TryAddEnumerable(
    ServiceDescriptor.Scoped<IDeliveryAdapter, SampleDocSyncAdapter>());
```

开发适配器时注意三点：

- `context.SendOptions` 已自动注入幂等请求头（由目标的 `IdempotencyHeader` 指定，默认 `Idempotency-Key`）与投递任务关联。
- `SupportsIdempotency` 和 `SupportsQuery` 直接决定超时或断连（结果未知）时的恢复动作：如果对方实际上并不按幂等键去重，却声明了 `SupportsIdempotency = true`，响应丢失后的自动重发会导致对方重复执行。不确定时务必保持 `false`。
- 如果在适配器中手动返回 `NotSent`（例如对方用 HTTP 200 响应体提示「系统繁忙请重试」），需要把 `Transient` 设为 `true` 才会触发退避重试；否则按配置类故障处理，直接转为「重试耗尽」。
- 适配器名称会持久化到投递记录，须为 1 到 64 位字母、数字及 `._-`，全局不区分大小写唯一（非法或重名将阻止启动）；修改名称前请先处理完存量任务。

### 3. 投递器执行机制与乐观锁并发控制

后台定时任务 `itg-delivery` 扫描到期记录时，采用**乐观锁版本号（并发校验值）**保证多副本与人工操作之间的并发安全：

1. 领取任务时，将记录状态更新为处理中并递增乐观锁版本号。
2. 在数据库事务外调用适配器的 `SendAsync` 或 `QueryAsync`。
3. 回写结果时校验记录的乐观锁版本号是否与领取时一致。如果执行期间记录已被其他节点或管理员人工改动，本次回写自动忽略，仅追加一条尝试记录，防止迟到响应覆盖最新状态。

**不同结果与异常的自动处理规则**：

| 场景 | 自动处理策略 |
|---|---|
| 暂时性未发出（网络异常、`429`） | 指数退避重发：从 30 秒起翻倍，最长 1 小时（若对方返回更长的 `Retry-After` 则取更长值）；达到 8 次或入队超过 24 小时转「重试耗尽」 |
| 配置类未发出（目标拦截、凭据缺失） | 不自动重发，直接转「重试耗尽」并触发告警，修复配置后人工重试 |
| 结果未知（超时、断连、5xx、进程崩溃恢复） | 对方支持幂等去重 → 沿用原 `DeliveryKey` 退避重发；仅支持查询 → 先调用 `QueryAsync` 确认真实状态；两者都不支持 → 直接转「待核对」并告警 |
| 已受理待确认（HTTP 202） | 适配器支持查询时每 60 秒轮询一次，否则等待对方回调；超过 72 小时仍未确认则转「待核对」 |

当任务进入「待核对」「重试耗尽」或「失败」状态时，系统会调用所有已注册的 `IDeliveryAlertSink`（默认写一条 `Warning` 日志）。如需接入邮件、企微或钉钉告警，使用 `TryAddEnumerable` 追加自定义实现即可。

### 4. 接收对方回调确认

当外部系统采用异步回调通知最终结果时，编写一个开放接口并调用 `IDeliveryConfirmationService.ConfirmAsync`。为防止一个合作方越权确认另一个合作方的任务，必须满足三条安全约束：

1. `Adapters` 必填，限定该回调端点只允许确认指定适配器的投递记录。
2. 先按当前调用应用的数据范围校验关联业务记录存在且有权访问，再传入 `BusinessKey`。
3. 尚未实际发出过的投递不接受回调。

```csharp
[HttpPost("ticket-status")]
public async Task<Result<PartnerTicketCallbackResult>> TicketStatus(
    PartnerTicketCallback input, CancellationToken cancellationToken)
{
    // 不可直接信任外部传入的 DeliveryKey，先按本应用的数据范围核实关联单据
    var ticket = PartnerTicketService.TryParseTicketId(input.DeliveryKey, out var ticketId)
        ? await tickets.Query()
            .Where(t => t.Id == ticketId)
            .WhereInScope(app.DataScope, t => t.PartnerCode)
            .FirstAsync(cancellationToken)
        : null;

    var outcome = ticket is null
        ? DeliveryConfirmOutcome.NotFound
        : await confirmations.ConfirmAsync(new DeliveryConfirmation
        {
            DeliveryKey = input.DeliveryKey,
            Succeeded = input.Status == "done",
            Adapters = [PartnerTicketSyncAdapter.AdapterName],
            BusinessKey = ticket.Id.ToString(CultureInfo.InvariantCulture),
            RemoteReference = input.TicketNo,
        }, cancellationToken);

    return Result<PartnerTicketCallbackResult>.Ok(new(outcome.ToString()));
}
```

任意校验不通过均返回 `NotFound`（不泄露任务是否存在）；重复的相同回调返回 `AlreadyApplied`；与已确认结论冲突的回调不会覆盖原结果。完整示例见 `IntegrationSample` 中的 `PartnerCallbackOpenController`。

### 5. 人工处理规则与并发校验

管理后台「发送任务」详情页允许执行的操作由服务端根据任务状态、适配器能力和尝试历史动态计算，不可通过直接调接口绕过：

- **重试**：适用于「失败」记录，或本轮未发生「对方不支持去重且结果未知」的「重试耗尽」记录；重试沿用原 `DeliveryKey`。
- **查询对方结果**：仅在适配器 `SupportsQuery` 为 `true` 时可用。
- **确认已成功 / 确认未执行**：必须填写处理说明；执行「确认未执行」后，任务会按常规退避规则重新发送。
- **取消**：关闭任务，停止后续自动处理。

当执行**重试**、**确认未执行**，或通过查询确认对方不存在该记录时，系统会开启新一轮发送：尝试次数预算、自动处理截止时间、确认时限和外部引用编号都会重新计算，上一轮已处理的异常不再阻碍本轮调度。

所有人工操作提交时都须回传页面当前持有的乐观锁版本号（并发校验值）。如果期间记录已被后台投递器或其他管理员修改，接口返回错误码 `49046`（提示刷新后重新判断）；若当前状态不允许该操作，返回 `49045`。所有人工操作均记入系统操作日志。

## 核心配置项与数据保留

所有配置位于 `TenonAdmin:Integration` 节，缺省即采用默认值；配置值不合法时应用会在启动阶段报错并指明具体配置键。

### 关键配置参考

| 配置键 | 默认值 | 说明 |
|---|---|---|
| `Credentials:DefaultLifetimeDays` | `365` | 凭据默认有效期（天），`0` 表示不过期 |
| `Credentials:MaxActivePerApp` | `5` | 单个应用同时有效凭据上限（轮换期允许临时多 1 把） |
| `Credentials:DefaultRotationOverlapHours` | `24` | 凭据轮换默认并存窗口（小时），上限 `720`；`0` 表示旧凭据立即失效 |
| `OpenApi:Versions` | `["v1"]` | 开放接口版本列表，每项形如 `v1`、`v2` |
| `OpenApi:DefaultRateLimitPerMinute` | `600` | 应用默认每分钟调用上限，`0` 表示不限 |
| `OpenApi:AuthFailuresPerMinutePerIp` | `30` | 来源每分钟允许的最大认证失败次数，`0` 表示不限 |
| `Outbound:DefaultTimeoutSeconds` | `30` | 出站目标未单独设置时的超时时间（秒） |
| `Delivery:MaxAttempts` | `8` | 每轮发送的最大尝试次数 |
| `Delivery:MaxAgeHours` | `24` | 入队后自动重试的最大有效时长（小时） |
| `Delivery:LeaseSeconds` | `120` | 投递器领取租约时长（秒），**必须大于最长出站超时 + 30 秒安全余量** |
| `Delivery:BackoffBaseSeconds` / `BackoffMaxSeconds` | `30` / `3600` | 指数退避基数与上限（秒） |
| `Delivery:ConfirmPollSeconds` / `ConfirmDeadlineHours` | `60` / `72` | 异步受理后的轮询间隔（秒）与确认等待上限（小时） |
| `Delivery:MaxConcurrency` | `4` | 单轮调度按适配器分组的最大并发数（`1..32`，同一适配器内仍顺序执行；`1` 表示纯串行） |

关于租约安全校验：如果单次出站调用设置了比 `LeaseSeconds - 30` 更长的超时，框架会自动截断并记录一条警告，确保调用不会拖过租约期限导致并发恢复重叠。

### 过期数据清理（`itg-retention`）

内置清理任务每天 03:30 分批清理历史数据，天数设为 `0` 表示永久保留：

| 配置键 | 默认值（天） | 清理范围 |
|---|---|---|
| `Retention:InboundLogDays` | `30` | 开放接口调用记录 |
| `Retention:OutboundLogDays` | `30` | 第三方接口调用记录 |
| `Retention:DeliveryDays` | `90` | 处于「成功」或「已取消」状态的投递及其尝试记录（按完成时间计） |

处于待处理、处理中、已受理待确认、待核对、重试耗尽和失败状态的投递记录**永不自动删除**。

## 开发与错误码速查

| 现象或错误码 | 原因与处理方式 |
|---|---|
| 启动报 `TenonAdmin:Integration:...` | 配置项数值或格式非法，按异常信息中的具体配置键修正 |
| 启动报「开放接口声明不合法」 | 控制器不满足开放端点四条规范，按异常列出的动作逐项修正 |
| 启动报「可靠投递适配器声明不合法」 | 适配器名称不符合 `1–64` 位字符规则，或存在重名适配器 |
| `49004` | 写入数据中的业务范围值超出当前应用绑定的范围 |
| `49030`（`target_unknown`） | 出站客户端引用的 `TargetName` 未在 `Outbound:Targets` 中配置 |
| `49031`–`49034` | `EnsureSucceeded` 转换的出站异常：未发出（`49031`）、对方拒绝（`49032`）、结果未知（`49033`）、已受理未完成（`49034`） |
| `49041` / `49042` / `49043` | 入队错误：未在事务内调用（`49041`）、同一 `DeliveryKey` 传入了不同内容（`49042`）、适配器未注册（`49043`） |
| `49045` / `49046` | 人工操作错误：当前任务状态不允许该操作（`49045`）、乐观锁版本号已变更（`49046`，刷新页面后重试） |
| 回调确认返回 `NotFound` | 任务不属于端点声明的 `Adapters`、业务单据不在调用应用数据范围内，或任务尚未发出过 |
| `dns_failed`、`connection_failed`、`tls_failed`、`connect_timeout` | 请求未到达对方，属于暂时性故障，可安全重发 |
| `timeout`、`transport_error`、`response_ended` | 结果未知，对方可能已处理，未确认去重能力前不要盲目重发 |
