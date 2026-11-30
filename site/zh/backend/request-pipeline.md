# 请求处理流程

在业务控制器方法上添加不带参数的 `[RolePermission]` 特性，框架就会自动根据路由模板生成权限码（例如 `GET:/api/v1/ping`），全站无需硬编码权限字符串，在后台角色菜单界面勾选路由即可完成授权。整个 HTTP 请求从进入后端到返回 JSON，会依次经过认证、会话校验、角色权限、数据范围上下文、控制器执行与统一响应包装等环节。

## 请求处理全景

```text
HTTP 请求
  │
  ├─ ① JWT 认证          校验令牌签名与有效期，保留原始 Claim（sub / sid / sadm / org / unique_name）
  │                      未登录或令牌过期时，返回 HTTP 401 与统一错误响应（40006）
  │
  ├─ ② 会话与权限校验     [RolePermission] / [ActiveSession] 授权过滤器
  │                      校验服务端会话 sid 是否活跃（强制下线立即生效）
  │                      超级管理员（sadm = true）直接放行
  │                      普通用户按「请求方法:/路由模板」比对角色权限集合
  │
  ├─ ③ 数据范围上下文     在授权阶段解析当前用户的有效机构范围，写入 IDataScopeContext
  │                      后续数据库查询与写操作自动按机构范围过滤
  │
  ├─ ④ 控制器与业务执行   进入控制器 Action 与领域服务，读写数据库或触发业务异常
  │
  └─ ⑤ 响应包装与异常     ResultEnvelopeFilter 将 2xx 业务对象自动包装为 Result<T>
                         AdminExceptionFilter 将可预期业务异常转为带有数字错误码的响应
```

## 按响应现象快速排查

排查接口异常时，可以按请求经过的顺序逐关定位：

| 现象 | 优先检查的环节 |
| --- | --- |
| 未登录或令牌失效，返回 HTTP 401 | ① JWT 签名密钥、令牌有效期与 Claim 声明 |
| 登录正常，但接口返回 HTTP 403 无权限 | ② 路由模板生成的权限码、角色菜单勾选情况与权限缓存 |
| 接口正常进入，但看到的数据范围不对 | ③ 实体是否实现 `IOrgScoped`、`CreateOrgId` 字段与数据范围配置 |
| 实际响应里有外层 `data`，但前端生成的类型里没有 | ⑤ 控制器方法是否显式声明返回 `Result<T>` |

前三关都在控制器方法执行之前完成。如果断点根本没有进到控制器代码，先检查令牌、会话和权限配置，不必从 SQL 或 DTO 入手。

## ① 认证：JWT Bearer

后端直接使用 ASP.NET Core 内置的 `Microsoft.AspNetCore.Authentication.JwtBearer` 中间件，核心配置位于 `TenonAdminSetup.cs`：

```csharp
services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<SymmetricSecurityKey>((o, signingKey) =>
    {
        o.MapInboundClaims = false; // 保留原始 Claim 名称，不做旧版命名空间映射
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = options.Jwt.Issuer,
            IssuerSigningKey = signingKey,
            ValidateAudience = false,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = JwtRegisteredClaimNames.UniqueName,
        };
        o.Events = new JwtBearerEvents { OnChallenge = /* 返回统一响应结构 */ };
    });
```

**保留原始 Claim 名称**：.NET 默认会把 `sub` 等标准声明映射为较长的 XML 命名空间 URI。设置 `MapInboundClaims = false` 后，框架会直接保留原始字段名，集中定义在 `TokenClaimNames`（`Core/Security/ITokenProvider.cs`）中：

| Claim | 常量 | 含义 |
| --- | --- | --- |
| `sub` | `JwtRegisteredClaimNames.Sub` | 用户主键 ID |
| `sid` | `TokenClaimNames.SESSION_ID` | 会话标识，用于在线管理与强制下线 |
| `sadm` | `TokenClaimNames.SUPER_ADMIN` | 超级管理员标记，值为 `"true"` 时跳过权限码比对 |
| `org` | `TokenClaimNames.ORG_ID` | 用户归属机构 ID |
| `unique_name` | `JwtRegisteredClaimNames.UniqueName` | 登录账号，映射为 `User.Identity.Name` |

**统一 401 响应格式**：当请求缺少令牌或令牌已过期时，`JwtBearer` 默认只会返回空响应体的 401。内核通过 `OnChallenge` 事件将其改写为与业务接口一致的 `Result<T>` 结构（错误码为 `ErrorCode.TokenInvalid`，数值 `40006`）：

```csharp
OnChallenge = async ctx =>
{
    ctx.HandleResponse();
    ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
    ctx.Response.ContentType = "application/json";
    await ctx.Response.WriteAsJsonAsync(Result<object>.Fail(ErrorCode.TokenInvalid));
};
```

这样无论前端遇到未登录、令牌过期还是权限不足，收到的 JSON 结构都完全一致，可以用同一套拦截器按错误码统一处理。

::: tip 默认要求认证
`MapTenonAdmin()` 内部使用 `MapControllers().RequireAuthorization()` 注册路由，所有控制器端点默认必须先通过认证。登录、验证码、健康检查等公开接口需要显式标注 `[AllowAnonymous]`。
:::

## ② 会话校验与 `[RolePermission]` 授权

接口级权限由实现 `IAsyncAuthorizationFilter` 的 `RolePermissionAttribute` 负责。该特性不需要传入权限字符串，内部按以下顺序执行：

```csharp
// 1. 必须已通过 JWT 认证
if (user.Identity?.IsAuthenticated != true)
    // 返回 401 与错误码 40006

// 2. 校验服务端会话是否仍然活跃（超级管理员同样受此约束）
var sessionId = user.FindFirstValue(TokenClaimNames.SESSION_ID);
if (!await sessions.IsActiveAsync(sessionId))
    // 返回 401 与错误码 40006

// 3. 超级管理员直接放行，并将数据范围设为不限制
if (user.HasClaim(TokenClaimNames.SUPER_ADMIN, "true"))
{
    scopeContext.Current = DataScopeResult.Unrestricted;
    return;
}

// 4. 普通用户：解析数据范围并写入 IDataScopeContext
// 5. 比对当前路由对应的权限码
var code = PermissionCode.Build(method, routeTemplate);
if (!codes.Contains(code))
    // 返回 403 与错误码 41001
```

**权限码直接来自规范化路由**：`PermissionCode.Build` 是全站唯一的权限码生成函数：

```csharp
public static string Build(string httpMethod, string? routeTemplate) =>
    $"{httpMethod.ToUpperInvariant()}:/{(routeTemplate ?? "").TrimStart('/').ToLowerInvariant()}";
// 示例：GET:/api/v1/ping 或 DELETE:/api/v1/sys/role/{id}
```

权限码基于路由模板而不是实际 URL 生成，因此带路径参数的接口（如 `role/{id}`）权限码固定不变。授权过滤器、菜单管理里的接口清单（`MenuController.Routes`）以及操作日志默认名称共用同一个方法，保证配置与校验完全一致。

**强制下线立即生效**：每次请求都会校验 `ISessionService.IsActiveAsync(sid)`。当管理员在「在线用户」中将某人踢下线时，对应会话在数据库标记为吊销且缓存立即清除，被踢用户的访问令牌即使尚未过期，下一次请求也会立即收到 `401`。

::: tip 任意登录用户接口使用 `[ActiveSession]`
个人中心、修改密码、退出登录这类端点不需要配置菜单权限，但同样需要响应强制下线。为它们标注 `[ActiveSession]` 即可：它只执行认证检查与会话活跃度校验，跳过权限码比对。如果只标注 ASP.NET Core 内置的 `[Authorize]`，被踢下线后未过期的访问令牌在到期前仍可访问该接口。
:::

## ③ 数据范围上下文：`IDataScopeContext`

在授权阶段完成校验后，过滤器会立即解析当前用户的有效数据范围并写入请求级的 `IDataScopeContext`：

```csharp
// 超级管理员
scopeContext.Current = DataScopeResult.Unrestricted;

// 普通用户（优先读取缓存）
var userId = long.Parse(user.FindFirstValue(JwtRegisteredClaimNames.Sub)!);
scopeContext.Current = await dataScopeProvider.ResolveAsync(userId, abort);
```

在控制器执行前完成这一步，是为了让后续的数据库查询自动生效。只要实体继承自 `DataEntity`（或实现 `IOrgScoped`），SqlSugar 全局查询过滤器就会自动附加机构过滤条件，业务代码无需逐个接口手写筛选逻辑。修改和删除操作也会在写入前先按数据范围校验目标记录，防止越权修改其他机构的数据。完整机制见[多组织数据权限](./data-scope.md)。

## ④ 控制器执行与统一响应包装

控制器执行完毕后，全局过滤器会统一整理返回结果与业务异常，确保前端始终收到结构一致的 JSON 响应。

### 正常返回自动包装

`ResultEnvelopeFilter`（实现 `IAsyncResultFilter`）负责兜底包装业务返回结果。控制器直接 `return dto;` 时，它会自动将其包装为 `Result<T>`：

```csharp
public static bool TryWrap(IActionResult result, out ObjectResult wrapped)
{
    wrapped = null!;
    if (result is not ObjectResult obj) return false;                     // 文件下载、状态码结果保持原样
    if (obj.Value is IResultEnvelope) return false;                       // 已经是 Result<T> 则直接放行
    if (obj.StatusCode is int sc && (sc < 200 || sc >= 300)) return false; // 非 2xx 响应不包装
    wrapped = new ObjectResult(Result<object?>.Ok(obj.Value)) { StatusCode = obj.StatusCode };
    return true;
}
```

::: warning 需要生成前端 TypeScript 类型时，请显式声明 `Result<T>`
`ResultEnvelopeFilter` 在结果执行阶段才包装响应体，ASP.NET Core 的 OpenAPI 分析器无法感知这一步。如果控制器直接返回 `Dto` 而非 `Result<Dto>`，生成的 OpenAPI 文档中会缺少外层包装结构，导致前端通过 `npm run gen:api` 生成的类型与运行时响应不一致。建议对外接口与内置控制器保持一致，显式声明返回 `Result<T>`。
:::

### 业务异常与系统异常处理

账号密码错误、验证码过期、无操作权限等可预期的业务失败，统一抛出 `AdminException`。`AdminExceptionFilter` 会捕获该异常，将其转换为带有数字错误码的 JSON 响应返回：

```csharp
public void OnException(ExceptionContext context)
{
    if (context.Exception is not AdminException ex) return;
    logger.LogInformation("业务失败 {Code}({MsgKey}):{Path}", (int)ex.Code, ex.MsgKey, ...);
    context.Result = new ObjectResult(Result<object>.From(ex));
    context.ExceptionHandled = true;
}
```

关于异常处理有两点约定：

- **业务异常与程序异常分开处理**：可预期的业务失败记录为 `Information` 级日志，避免触发误告警；未捕获的系统异常不会在此被吞掉，而是由 `ExceptionLogFilter` 旁路记录异常详情后，继续交由 ASP.NET Core 返回 500 错误，保留完整堆栈以便定位缺陷。
- **错误响应只返回数字码与参数**：统一响应包含 `{ code, msgKey, args, message }`，其中 `code` 为 `ErrorCode` 枚举对应的数字值。后端不负责多语言错误文案，由前端根据 `code` 或 `msgKey` 本地化展示。

## 一次请求的完整过程示例

以普通用户调用「删除角色」接口（`DELETE /api/v1/sys/role/{id}`）为例，请求会依次走完以下流程：

1. **JWT 认证**：校验请求头中的 Bearer 令牌签名与有效期，提取 `sub`、`sid`、`sadm`、`org` 等声明。
2. **会话校验**：查询 `sid` 对应的会话是否活跃；如果该用户已被强制下线，直接返回 `401`（`40006`）。
3. **角色权限校验**：用户不是超级管理员，生成权限码 `DELETE:/api/v1/sys/role/{id}` 并比对用户权限集合；未命中则返回 `403`（`41001`）。
4. **数据范围注入**：解析用户的有效机构集合并写入 `IDataScopeContext`。
5. **控制器与数据访问**：进入角色删除逻辑，仓储在删除前自动校验目标角色是否落在当前用户的数据范围内，避免越权删除。
6. **响应输出**：执行成功返回统一的 `Result<T>` 响应；如果中途因角色受保护等原因抛出 `AdminException`，则转为对应数字错误码的统一响应返回。
