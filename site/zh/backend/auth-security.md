# 认证、会话与令牌

TenonAdmin 默认采用「短期 JWT 访问令牌 + 服务端可吊销会话」的认证方案。本地开发可以零配置直接启动；进入生产环境前，唯一必须手动配置的是至少 32 字节的 JWT 签名密钥。其余会话模式、并发策略与超时限制均有默认配置，可按实际安全等级逐步收紧。

上线前的安全检查清单见[部署指南](/zh/guide/deployment/)；图形验证码、登录锁定、限流、双因素认证（TOTP）、密码策略与脱敏见[安全防护与多因素认证](/zh/backend/security-hardening)；第三方单点登录见[外部登录（SSO）](/zh/backend/external-login)。

## 按部署阶段核对必备项

| 部署阶段 | 必须处理 | 可按需开启 |
| --- | --- | --- |
| 本地开发 | 记录首次启动时日志打印的随机超管密码；开发环境会自动在 `data/dev-jwt.key` 生成临时签名密钥 | Cookie 会话、并发限制、闲置超时 |
| 单副本生产 | 显式配置至少 32 字节的 `TenonAdmin:Jwt:SecretKey` | Cookie 会话、并发限制、闲置与绝对超时 |
| 多副本生产 | 完成单副本配置，并启用 Redis 共享缓存承载会话活跃状态 | 结合 SignalR 实时推送强退通知、收紧并发会话策略 |

安全相关配置分为两类：`appsettings.json`（或环境变量）决定部署基线，修改后通常需要重启生效；配置中心里的 `sys.security.*` 属于运行时策略，保存后立即生效。

## 登录流程与密码校验

一次标准的账号密码登录按以下顺序执行：

1. 检查账号是否处于登录失败锁定状态。
2. 若启用了图形验证码，校验并一次性消费验证码。
3. 查询账号并校验密码。
4. 校验密码是否过期（过期时标记强制改密，不阻断本次登录）。
5. 若启用了短信二次验证或 TOTP，触发对应二次验证步骤。
6. 创建服务端会话，签发访问令牌与刷新令牌。

**密码哈希与防账号枚举**：默认实现 `Pbkdf2PasswordHasher` 使用 PBKDF2 算法加盐存储密码。在校验账号和密码时（`AuthService.ValidateUserAsync`），无论账号不存在还是密码不正确，接口都会统一返回 `ErrorCode.PasswordWrong`；账号不存在时也会执行一次等价耗时的哈希校验，采用时间恒定策略消除耗时差异，防止攻击者通过响应内容或响应时间探测有效账号。

## JWT 访问令牌与刷新令牌

框架将令牌拆分为两种角色（实现见 `Core/Security/ITokenProvider.cs`）：

- **访问令牌（Access Token）**：有效期较短的 JWT，不落库，随请求头 `Authorization: Bearer <token>` 携带。
- **刷新令牌（Refresh Token）**：有效期较长，服务端数据库仅保存其 SHA-256 哈希，支持轮换与吊销。

部署期配置位于 `TenonAdmin:Jwt`（`AdminJwtOptions`）：

```jsonc
{
  "TenonAdmin": {
    "Jwt": {
      "SecretKey": "replace-with-a-strong-secret-at-least-32-bytes",
      "Issuer": "TenonAdmin",
      "ExpireMinutes": 120,
      "RefreshExpireMinutes": 10080
    }
  }
}
```

| 配置键 | 默认值 | 说明 |
| --- | --- | --- |
| `TenonAdmin:Jwt:SecretKey` | `null` | 签名密钥，长度不少于 32 字节 |
| `TenonAdmin:Jwt:Issuer` | `TenonAdmin` | 令牌签发者（`iss` Claim） |
| `TenonAdmin:Jwt:ExpireMinutes` | `120` | 访问令牌默认有效期（分钟） |
| `TenonAdmin:Jwt:RefreshExpireMinutes` | `10080` | 刷新令牌默认有效期（分钟，默认 7 天） |

### 签名密钥解析规则

启动时由 `JwtKeyResolver` 决定使用的签名密钥：

- **已配置 `SecretKey`**：直接使用。如果长度不足 32 字节，应用直接报错并拒绝启动，防止使用弱密钥。
- **生产环境未配置 `SecretKey`**：直接拒绝启动，避免多副本各自随机生成不同密钥导致用户随机掉线。
- **开发环境未配置 `SecretKey`**：自动生成 64 字节密钥并持久化至 `{ContentRoot}/data/dev-jwt.key`，同时在控制台打印提示。重启开发服务后密钥保持不变，已签发的测试令牌不会失效。

::: warning 生产环境必须配置签名密钥
不要把开发环境自动生成的密钥用于生产环境，也不要将真实密钥提交到代码仓库，建议通过环境变量 `TenonAdmin__Jwt__SecretKey` 或密钥管理服务注入。
:::

### 令牌校验参数与运行时有效期

框架在 `TenonAdminSetup.cs` 中对 JWT 校验做了以下定制：

- `MapInboundClaims = false`：保留 `sub`、`sid`、`sadm`、`org` 等原始 Claim 名称。
- `ValidateAudience = false`：单体管理后台不校验 Audience。
- `ValidateLifetime = true`：严格校验令牌有效期。
- `ClockSkew = TimeSpan.FromSeconds(30)`：将时钟容差从默认的 5 分钟收紧至 30 秒。
- `NameClaimType = unique_name`：将登录账号映射为 `User.Identity.Name`。

访问令牌与刷新令牌的有效期支持在配置中心动态调整，签发时会通过 `ISecurityPolicyProvider.GetSessionTtlAsync()` 优先读取数据库配置，未配置时回退到 `TenonAdmin:Jwt`：

| 运行时配置键 | 回退默认值 |
| --- | --- |
| `sys.security.session.accessMinutes` | `TenonAdmin:Jwt:ExpireMinutes` |
| `sys.security.session.refreshMinutes` | `TenonAdmin:Jwt:RefreshExpireMinutes` |

## 服务端会话与强制下线

会话生命周期由 `SessionService` 管理。登录时会生成 GUID v7 格式的 `sessionId` 并写入令牌的 `sid` Claim，在线用户列表、续期和强制下线都围绕该标识展开。数据库中的会话表是权威记录，缓存仅用于加速高频校验，时间统一按 UTC 存储。

### 强制下线如何立即生效

每个受保护请求经过 `[RolePermission]` 或 `[ActiveSession]` 时，都会调用 `ISessionService.IsActiveAsync(sid)` 校验会话是否仍处于活跃状态（见[请求处理流程](/zh/backend/request-pipeline)）。当管理员在「在线用户」中踢出指定会话（`RevokeAsync`），或停用、删除用户（`RevokeAllForUserAsync`）时，服务端会立即把数据库中的会话与刷新令牌标记为已吊销，并删除对应缓存：

```csharp
public virtual async Task RevokeAsync(string sessionId)
{
    // 1. 标记会话记录的 RevokedAt
    // 2. 将关联刷新令牌标记为 Status = Revoked
    // 3. 移除缓存，下一次请求校验会话立即返回 401
    await cache.RemoveAsync(CacheKeys.Session(sessionId));
}
```

即使被踢用户手中的访问令牌尚未到期，下一次请求也会立即收到 HTTP 401，超级管理员同样受此约束。

### 单机内存与多副本 Redis

- **单实例部署（默认内存缓存）**：会话缓存保存在当前进程内存中，单副本下强制下线立即生效。
- **多副本部署（Redis 共享缓存）**：必须安装并启用 `TenonAdmin.Caching.Redis`。如果多副本仍使用进程内内存缓存，节点 A 执行踢人后，节点 B 在缓存过期前仍可能认为该会话活跃。接入 Redis 后，任意副本清除会话缓存都会对整个集群立即生效。

### 刷新令牌轮换与重放保护

每次使用刷新令牌换取新令牌时（`SessionService.RefreshAsync`），服务端通过条件更新把当前刷新令牌状态从 `Active` 改为 `Used`，并签发新的刷新令牌。如果一张已经使用过的刷新令牌被再次提交，系统会判定为令牌泄露或重放攻击，直接吊销整个会话，强制相关终端重新登录。

### 并发会话与超时策略

会话限制集中在 `TenonAdmin:Security:Session`（`AdminSessionOptions`）：

```jsonc
{
  "TenonAdmin": {
    "Security": {
      "Session": {
        "Mode": "Multi",
        "MaxConcurrent": 0,
        "IdleMinutesNormal": 0,
        "IdleMinutesMfa": 0,
        "AbsoluteHours": 0,
        "ActivityThrottleSeconds": 60
      }
    }
  }
}
```

| 配置键 | 默认值 | 说明 |
| --- | --- | --- |
| `Mode` | `Multi` | `Multi` 允许多端同时在线；`Single` 表示新登录自动踢掉该用户的旧会话 |
| `MaxConcurrent` | `0` | 最大并发会话数；大于 `0` 时超出后按登录时间吊销最旧会话，`0` 表示不限制 |
| `IdleMinutesNormal` | `0` | 普通用户闲置超时时间（分钟）；`0` 表示不启用 |
| `IdleMinutesMfa` | `0` | 已启用 TOTP 的用户闲置超时时间（分钟）；`0` 表示沿用 `IdleMinutesNormal` |
| `AbsoluteHours` | `0` | 单个会话最长存活小时数；`0` 表示仅随刷新令牌过期 |
| `ActivityThrottleSeconds` | `60` | 开启闲置超时后，将活跃时间写回数据库的节流间隔（秒） |

并发会话裁剪采用「先插入新会话，再按最新时间保留前 N 条」的数据库收敛策略，不依赖单机内存锁，因此在多副本并发登录时依然能得到一致结果。

## HttpOnly Cookie 会话模式与 CSRF 防护

默认情况下，登录与刷新接口在 JSON 响应体中返回访问令牌和刷新令牌，适合普通前后端分离项目。如果希望避免刷新令牌暴露给前端 JavaScript，可以开启 Cookie 会话模式（属于部署期配置，修改后需重启）：

```jsonc
{
  "TenonAdmin": {
    "Security": {
      "Session": {
        "CookieMode": true,
        "CookieDomain": null
      }
    }
  }
}
```

开启 `CookieMode = true` 后的行为变化：

- **刷新令牌仅存 HttpOnly Cookie**：服务端将刷新令牌写入名为 `tenon_rt` 的 `HttpOnly` Cookie，登录与刷新接口的 JSON 响应体中不再返回明文 `refreshToken`。
- **启用双提交 CSRF 防护**：同时下发前端可读的 `tenon_csrf` Cookie。客户端发起写请求时必须在请求头携带 `X-Tenon-CSRF`，服务端使用常量时间比对请求头与 Cookie 值，防止跨站请求伪造。
- **响应标记与前端联动**：登录响应会附带 `sessionMode: "cookie"` 与 `csrfRequired: true`。内置的 Vue 与 React 前端模板已自动配置 `credentials: 'include'` 并透传 `X-Tenon-CSRF`，访问令牌仅保存在内存中，页面刷新后通过 `HttpOnly` Cookie 静默续期。
- **认证头不变**：业务 API 依然通过 `Authorization: Bearer <accessToken>` 与每请求 `sid` 校验完成鉴权，Cookie 仅承载刷新令牌与 CSRF 校验值。

如果前端与后端部署在同源反向代理下，`CookieDomain` 保持 `null`（当前主机）即可；若跨子域部署，需显式配置 `CookieDomain`（例如 `.example.com`），并配合 HTTPS 与 CORS 凭证设置。

## 相关文档

- 需要配置图形验证码、短信验证、TOTP 双因素认证、登录锁定、接口限流、密码策略与日志脱敏，请继续阅读[安全防护与多因素认证](/zh/backend/security-hardening)。
- 需要接入 OIDC、企业微信、钉钉、GitHub 或微信开放平台登录，请阅读[外部登录（SSO）](/zh/backend/external-login)。
