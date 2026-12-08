# 替换内置服务

当框架默认的文件存储、登录校验、缓存或内置接口不符合业务需求时，不需要修改框架源码，直接在宿主项目中注册自己的实现即可。先确定需要调整的范围，再选择最轻量的方式，避免为了局部改动复制整套业务代码。

## 选哪种扩展方式

| 需求场景 | 扩展方式 | 典型例子 |
| --- | --- | --- |
| 替换整个能力的实现 | 在 `AddTenonAdmin()` 之前注册接口实现 | 替换 `IPasswordHasher`、`IFileStorage`、`ICacheProvider` |
| 只改内置流程里的某一步 | 继承内置服务，覆写对应的 `virtual` 方法 | 改写登录账密校验、调整验证码选型、追加上传校验 |
| 给框架追加一类新插件 | 用 `TryAddEnumerable` 向集合接口追加实现 | 新增 `IAdminJob` 定时任务、`IExternalAuthProvider` 外部登录 |
| 废弃整块内置接口并自己实现 | 配置 `Api:DisabledModules` 禁用内置控制器，再写同路由控制器 | 接管字典模块 `/api/v1/sys/dict` |

所有扩展注册都写在宿主项目的 `Program.cs` 中，扩展类放在业务项目的独立文件里即可。框架底层如何保证这些扩展点稳定可用，可参考[可替换性模型](/zh/backend/replaceability)。

## 注册顺序规则：`TryAdd*` 与 `Add*`

理解注册顺序只需要记住两条规则：

1. **内核全部使用 `TryAdd*` 注册默认服务**。`TryAddSingleton`、`TryAddScoped` 的含义是「容器里还没有这个接口的注册时才添加」。只要你在 `AddTenonAdmin()` **之前**注册了自己的实现，内核检测到接口已被注册，就会自动跳过内置实现。
2. **推荐统一写在 `AddTenonAdmin()` 之前**。写在前面时，无论单接口替换还是集合追加，行为都最直观，容器中也不会残留冗余的默认注册。

如果因为启动代码结构限制，必须写在 `AddTenonAdmin()` 之后，需要注意区别：

- 写在后面再调 `TryAdd*` 会因为已有内置注册而**静默跳过**，导致替换不生效。
- 写在后面直接调 `Add*` 虽然通常会让后注册的生效，但容器里会同时留着两份记录。更稳妥的做法是使用 `services.Replace(...)` 显式替换，并保持与原服务相同的生命周期（例如原服务是 `Scoped`，替换时也用 `Scoped`）。

```csharp
// 推荐做法：放在 AddTenonAdmin() 之前
builder.Services.AddSingleton<IPasswordHasher, Argon2PasswordHasher>();
builder.Services.AddTenonAdmin(builder.Configuration);

// 如果必须放在 AddTenonAdmin() 之后：用 Replace 显式覆盖
builder.Services.AddTenonAdmin(builder.Configuration);
builder.Services.Replace(ServiceDescriptor.Singleton<IPasswordHasher, Argon2PasswordHasher>());
```

## 方式一：替换整个接口实现

需要彻底更换底层技术选型时，直接实现对应接口并在 `AddTenonAdmin()` 之前注册。下面以替换密码哈希接口 `IPasswordHasher` 为例（算法主体为示意代码；线上切换哈希算法时需注意兼容旧用户的历史密文）：

```csharp
public sealed class Argon2PasswordHasher : IPasswordHasher
{
    public string Hash(string password) => /* 计算哈希 */;

    public bool Verify(string password, string hashedPassword) => /* 校验哈希 */;
}

// Program.cs
builder.Services.AddSingleton<IPasswordHasher, Argon2PasswordHasher>();
builder.Services.AddTenonAdmin(builder.Configuration);
```

下面列出最常用的整接口替换点：

| 接口 | 默认实现 | 常见替换用途 |
| --- | --- | --- |
| `IPasswordHasher` | `Pbkdf2PasswordHasher` | 改用 Argon2 或 BCrypt |
| `ICacheProvider` | `MemoryCacheProvider` | 切换为 Redis（使用 `TenonAdmin.Caching.Redis` 包即为同一机制） |
| `IFileStorage` | `LocalFileStorage` | 对接阿里云 OSS、AWS S3、MinIO 等对象存储（S3 兼容协议可直接使用 `TenonAdmin.Storage.S3` 包，详见[对象存储（S3 / OSS / MinIO）](/zh/guide/object-storage)） |
| `ISmsSender` | `LoggingSmsSender` | 对接真实短信平台发送验证码（阿里云与腾讯云可直接使用纯 BCL 扩展包 `TenonAdmin.Sms`，详见[安全防护](/zh/backend/security-hardening)） |
| `IEmailSender` | `LoggingEmailSender` / `SmtpEmailSender` | 对接自定义邮件发送网关（465 隐式 TLS 可直接使用 `TenonAdmin.Email.MailKit` 包，同一机制） |
| `ISensitiveFieldMasker` | `DefaultSensitiveFieldMasker` | 定制手机号、邮箱、证件号等敏感字段的脱敏格式 |
| `IAuthService` | `AuthService` | 整体接管登录与令牌签发流程 |
| `IDataScopeProvider` | `DataScopeProvider` | 定制多组织数据范围计算规则 |
| `IIdGenerator` | `SnowflakeIdGenerator` | 定制符合 `long` 主键约定的编号生成策略 |

完整的内置接口列表可在 `backend/src/TenonAdmin.Services/ServicesSetup.cs` 和 `backend/src/TenonAdmin.SqlSugar/SqlSugarSetup.cs` 中查看，凡是通过 `TryAdd*` 注册的接口都可以按同样方式替换。

## 方式二：继承内置服务，覆写单个 `virtual` 方法

整体实现一个业务服务往往要重写大量现成逻辑。框架把关键服务的执行过程拆成了若干 `protected virtual` 步骤，继承内置实现后只覆写需要改的那一步，其余步骤继续沿用基类。

下面以 `CaptchaService` 为例，只改写「选择验证码生成器」这一步，保留原有的签发、缓存与一次性校验逻辑：

```csharp
public sealed class CustomCaptchaService(
    IEnumerable<ICaptchaProvider> providers,
    ICacheProvider cache,
    IConfigService config,
    AdminSecurityOptions security)
    : CaptchaService(providers, cache, config, security)
{
    protected override async Task<ICaptchaProvider> ResolveProviderAsync()
    {
        // 示例：始终优先使用算术验证码，找不到再回退基类默认逻辑
        return providers.FirstOrDefault(p => p.Type == "math")
            ?? await base.ResolveProviderAsync();
    }
}

// Program.cs：在 AddTenonAdmin() 之前注册，生命周期与基类保持一致（Scoped）
builder.Services.AddScoped<ICaptchaService, CustomCaptchaService>();
builder.Services.AddTenonAdmin(builder.Configuration);
```

除验证码外，多个高频服务也都提供了细粒度的 `protected virtual` 扩展步骤：

- `AuthService`：覆写 `ValidateUserAsync` 可接入 LDAP 或企业统一认证；覆写 `BuildLoginOutput` 可扩展登录返回字段；覆写 `CheckSmsSecondFactorAsync` 可调整二次验证触发条件（短信二次验证机制见[安全防护](/zh/backend/security-hardening)）。
- `FileService`：覆写 `ValidateUploadAsync` 可增加自定义文件类型或病毒扫描校验；覆写 `PersistAsync` 可调整文件落盘与记账方式。
- `DashboardService`：覆写 `RoleCountAsync`、`UserCountAsync` 或 `TrendAsync` 可替换首页统计卡片口径。

::: tip 构造函数较长时的写法
像 `AuthService` 这类依赖较多的服务，不需要手抄构造函数参数。在 IDE 中继承基类后，直接用快捷键生成透传构造函数即可。建议保留基类的所有可选参数转发，避免升级或扩展时意外跳过 MFA、外部登录等已有安全逻辑。
:::

覆写方法时，需要明确这一步是「在基类基础上追加」还是「完全取代」：前者调用 `base.Xxx()` 后再加工结果，后者直接返回自己的实现。每次升级 TenonAdmin 包版本后，请对照基类方法签名并回归测试登录、鉴权等关键链路。

## 方式三：向集合接口追加新实现

部分扩展点允许同时存在多个实现，框架会在运行时把所有注册项收集起来统一调度。这类扩展使用 `TryAddEnumerable` 注册，按实现类型自动去重，写在 `AddTenonAdmin()` 之前或之后都可以。

常见集合扩展点包括：

- **定时任务处理器 `IAdminJob`**（生命周期 `Scoped`）：新增业务定时任务后，即可在任务管理界面配置并调度，详见[定时任务](/zh/guide/scheduled-jobs)。
- **外部登录提供方 `IExternalAuthProvider`**（生命周期 `Singleton`）：接入企业自建 SSO 或第三方 OAuth2 平台，详见[外部登录](/zh/backend/external-login)。
- **验证码生成器 `ICaptchaProvider`**（生命周期 `Singleton`）：新增滑块或自定义图形验证码类型。

以注册一个业务定时任务为例：

```csharp
using Microsoft.Extensions.DependencyInjection.Extensions;

public sealed class OrderArchiveJob(IRepository<BizOrder> orders) : IAdminJob
{
    public string Name => "Biz.OrderArchive";

    public async Task ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken)
    {
        // 执行归档逻辑，并将 cancellationToken 透传给异步调用
    }
}

// Program.cs
builder.Services.TryAddEnumerable(ServiceDescriptor.Scoped<IAdminJob, OrderArchiveJob>());
builder.Services.AddTenonAdmin(builder.Configuration);
```

## 方式四：禁用内置控制器并接管路由

如果某个内置模块的接口设计完全不符合业务需要，可以关闭它的内置控制器，再在自己的程序集中提供同路由的新控制器。

在 `AddTenonAdmin` 选项中配置 `Api.DisabledModules`（也可以写在 `appsettings.json` 的 `TenonAdmin:Api:DisabledModules` 中），并确保业务程序集已加入 `ApplicationAssemblies`：

```csharp
builder.Services.AddTenonAdmin(builder.Configuration, options =>
{
    options.ApplicationAssemblies.Add(typeof(Program).Assembly);
    options.Api.DisabledModules = ["Dict"];
});
```

禁用后，框架不再注册原字典控制器的路由（单独禁用而不接管时，访问原接口会返回 404）。此时你可以用相同路由接管：

```csharp
[ApiController]
[Route("api/v1/sys/dict")]
public class CustomDictController : ControllerBase
{
    // 按业务需要重新实现字典接口
}
```

只有标注了 `[Module("模块名")]` 的内置控制器支持关闭，当前可选值包括：`Dict`、`Upload`、`Notice`、`Log`、`Config`、`Dashboard`、`Job`、`Monitor`、`Cache`、`Security`、`ExternalAuth`。注意两点：

- 配置里填的是**模块名**而不是路由路径。例如关闭文件上传接口 `/api/v1/sys/file` 需要填 `"Upload"`。
- 认证、用户、机构、角色、菜单和门户等核心控制器不支持禁用。
- `Api:DisabledModules` 是应用启动时的路由开关，和系统界面「门户模块管理」里的菜单应用分组没有关系。

## 替换后的验证步骤

1. **服务替换与覆写**：从真实业务入口调用一次接口，确认新逻辑已执行，同时检查权限校验、错误码和日志记录是否保持正常。
2. **控制器接管**：在开发环境打开 `/openapi/v1.json`，确认原控制器端点已消失、自定义控制器端点已生效。
3. **新增业务表与初始种子**：如果是扩展完整的业务模块（包含实体建表、CRUD、权限和业务种子数据），请参考[添加业务模块](/zh/guide/business-module)。
