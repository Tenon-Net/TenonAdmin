# 安全防护与多因素认证

除了基础的 JWT 认证与会话吊销，TenonAdmin 还内置了图形验证码、短信验证、TOTP 双因素认证（2FA）、登录失败锁定、IP 接口限流、密码策略、操作日志脱敏和演示只读模式。绝大多数能力开箱可用，并支持在系统配置中心实时调整开关，无需重启服务。认证与会话主流程见[认证、会话与令牌](/zh/backend/auth-security)。

## 综合安全配置样例

部署期安全参数集中在 `appsettings.json` 的 `TenonAdmin:Security` 节下（另有邮件通道 `TenonAdmin:Email` 与演示模式 `TenonAdmin:DemoMode`）。以下是一份可直接参考的综合样例，列出了常用配置项及其默认值：

```jsonc
{
  "TenonAdmin": {
    "DemoMode": false,
    "Email": {
      "Host": "",
      "Port": 587,
      "SecurityMode": "Auto",
      "EnableSsl": true,
      "From": "",
      "FromName": null,
      "User": null,
      "Password": null,
      "TimeoutMs": 15000
    },
    "Security": {
      "DefaultInitialPassword": null,
      "DataProtection": {
        "Key": "replace-with-base64-encoded-32-bytes-or-longer-key",
        "KeyVersion": 1
      },
      "Captcha": {
        "Enabled": false,
        "Type": "char"
      },
      "LoginLock": {
        "MaxFailCount": 5,
        "LockMinutes": 10
      },
      "RateLimit": {
        "Enabled": true,
        "WindowSeconds": 60,
        "PermitPerWindow": 300,
        "AuthPermitPerWindow": 20
      },
      "SmsOtp": {
        "MfaEnabled": false,
        "LoginEnabled": false,
        "CodeLength": 6,
        "TtlSeconds": 300,
        "ResendSeconds": 60,
        "MaxAttempts": 5,
        "DailySendLimitPerPhone": 10
      },
      "Totp": {
        "Enabled": false,
        "RequireForSuperAdmin": false,
        "Issuer": "TenonAdmin",
        "ChallengeTtlSeconds": 300,
        "ReauthWindowMinutes": 5,
        "RecoveryCodeCount": 10
      }
    }
  }
}
```

## 图形验证码

`CaptchaService` 内置三种不依赖第三方绘图库的 SVG 验证码生成器，默认关闭以方便本地快速开发，生产环境建议按暴露风险开启。配置位于 `TenonAdmin:Security:Captcha`（`AdminCaptchaOptions`）：

| 配置键 | 运行时配置键 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `Captcha:Enabled` | `sys.security.captcha.enabled` | `false` | 是否启用登录图形验证码 |
| `Captcha:Type` | `sys.security.captcha.type` | `char` | 验证码类型：`char`（字符 SVG）、`path`（描边字形）、`math`（算术） |

运行时修改配置中心对应的 `sys.security.captcha.*` 键即可立即生效，未配置时回退到 `appsettings.json` 中的值。

**一次性防重放机制**：验证码签发时使用 GUID v7 生成票据 ID，答案存入缓存并设置 2 分钟有效期。校验时通过 `cache.GetAndRemoveAsync` 原子读取并删除缓存记录，无论输入正确与否，同一张验证码只能使用一次，杜绝并发重放猜测：

```csharp
var stored = await cache.GetAndRemoveAsync<string>(CacheKeys.Captcha(captchaId!));
AdminException.ThrowIf(stored is null, ErrorCode.CaptchaExpired); // 40002
AdminException.ThrowIf(!string.Equals(stored, code, StringComparison.OrdinalIgnoreCase),
    ErrorCode.CaptchaWrong); // 40003
```

如果需要接入图片点选、滑块或第三方行为验证码，只需实现 `ICaptchaProvider` 并在 `AddTenonAdmin()` 之前注册，再将 `Captcha:Type` 指向新实现即可。

## 短信验证码与免密登录

短信验证支持两种独立场景：登录时的短信二次验证，以及手机号免密登录。两个开关互不影响，默认均关闭，可在配置中心「安全策略」页随时开关：

| 运行时配置键 | 部署期回退键 | 默认值 | 用途 |
| --- | --- | --- | --- |
| `sys.security.mfa.enabled` | `SmsOtp:MfaEnabled` | `false` | 短信二次验证：账号密码通过后再校验一次短信码 |
| `sys.security.smsLogin.enabled` | `SmsOtp:LoginEnabled` | `false` | 短信免密登录：直接使用手机号与短信码登录 |

### 短信二次验证流程

当账号锁定检查、图形验证码、账号密码和密码策略全部通过后，`AuthService.CheckSmsSecondFactorAsync` 会接管后续步骤：

1. 在缓存中创建绑定「用户 ID」的一次性挑战票据并发送短信码。
2. 向前端返回 `ErrorCode.SmsCodeRequired`（`40009`）信号，并在 `args` 中附带 `challengeId`、`phoneMask` 和重发倒计时。该状态码表示需要完成下一步验证，不会计入登录失败次数。
3. 前端引导用户输入短信码，提交至 `POST /api/v1/auth/login/sms`（重发调用 `POST /api/v1/auth/login/sms/resend`）即可换取正式令牌。

::: warning 未绑定手机号的账号默认跳过短信二次验证
开启短信二次验证后，尚未绑定手机号的账号依然可以仅凭密码登录，避免开启开关后把初始超管或存量账号锁在系统外。用户需先在个人资料或用户管理中绑定手机号才会触发二次验证。如果业务要求「未绑定手机号禁止登录」，可继承 `AuthService` 并覆写 `CheckSmsSecondFactorAsync`。
:::

### 短信免密登录流程

免密登录由两个接口组成：`POST /api/v1/auth/sms/send` 负责发码（开启图形验证码时会同步校验图形码），`POST /api/v1/auth/sms/login` 负责校验手机号与短信码并签发令牌。

为防止攻击者通过发码接口枚举有效手机号，当手机号不存在、账号已停用或被多个账号共用时，发码接口仍会返回与正常情况完全相同的响应结构并执行冷却限制，但不会实际发送短信；后续提交校验统一返回 `SmsCodeExpired`（`40011`）。

::: tip 确保手机号唯一
数据库中的 `Phone` 字段默认没有唯一索引。免密登录要求手机号唯一命中一个启用状态的账号；如果存在多个账号绑定同一手机号，这些账号将无法使用短信免密登录。启用前请在业务录入侧保证手机号唯一。
:::

### 频率限制与接入真实短信服务商

防短信轰炸参数由服务端在 `TenonAdmin:Security:SmsOtp`（`AdminSmsOtpOptions`）强制执行：

| 配置项 | 默认值 | 说明 |
| --- | --- | --- |
| `CodeLength` | `6` | 密码学随机生成的短信码位数 |
| `TtlSeconds` | `300` | 短信码与 MFA 挑战的有效期（秒） |
| `ResendSeconds` | `60` | 同一手机号的重发冷却间隔（秒） |
| `MaxAttempts` | `5` | 单个短信码允许的最大试错次数，超限即作废 |
| `DailySendLimitPerPhone` | `10` | 同一手机号每日最大发送条数 |

短信码与频控计数均保存在缓存中，通过原子读取删除确保单次消费。多副本部署时请启用 Redis 缓存，让冷却时间与每日限额在集群内全局生效。

框架内置的 `LoggingSmsSender` 仅将验证码输出到后端日志，仅供本地开发调试。生产环境可以直接安装纯 BCL 扩展包 `TenonAdmin.Sms`（基于阿里云 V3 `ACS3-HMAC-SHA256` 与腾讯云 V3 `TC3-HMAC-SHA256` HTTP 签名，不引入云厂商 SDK），并在 `AddTenonAdmin()` **之前**注册，按 `purpose`（`mfa`、`login`）映射到对应厂商短信模板：

```csharp
builder.Services.AddTenonAdminSms(builder.Configuration);
builder.Services.AddTenonAdmin(builder.Configuration);
```

在 `appsettings.json` 中通过 `TenonAdmin:Sms` 选择服务商与模板（默认 `Provider` 为 `None` 时仍沿用日志通道；密钥建议经环境变量注入）：

```jsonc
{
  "TenonAdmin": {
    "Sms": {
      "Provider": "Aliyun",
      "Aliyun": {
        "AccessKeyId": "your-ak-id",
        "AccessKeySecret": "your-ak-secret",
        "SignName": "你的签名",
        "DefaultTemplateCode": "SMS_000000000",
        "Templates": { "login": "SMS_LOGIN_01", "mfa": "SMS_MFA_01" }
      }
    }
  }
}
```

如果需要对接其他云厂商或自建短信网关，也可以直接实现 `ISmsSender` 并在 `AddTenonAdmin()` **之前**前置注册以覆盖默认实现：

```csharp
builder.Services.AddSingleton<ISmsSender, CustomSmsSender>();
builder.Services.AddTenonAdmin(builder.Configuration);
```

短信验证相关错误码汇总：

| 错误码 | 名称 | 说明 |
| --- | --- | --- |
| `40008` | `TooManyRequests` | 发送过于频繁或达到每日限额 |
| `40009` | `SmsCodeRequired` | 需要进入短信二次验证步骤（附带挑战参数） |
| `40010` | `SmsCodeWrong` | 短信码错误（`args` 中附带剩余尝试次数 `attemptsLeft`） |
| `40011` | `SmsCodeExpired` | 短信码不存在、已过期、已消费或超过试错上限 |
| `40012` | `SmsLoginDisabled` | 未开启短信免密登录 |

## TOTP 双因素认证（2FA）

TOTP（基于时间的一次性动态口令）默认关闭，与短信二次验证相互独立，可以单独开启，也可以同时启用。用户通过常见手机身份验证器扫描二维码绑定后，登录时在输入密码后需再输入 6 位动态口令。

### 配置项与运行时开关

| 配置键 | 类型 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `sys.security.totp.enabled` | 运行时键 | `false` | TOTP 能力总开关；关闭时绑定、登录校验与恢复码均拒绝 |
| `sys.security.totp.requireForSuperAdmin` | 运行时键 | `false` | 是否强制超级管理员启用 TOTP |
| `TenonAdmin:Security:Totp:Enabled` | 部署期配置 | `false` | 部署期硬开关；设为 `true` 时能力始终开启，管理界面无法关闭 |
| `TenonAdmin:Security:Totp:Issuer` | 部署期配置 | `TenonAdmin` | 身份验证器中显示的签发方名称 |
| `TenonAdmin:Security:Totp:ChallengeTtlSeconds` | 部署期配置 | `300` | 登录 TOTP 挑战有效期（秒） |
| `TenonAdmin:Security:Totp:ReauthWindowMinutes` | 部署期配置 | `5` | 高危操作二次确认有效窗口（分钟） |
| `TenonAdmin:Security:Totp:RecoveryCodeCount` | 部署期配置 | `10` | 每次绑定一次性生成的恢复码数量 |

除了全局开关外，用户管理中还支持按单个账号设置 `ForceTotp`（强制动态口令）。只有在 TOTP 总开关启用时，账号级强制开关才会生效。

### 自助绑定、恢复码与高危再认证

- **自助绑定**：已登录用户可在「账号安全」页（`/personal/security`）发起绑定。调用 `POST /api/v1/auth/mfa/bind/start` 验证当前密码后，返回 `otpauth` 二维码 URI 与一次性密钥；用户输入验证器生成的 6 位口令调用完成接口后落库，并**一次性**返回恢复码列表（服务端仅保存恢复码哈希）。
- **恢复码与管理员清除**：手机丢失时，用户可通过 `POST /api/v1/auth/mfa/recovery`（账号、密码加一条未用过的恢复码）自助清除 MFA 并吊销当前会话，随后重新绑定；管理员也可以调用 `POST /api/v1/sys/mfa/clear` 协助重置。
- **高危操作二次确认**：修改用户权限、清除 MFA、敏感会话管理等接口可标记 `[RequireReauth]`，要求操作者在 `ReauthWindowMinutes` 窗口内通过 `POST /api/v1/auth/reauth` 再次验证密码或 TOTP。
- **密钥加密存储**：用户的 TOTP 种子经由 `ISecretProtector` 加密存储。生产环境启用 TOTP 时，建议显式配置 `TenonAdmin:Security:DataProtection:Key`（解码后不少于 32 字节的 Base64 密钥）与 `KeyVersion`（支持轮换时渐进解密）。

登录过程中涉及的 TOTP 错误码如下：

| 错误码 | 含义 | 前端建议处理 |
| --- | --- | --- |
| `40018` | 账号已绑定 TOTP，需要输入动态口令 | 展示动态口令输入步，提交至 `POST /api/v1/auth/login/totp` |
| `40019` | 动态口令错误 | 提示错误并允许重试 |
| `40020` | 账号被要求使用 TOTP 但尚未绑定 | 通过弹窗引导前往绑定页完成绑定 |
| `40022` | 恢复码无效或已使用 | 提示更换恢复码或联系管理员清除 MFA |

## 登录失败锁定

`LoginLockService` 在校验账号密码之前执行，账号被锁定期间即便输入正确密码也会直接拒绝。配置位于 `TenonAdmin:Security:LoginLock`（`AdminLoginLockOptions`）：

| 配置键 | 运行时配置键 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `LoginLock:MaxFailCount` | `sys.security.loginLock.maxFailCount` | `5` | 连续密码错误触发锁定的次数；`<= 0` 表示关闭 |
| `LoginLock:LockMinutes` | `sys.security.loginLock.lockMinutes` | `10` | 锁定时长（分钟），同时也是失败计数的滑动过期窗口 |

锁定机制包含两项保护细节：

- **只对密码错误计数**：图形验证码填错、账号已锁定或账号已停用均不累加失败次数，防止攻击者恶意延长正常用户的锁定时间。连续输错密码时锁定窗口会顺延；停止尝试并等待 `LockMinutes` 分钟后自动解锁。
- **账号名规范化**：锁定计数器使用的缓存键会先去除首尾空白并转为小写。这样在大小写不敏感的数据库排序规则下（例如 MySQL 的 `utf8mb4_0900_ai_ci`），`Admin`、`ADMIN`、`admin ` 等变体会落入同一个计数器，无法通过变换大小写绕过锁定。

## 接口限流

框架内置按客户端 IP 计算的固定窗口限流中间件，通过 `IStartupFilter` 自动接入管道，无需手动编写中间件注册代码。计数直接基于 `ICacheProvider`，启用 Redis 缓存时自动在多副本间共享额度。配置位于 `TenonAdmin:Security:RateLimit`（`AdminRateLimitOptions`）：

| 配置键 | 运行时配置键 | 默认值 | 说明 |
| --- | --- | --- | --- |
| `RateLimit:Enabled` | `sys.security.rateLimit.enabled` | `true` | 部署期硬开关；设为 `false` 时无论数据库如何配置都不限流 |
| `RateLimit:WindowSeconds` | `sys.security.rateLimit.windowSeconds` | `60` | 统计窗口长度（秒） |
| `RateLimit:PermitPerWindow` | `sys.security.rateLimit.permitPerWindow` | `300` | 全局接口单 IP 每窗口最大请求数 |
| `RateLimit:AuthPermitPerWindow` | `sys.security.rateLimit.authPermitPerWindow` | `20` | 认证接口（`/api/v1/auth/*`）单 IP 每窗口最大请求数 |

::: warning 反向代理后必须配置可信代理头
如果应用部署在 Nginx、网关或云负载均衡之后，直接读取到的将是代理服务器的 IP，所有用户会共用同一个限流额度。此时需要开启 `TenonAdmin:Api:ForwardedHeaders:Enabled = true`，并显式配置 `KnownProxies`（代理 IP）或 `KnownNetworks`（如容器网段 `172.16.0.0/12`）。出于安全要求，开启转发头但不声明任何可信来源时，服务会直接拒绝启动，防止客户端伪造 `X-Forwarded-For` 绕过限流。
:::

## 密码策略与初始口令

### 密码复杂度

密码强度校验由 `SecurityPolicyProvider.GetPasswordPolicyAsync()` 负责，优先读取配置中心中的运行时键，未配置时使用默认值：

| 运行时配置键 | 默认值 | 要求 |
| --- | --- | --- |
| `sys.security.password.minLength` | `8` | 最小密码长度 |
| `sys.security.password.requireUpper` | `true` | 必须包含大写字母 |
| `sys.security.password.requireLower` | `true` | 必须包含小写字母 |
| `sys.security.password.requireDigit` | `true` | 必须包含数字 |
| `sys.security.password.requireSpecial` | `false` | 必须包含特殊字符 |

不满足要求时抛出 `ErrorCode.PasswordTooWeak`，并在 `args` 中附带具体规则供前端展示。

### 密码定期过期

通过运行时键 `sys.security.password.expireDays`（默认 `0` 表示永不过期）控制密码有效天数。当配置大于 `0` 时，登录流程中的 `AuthService.CheckPasswordExpiryAsync` 会比较用户上次改密时间 `LastPasswordChangeTime` 与当前时间：

- **过期不阻断登录**：到期后会将用户的 `MustChangePassword` 置为 `true` 并随登录响应返回，由前端强制跳转至改密页面；自助改密成功后刷新时间并清除标记。
- **平滑兼容存量账号**：如果存量账号的 `LastPasswordChangeTime` 为空，系统会在首次登录时自动以当前时间回填，避免策略刚开启时大量老用户立刻被迫改密。

### 历史密码防复用

通过运行时键 `sys.security.password.historyCount`（默认 `0` 表示关闭）限制用户复用旧密码。设为 `N` 后，用户自助改密时不能与当前密码或最近 `N` 次使用过的历史密码相同，否则返回 `ErrorCode.PasswordReused`（`42025`）。`IPasswordHistoryService` 仅保存密码哈希并自动清理超出 `N` 条的旧记录。管理员新建账号和重置密码只会记录历史，不会拒绝管理员指定的初始口令。

### 初始口令与首次启动超管密码

- **新建与重置用户**：`TenonAdmin:Security:DefaultInitialPassword` 默认为 `null`。未指定时，系统每次都会生成密码学随机强口令，并在本次接口响应中返回一次供管理员转交用户。生产环境不建议为所有账号配置固定默认口令。
- **首启超级管理员密码**：配置了 `TenonAdmin:Seed:AdminPassword` 时使用配置值；未配置时自动生成强随机密码，并仅在首次建号那次启动的日志中打印一次。

## 邮件通道

`IEmailSender` 是面向业务模块预留的可替换发信通道，内置系统功能不会主动发送邮件。配置位于 `TenonAdmin:Email`（`AdminEmailOptions`），根据 `Host` 是否为空自动选择实现：

| `TenonAdmin:Email:Host` | 使用的实现 | 行为说明 |
| --- | --- | --- |
| 空（默认） | `LoggingEmailSender` | 把 To、Cc、Bcc、主题和附件清单写入日志，不记录正文，供开发期验证 |
| 非空 | `SmtpEmailSender` | 使用 `System.Net.Mail` 连接 SMTP 服务器（默认端口 `587`，启用 STARTTLS） |

### 发送一封邮件

企业内网常见的多主送、抄送、密送和附件，都走 `EmailMessage`：

```csharp
await emailSender.SendAsync(new EmailMessage
{
    To = ["a@corp.local", "b@corp.local"],
    Cc = ["leader@corp.local"],
    Bcc = ["audit@corp.local"],
    ReplyTo = "support@corp.local",
    Subject = "月度预防计划",
    HtmlBody = "<p>请查收附件。</p>",
    TextBody = "请查收附件。",   // 与 HtmlBody 同时给出时发 HTML + 纯文本双视图
    Attachments = [new EmailAttachment("月度报告.xlsx", bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")],
});
```

发送前，内核会对三个收件人列表做同一套整理：去掉首尾空白，丢弃空项，按忽略大小写去重，并且跨列表去重，同一地址只保留优先级最高的位置（To、Cc、Bcc 依次降低）。整理后没有主送人时抛出 `ArgumentException`，不会发出邮件。主题和附件名按 UTF-8 编码，中文可以直接用。

原来的 `SendAsync(to, subject, htmlBody)` 保持不变，现有调用方不用改。

### 配置项

| 键 | 默认值 | 说明 |
| --- | --- | --- |
| `Host` / `Port` | 空 / `587` | SMTP 服务器地址和端口 |
| `From` | 空 | 发件人地址 |
| `FromName` | 空 | 发件人显示名，例如 `预防计划管理系统`；为空时只显示邮箱地址 |
| `User` / `Password` | 空 | SMTP 账号和密码；`User` 为空或空白时不发起认证 |
| `SecurityMode` | `Auto` | `Auto` 沿用 `EnableSsl`；`None` 明文；`StartTls` 强制 STARTTLS；`SslOnConnect` 为 465 端口隐式 TLS，需安装 `TenonAdmin.Email.MailKit` |
| `EnableSsl` | `true` | 仅在 `SecurityMode` 为 `Auto` 时生效，旧配置文件不用改 |
| `TimeoutMs` | `15000` | 单次发信超时，超时抛出 `TimeoutException`；`0` 或负数表示不限时 |

### 内网匿名中继

内网 SMTP 网关按来源 IP 放行时，不需要账号。`User` 留空，内核就不会发 SMTP AUTH，也不会带空凭据去触发网关拒收：

```jsonc
{
  "TenonAdmin": {
    "Email": {
      "Host": "mail-relay.corp.local",
      "Port": 25,
      "SecurityMode": "None",
      "From": "noreply@corp.local",
      "FromName": "预防计划管理系统"
    }
  }
}
```

`SecurityMode` 为 `None` 又配了 `User` 时，账号密码会以明文走网络，只应在可信内网使用。

### 能力边界与 465 端口

内置实现基于 BCL，支持明文和 STARTTLS，不支持 465 端口的隐式 TLS 和 OAuth2。只开 465 端口的邮件服务器，需要安装可选包 `TenonAdmin.Email.MailKit`，并在 `AddTenonAdmin()` 之前启用：

```bash
dotnet add package TenonAdmin.Email.MailKit
```

```csharp
builder.Services.AddTenonAdminMailKit();   // 必须在 AddTenonAdmin() 之前
builder.Services.AddTenonAdmin(builder.Configuration);
```

配置仍然写在 `TenonAdmin:Email`，把 `SecurityMode` 设为 `SslOnConnect`：

```jsonc
{
  "TenonAdmin": {
    "Email": {
      "Host": "smtp.corp.local",
      "Port": 465,
      "SecurityMode": "SslOnConnect",
      "From": "noreply@corp.local",
      "User": "noreply@corp.local",
      "Password": "..."
    }
  }
}
```

MailKit 版发信器的收件人整理、发件人显示名、匿名中继、附件和超时行为与内置实现一致，`Host` 为空时同样只写日志。没装这个包却把 `SecurityMode` 设成 `SslOnConnect`，内置实现会在发信时抛出 `NotSupportedException`，提示安装方式。

OAuth2 和云厂商邮件 API 不在这个包里，需要自行实现 `IEmailSender`，并在 `AddTenonAdmin()` 之前注册替换。

升级前就写好、只实现了旧签名的自定义实现照常可用：用新入口发送时，内核按主送人逐个调用旧方法。邮件带有 Cc、Bcc、ReplyTo 或附件时，这类实现会抛出 `NotSupportedException`，补上 `SendAsync(EmailMessage, CancellationToken)` 即可支持。

## 操作日志脱敏

`OperationLogFilter` 默认记录所有非匿名写操作日志。为避免入参中的密码或凭据以明文落库，参数在持久化前会统一经过 `SensitiveDataMasker.Mask` 处理：

```csharp
var paramJson = SensitiveDataMasker.Mask(context.ActionArguments);
```

脱敏按字段名不区分大小写执行子串匹配：只要属性名包含 `password`、`pwd`、`secret`、`token`、`credential`（例如 `newPassword`、`access_token`），其值就会递归替换为 `***`（涵盖嵌套对象与数组）。如果入参包含 `IFormFile` 等无法序列化的类型，则会记为 `<unserializable>`，不会影响正常业务请求。

登录日志会记录原始输入的账号、客户端 IP、User-Agent 与错误码，方便排查暴力破解，但绝不记录密码。

## 敏感字段脱敏与按需审计揭敏

列表浏览通常不应默认暴露完整手机号和邮箱，同时业务员在客服或核对场景又需要按需查看明文并留下审计记录：

- **统一脱敏实现**：`TenonAdmin.Core` 提供无状态默认实现 `DefaultSensitiveFieldMasker`（实现 `ISensitiveFieldMasker` 并以 `TryAddSingleton` 注册，支持在 `AddTenonAdmin()` 之前前置替换），覆盖 `Phone`、`Email`、`IdCard`、`BankCard`、`Name` 与 `Generic` 六类规则并按 Unicode 码点安全切分。
- **分页与编辑保护**：用户分页接口 `GET /api/v1/sys/user/page` 默认只返回脱敏后的手机号与邮箱；用户详情与导出按 `GET:/api/v1/sys/user/{id}/sensitive` 权限门控返回。无揭敏权限的管理员编辑保存用户时，即使前端把脱敏串原样回送，服务端也会识别并保留数据库原明文不被覆盖。
- **受审计的按需揭敏**：独立揭敏端点 `GET /api/v1/sys/user/{id}/sensitive`（种子按钮 `Id = 167`）受机构数据范围过滤与 `[OperationLog("查看用户敏感信息")]` 审计留痕双重约束，Vue 与 React 前端均通过 `SensitiveText` 组件按权限触发揭敏与自动隐藏。

## 演示只读模式（Demo Mode）

对外搭建体验演示站时，可以开启只读模式，允许访客浏览与登录但禁止修改任何数据：

```jsonc
// appsettings.json，或设置环境变量 TenonAdmin__DemoMode=true
{
  "TenonAdmin": {
    "DemoMode": true
  }
}
```

开启后，框架会注册全局授权过滤器 `DemoModeFilter`：仅放行 `GET`、`HEAD`、`OPTIONS` 以及 `/api/v1/auth/*`（登录、登出、刷新令牌等认证端点），其余 `POST`、`PUT`、`PATCH`、`DELETE` 请求一律返回 HTTP 403 与错误码 `41002`（`DemoModeReadOnly`）。该限制在授权阶段按 HTTP 方法拦截，对超级管理员同样生效。
