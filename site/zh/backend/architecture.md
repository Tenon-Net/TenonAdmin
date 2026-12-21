# 架构分层与项目结构

大多数业务项目只需安装 `TenonAdmin` 元包，再调用 `AddTenonAdmin()` 和 `MapTenonAdmin()` 就能跑起完整后台。只有在单独复用数据层、按需接入可选扩展包，或阅读内核源码时，才需要关心各个包的依赖方向与目录布局。

## 包分层与依赖方向

TenonAdmin 由 5 个核心包和 14 个可选扩展包组成。核心包采用严格的单向依赖，底层不反向引用上层：

```text
TenonAdmin.Core        纯契约层：接口、Options、Result<T>、ErrorCode、AdminException
   ↑                   不依赖 SqlSugar 或 ASP.NET Core
TenonAdmin.SqlSugar    数据访问层：SqlSugarScope 单例、IRepository<>、实体基类、建表与种子运行器
   ↑
TenonAdmin.Services    领域服务层：Sys* 系统实体、业务服务实现、RBAC、数据范围与事件总线
   ↑
TenonAdmin.AspNetCore  宿主集成层：AddTenonAdmin / MapTenonAdmin、JWT、授权过滤器、内置控制器
   ↑
TenonAdmin             元包：只引用 AspNetCore，安装这一个即可传递引入整条核心栈
```

可选扩展包不会由元包自动引入，按依赖层级分为两类：

- **轻量扩展包（仅依赖 `TenonAdmin.Core`）**：`TenonAdmin.Caching.Redis`、`TenonAdmin.Storage.S3`、`TenonAdmin.Excel`、`TenonAdmin.Email.MailKit`、`TenonAdmin.Sms`、`TenonAdmin.Alerting.Webhook`、`TenonAdmin.Observability.OpenTelemetry`，以及五个第三方登录包（`TenonAdmin.Auth.WeCom`、`TenonAdmin.Auth.DingTalk`、`TenonAdmin.Auth.GitHub`、`TenonAdmin.Auth.WeChat`、`TenonAdmin.Auth.Feishu`）。它们不引入完整宿主栈，其中 `TenonAdmin.Storage.S3`、`TenonAdmin.Sms`、`TenonAdmin.Alerting.Webhook` 与五个登录包均仅依赖 `Microsoft.*`，通过标准 `HttpClient` 对接外部接口。
- **宿主级功能包（依赖 `TenonAdmin.AspNetCore`）**：`TenonAdmin.Workflow`（审批工作流）与 `TenonAdmin.Integration`（系统集成与开放接口）。两者都会注册自己的业务控制器并复用宿主管线，需要完成服务注册并在配置回调中显式启用。

各包职责与运行时依赖汇总如下：

| 包 | 职责定位 | 依赖的内核包 | 第三方运行时依赖 |
| --- | --- | --- | --- |
| `TenonAdmin.Core` | 接口契约、配置选项、`Result<T>`、`ErrorCode`、`AdminException`、`IIdGenerator` | 无 | 仅 `Microsoft.*` |
| `TenonAdmin.SqlSugar` | `SqlSugarScope` 单例、`IRepository<>`、`BaseEntity`、`DataEntity`、CodeFirst 建表与幂等种子 | `Core` | `SqlSugarCore` |
| `TenonAdmin.Services` | `Sys*` 系统实体、业务服务、RBAC 权限、数据范围与[事件总线](/zh/backend/event-bus) | `SqlSugar`、`Core` | `SqlSugarCore` |
| `TenonAdmin.AspNetCore` | 一键装配入口、JWT 认证、授权与响应过滤器、内置控制器 | `Services`、`SqlSugar`、`Core` | `Microsoft.AspNetCore.*` |
| `TenonAdmin`（元包） | 聚合入口，引入完整核心栈 | `AspNetCore` | 无 |
| `TenonAdmin.Caching.Redis`（可选） | 基于 `StackExchange.Redis` 的分布式 `ICacheProvider` | 仅 `Core` | `StackExchange.Redis` |
| `TenonAdmin.Storage.S3`（可选） | 基于 `HttpClient` + AWS SigV4 的 S3 兼容 `IFileStorage` 与预签名能力 | 仅 `Core` | 仅 `Microsoft.*` |
| `TenonAdmin.Excel`（可选） | Excel 读写与带下拉选项的模板生成 | 仅 `Core` | `MiniExcel`、`DocumentFormat.OpenXml` |
| `TenonAdmin.Email.MailKit`（可选） | 基于 MailKit 的 `IEmailSender`，支持 465 隐式 TLS | 仅 `Core` | `MailKit`（传递 `MimeKit`、`BouncyCastle.Cryptography`） |
| `TenonAdmin.Sms`（可选） | 基于纯 BCL V3 HTTP 签名的阿里云与腾讯云 `ISmsSender` | 仅 `Core` | 仅 `Microsoft.*` |
| `TenonAdmin.Auth.WeCom`（可选） | 企业微信扫码与网页登录 | 仅 `Core` | 仅 `Microsoft.*` |
| `TenonAdmin.Auth.DingTalk`（可选） | 钉钉扫码与网页登录 | 仅 `Core` | 仅 `Microsoft.*` |
| `TenonAdmin.Auth.GitHub`（可选） | GitHub OAuth App 登录 | 仅 `Core` | 仅 `Microsoft.*` |
| `TenonAdmin.Auth.WeChat`（可选） | 微信开放平台网站应用登录 | 仅 `Core` | 仅 `Microsoft.*` |
| `TenonAdmin.Auth.Feishu`（可选） | 飞书与 Lark 开放平台 OAuth2 登录 | 仅 `Core` | 仅 `Microsoft.*` |
| `TenonAdmin.Alerting.Webhook`（可选） | 企业微信、钉钉与飞书自定义群机器人 `IAlertSink` 告警 | 仅 `Core` | 仅 `Microsoft.*` |
| `TenonAdmin.Observability.OpenTelemetry`（可选） | OpenTelemetry 分布式追踪、指标与 OTLP / Console 导出 | 仅 `Core` | `OpenTelemetry.*` |
| `TenonAdmin.Workflow`（可选） | 审批流程定义、执行引擎、待办与设计器接口 | `AspNetCore` | `Microsoft.AspNetCore.*` |
| `TenonAdmin.Integration`（可选） | 应用凭据、开放接口、外部调用与可靠投递 | `AspNetCore` | `Microsoft.AspNetCore.*` |

::: tip 为什么系统实体放在 `TenonAdmin.Services`？
数据层 `TenonAdmin.SqlSugar` 只负责通用的仓储、实体基类和数据库初始化；具体的 `Sys*` 业务实体需要依赖领域约定，放在 `TenonAdmin.Services` 可以保持数据层的独立性和清晰的单向依赖。
:::

::: warning 核心包依赖约束
核心包的第三方运行时依赖严格限制为 `SqlSugarCore` 与 `Microsoft.*`。文件日志（`FileLoggerProvider`）和雪花算法发号器（`SnowflakeIdGenerator`）均由内核直接提供轻量实现，避免为消费方引入额外的第三方依赖冲突。
:::

### 按使用场景选包

- **开发完整管理后台**：安装 `TenonAdmin` 元包即可。
- **仅复用数据访问能力**：安装 `TenonAdmin.SqlSugar` 并调用 `AddTenonAdminSqlSugar()`，不会引入 JWT、MVC 控制器等 Web 组件。
- **接入 Redis 缓存、S3 对象存储、Excel 导入导出、短信、外部登录或可观测性与告警**：保留 `TenonAdmin` 元包，再安装对应扩展包，并在 `AddTenonAdmin()` **之前**调用对应的注册方法（例如 `AddTenonAdminRedisCache`、`AddTenonAdminS3Storage`、`AddTenonAdminExcel`、`AddTenonAdminSms`、`AddTenonAdminWebhookAlerting`、`AddTenonAdminOpenTelemetry`）。具体接入方式见[对象存储（S3 / OSS / MinIO）](/zh/guide/object-storage)、[给自己的实体接导入导出](/zh/guide/import-export)、[安全防护与多因素认证](/zh/backend/security-hardening)、[外部登录（SSO）](/zh/backend/external-login)与[健康检查与运维监控](/zh/backend/ops)。
- **启用工作流或系统集成**：分别安装 `TenonAdmin.Workflow` 或 `TenonAdmin.Integration`，在 `AddTenonAdmin()` 之前注册对应服务，并在配置回调中调用 `UseWorkflow()` 或 `UseIntegration()`。详情见[系统集成](/zh/guide/integration)。

## 解决方案目录结构

`backend/TenonAdmin.slnx` 将后端工程划分为三个目录：

| 目录 | 包含项目 | 说明 |
| --- | --- | --- |
| `samples/` | `MinimalHost` | 零配置示例宿主，用于本地快速启动与手工验证 |
| `src/` | 全部核心包与可选扩展包 | 正式发布到 NuGet 的类库源码 |
| `tests/` | `TenonAdmin.TestHost`、`TenonAdmin.Tests` | `TestHost` 模拟真实业务宿主，`Tests` 为 xUnit 自动化测试套件 |

如果是初次阅读仓库代码，可以按目标快速定位：

| 目标 | 建议先看 | 说明 |
| --- | --- | --- |
| 本地跑起完整后端 API | `backend/samples/MinimalHost/Program.cs` | 查看最小注册与路由映射代码 |
| 了解业务实体与控制器接入方式 | `backend/tests/TenonAdmin.TestHost` | 演示如何通过 `ApplicationAssemblies` 接入业务模块 |
| 查看或修改某一层的内置实现 | `backend/src/` 对应包目录 | 按包分层定位契约、数据、领域或 Web 代码 |
| 运行自动化回归测试 | `backend/tests/TenonAdmin.Tests` | 覆盖鉴权、数据范围、可替换性与多库测试 |

仓库根目录下的构建配置文件统一管理全局设置：

- `backend/Directory.Packages.props`：开启集中式包版本管理（`ManagePackageVersionsCentrally=true`），各项目的 `.csproj` 只需声明包名，版本号统一在此维护。
- `backend/Directory.Build.props`：统一设定 `.NET 10` 目标框架、可空引用类型、XML 文档注释生成及 SourceLink 符号包配置，方便消费方调试时直接步进查看内核源码；同时默认将 `IsPackable` 设为 `false`，仅 `src/` 下的正式包显式开启打包。

准备参与源码修改或运行完整多数据库测试矩阵时，请查阅[贡献指南](/zh/community/contributing)。

## 启动装配顺序

内核每一层都提供一个对应的 `*Setup.cs` 静态扩展入口：

- `SqlSugarSetup.AddTenonAdminSqlSugar()`（`backend/src/TenonAdmin.SqlSugar/SqlSugarSetup.cs`）
- `ServicesSetup.AddTenonAdminServices()`（`backend/src/TenonAdmin.Services/ServicesSetup.cs`）
- `TenonAdminSetup.AddTenonAdmin()`（`backend/src/TenonAdmin.AspNetCore/TenonAdminSetup.cs`）

普通业务项目只需在 `Program.cs` 中调用顶层的 `AddTenonAdmin()` 与 `MapTenonAdmin()`，无需分别调用下层方法：

```csharp
// backend/samples/MinimalHost/Program.cs
var builder = WebApplication.CreateBuilder(args);

// 可选：启用 Redis 缓存时必须放在 AddTenonAdmin() 之前；
// 若配置中的 Cache:Provider 不是 Redis，此调用不会产生额外开销。
builder.Services.AddTenonAdminRedisCache(builder.Configuration);

builder.Services.AddTenonAdmin(builder.Configuration);

var app = builder.Build();
app.MapTenonAdmin();
app.Run();
```

### `AddTenonAdmin` 内部的装配步骤

调用 `AddTenonAdmin` 后，框架会按固定顺序完成服务装配：

1. **绑定配置与注册选项**：从 `appsettings.json` 读取 `TenonAdmin` 配置节并执行可选的代码配置回调，随后将 `TenonAdminOptions` 及其各子配置对象注册为单例。未做任何配置时全部使用默认值，因此可以零配置直接启动。
2. **分配雪花节点编号与配置文件日志**：如果未显式指定 `TenonAdmin:Id:WorkerId`，框架会自动通过本机文件锁与数据库租约表 `sys_worker_lease` 分配唯一节点号，避免多实例生成重复主键（详细算法见[数据层与审计](./data-layer.md)）。若开启了内置文件日志，框架还会校验日志路径不能落入 `wwwroot` 等静态资源目录，防止日志文件被匿名访问。
3. **注册 HTTP 上下文实现**：预先通过 `TryAddSingleton` 注册基于 `HttpContext` 的 `HttpContextCurrentUser` 与 `HttpContextDataScopeContext`，替代数据层基于 `AsyncLocal` 的默认实现，确保请求生命周期内当前用户与数据范围准确传递。
4. **装配数据层与领域服务**：合并内置 `Services` 程序集与业务方登记的 `ApplicationAssemblies`，调用 `AddTenonAdminSqlSugar` 完成主库、副库及实体建表准备；若启用了实时通知（`TenonAdmin:Realtime:Enabled`），在此注册 SignalR 与实时推送实现；最后调用 `AddTenonAdminServices` 注册全部内置领域服务。
5. **装配 ASP.NET Core 宿主能力**：依次完成 JWT 签名密钥解析、认证授权配置、内置 OIDC 外部登录注册、MVC 控制器与全局过滤器挂载、CORS 策略、反向代理转发头校验、IP 固定窗口限流、OpenAPI 文档生成与健康检查探针注册。

### `MapTenonAdmin` 映射的端点

`app.MapTenonAdmin()` 会一次性映射以下端点：

- **业务与系统控制器**：通过 `MapControllers().RequireAuthorization()` 映射，所有接口默认要求登录认证，仅显式标记 `[AllowAnonymous]` 的接口允许匿名访问。
- **实时通知 Hub**：当 `TenonAdmin:Realtime:Enabled` 为 `true` 时，自动映射 SignalR Hub（默认路径为配置的 `HubPath`）。
- **OpenAPI 文档**：仅在开发环境匿名暴露 `/openapi/v1.json`，方便前端生成类型定义，生产环境默认关闭。
- **健康检查探针**：匿名暴露 `/health`（仅检查进程存活）与 `/health/ready`（检查数据库和缓存就绪状态），可直接用于容器编排探针。

## 接入自己的业务程序集

在业务项目中新增的实体和控制器，通过 `options.ApplicationAssemblies` 注册到内核中。该属性属于代码侧配置，不从 JSON 文件绑定：

```csharp
builder.Services.AddTenonAdmin(builder.Configuration, options =>
{
    options.ApplicationAssemblies.Add(typeof(MyBusinessModule).Assembly);
});
```

登记后，框架会自动完成两件事：

- **自动参与建表**：业务程序集中的实体会与内置实体一起交给 `DatabaseInitializer`，在启用 CodeFirst 时自动建表。
- **进入同一条 MVC 管道**：业务程序集通过 `AddApplicationPart` 挂载到 MVC 中，控制器自动享有内置的认证授权、统一响应包装、异常处理与操作日志能力。

完整的新建模块示例见[搭建业务模块](/zh/guide/business-module)。

## `appsettings.json` 核心配置总览

所有部署期配置都归口在 `appsettings.json` 的 `TenonAdmin` 节下，对应 `TenonAdminOptions` 类（`backend/src/TenonAdmin.Core/Options/TenonAdminOptions.cs`）。下面是一个常见配置的完整结构示意：

```jsonc
{
  "TenonAdmin": {
    "Database": {
      "DbType": "Sqlite",
      "ConnectionString": "Data Source=./data/admin.db",
      "EnableCodeFirst": true
    },
    "Cache": {
      "Provider": "Memory",
      "KeyPrefix": "tenon:",
      "PermissionMinutes": 20
    },
    "Seed": {
      "AdminAccount": "superAdmin",
      "AdminPassword": ""
    },
    "Jwt": {
      "SecretKey": "replace-with-a-secret-key-at-least-32-bytes",
      "Issuer": "TenonAdmin",
      "ExpireMinutes": 120,
      "RefreshExpireMinutes": 10080
    },
    "Security": {
      "Session": {
        "Mode": "Multi",
        "MaxConcurrent": 0,
        "CookieMode": false
      },
      "LoginLock": {
        "MaxFailCount": 5,
        "LockMinutes": 10
      },
      "Captcha": {
        "Enabled": false,
        "Type": "char"
      },
      "RateLimit": {
        "Enabled": true,
        "WindowSeconds": 60,
        "PermitPerWindow": 300,
        "AuthPermitPerWindow": 20
      }
    },
    "Upload": {
      "RootPath": "uploads"
    },
    "Api": {
      "DisabledModules": []
    },
    "DemoMode": false,
    "Id": {
      "WorkerId": null
    },
    "Logging": {
      "File": {
        "Enabled": false,
        "Path": "logs"
      }
    }
  }
}
```

各顶层配置节的用途与默认值说明如下：

| 配置节 | 对应选项类 | 说明与默认值 |
| --- | --- | --- |
| `Database` | `AdminDatabaseOptions` | 主库类型与连接串，默认使用本地 SQLite 并开启 CodeFirst |
| `AdditionalDatabases` | `List<AdminDatabaseConnectionOptions>` | 副库多连接列表，默认空；用法见[配置多数据库](/zh/guide/multi-database) |
| `Cache` | `AdminCacheOptions` | 缓存提供者与键前缀，默认 `Memory` 内存缓存、前缀 `tenon:` |
| `Seed` | `AdminSeedOptions` | 首次启动初始化的超级管理员账号与密码；密码留空时自动生成并在日志打印一次 |
| `Jwt` | `AdminJwtOptions` | JWT 签名密钥、签发者与令牌有效期；生产环境必须配置 `SecretKey` |
| `Security` | `AdminSecurityOptions` | 会话模式、登录锁定、验证码、限流、短信验证、TOTP 与数据保护密钥 |
| `Upload` | `AdminUploadOptions` | 文件上传目录（按 `ContentRootPath` 解析）、大小上限与后缀白名单 |
| `Excel` | `AdminExcelOptions` | 导入导出的最大行数与文件大小限制 |
| `Email` | `AdminEmailOptions` | SMTP 邮件服务器配置；未填 `Host` 时仅输出开发日志 |
| `ExternalAuth` | `AdminExternalAuthOptions` | 回调基址、前端结果页路径与内置 OIDC 列表 |
| `Api` | `AdminApiOptions` | 禁用的内置模块列表、CORS 跨域策略与反向代理转发头配置 |
| `Realtime` | `AdminRealtimeOptions` | SignalR 实时推送开关与 Hub 路径，默认关闭 |
| `Jobs` | `AdminJobsOptions` | 定时任务调度开关、节点心跳租约与出站校验规则 |
| `DemoMode` | `bool` | 演示只读模式开关，默认 `false`；开启后拦截非认证写请求 |
| `Id` | `AdminIdOptions` | 雪花算法节点号（默认 `null` 自动分配，手动范围 `0` 至 `63`）、锁目录与可选纪元 `Epoch`（默认 `2020-02-20T02:20:02Z`） |
| `Logging` | `AdminLoggingOptions` | 内置文件日志开关、目录与保留天数，默认关闭 |

想了解一次 HTTP 请求如何经过认证、权限、数据范围和响应包装，继续阅读[请求处理流程](/zh/backend/request-pipeline)；需要上线配置清单时，请查阅[部署指南](/zh/guide/deployment/)。
