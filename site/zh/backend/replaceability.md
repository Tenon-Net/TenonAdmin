# 可替换性设计原理

TenonAdmin 作为 NuGet 包分发，目标是不修改框架源码就能完成深度定制。无论是更换密码哈希算法、接入真实短信渠道、调整登录流程里的某一步，还是用自定义控制器接管内置路由，都可以直接在业务项目中完成。具体操作与完整代码示例见[替换内置服务](/zh/guide/replace-service)，下面介绍框架底层如何实现并保障这些扩展能力。

## 四种扩展机制一览

根据改动粒度的不同，框架提供四种互补的扩展方式：

| 扩展目标 | 底层机制 | 典型场景 |
| --- | --- | --- |
| 替换整个服务接口 | `TryAdd*` 前置注册优先 | 更换密码算法、Redis 缓存、短信或邮件发送器、文件存储 |
| 微调服务流程中的某一步 | 模板方法 + `virtual` 步骤 | 自定义登录返回字段、调整登录前后的额外业务校验 |
| 替换或下线内置接口路由 | 模块禁用约定 + `ApplicationAssemblies` | 禁用内置字典模块，由自定义控制器接管原路由 |
| 新增业务实体、接口与扩展项 | `ApplicationAssemblies` + `TryAddEnumerable` | 新增业务模块、自定义验证码生成器、接入自有 SSO 平台 |

## 机制一：`TryAdd` 前置注册优先

框架内部注册所有可替换服务时，统一使用 `TryAddSingleton`、`TryAddScoped` 等 `TryAdd*` 方法，而不是 `Add*`。

`TryAdd*` 的语义是「如果依赖注入容器中已经存在该接口的注册，就跳过本次注册」。因此，消费方只要在调用 `AddTenonAdmin()` **之前**注册自己的实现，容器就会保留消费方的实现，跳过框架内置的默认实现。

领域层与数据层的注册均遵循这一规则：

```csharp
// backend/src/TenonAdmin.Services/ServicesSetup.cs
services.TryAddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
services.TryAddScoped<IAuthService, AuthService>();
services.TryAddScoped<IPermissionProvider, RbacPermissionProvider>();
services.TryAddScoped<IDataScopeProvider, DataScopeProvider>();
services.TryAddScoped<IUserService, UserService>();

// backend/src/TenonAdmin.SqlSugar/SqlSugarSetup.cs
services.TryAdd(ServiceDescriptor.Scoped(typeof(IRepository<>), typeof(SqlSugarRepository<>)));
```

可选扩展包 `TenonAdmin.Caching.Redis`、`TenonAdmin.Storage.S3`、`TenonAdmin.Excel`、`TenonAdmin.Email.MailKit` 和 `TenonAdmin.Sms` 也是利用这一机制工作：在 `AddTenonAdmin()` 之前注册 Redis 缓存、S3 对象存储、Excel 读写、MailKit 发信或阿里云/腾讯云短信发送实现，框架初始化时就会自动跳过默认的内存缓存、本地磁盘存储、占位实现或日志通道。

::: warning 注册顺序决定了替换是否生效
消费方的自定义服务必须注册在 `AddTenonAdmin()` **之前**。如果写在后面，内置服务已经先完成注册，后续调用 `TryAdd*` 不会生效，而且启动阶段不会抛出异常。接入后建议从容器解析一次目标接口或运行一条业务路径进行确认。
:::

### 单实现替换与多实现追加的区别

并不是所有接口都是「一对一替换」。对于允许多个实现并存的扩展点，框架采用 `TryAddEnumerable`（按实现类型去重）或集合注入方式，语义是「并入集合」而不是覆盖内置实现：

- **验证码生成器（`ICaptchaProvider`）**：前置注册自定义验证码实现后，会与内置的 `char`、`path`、`math` 三种生成器一起注册，最终启用哪一种由配置 `TenonAdmin:Security:Captcha:Type` 决定。
- **种子数据（`ISeedData`）**：业务程序集中的种子数据会与内置种子按顺序一起执行，不会互相覆盖。
- **外部登录提供者（`IExternalAuthProvider`）**：各个厂商扩展包或自定义登录实现会按唯一的 `Code` 共同注册进容器，并存运行。
- **外部告警出口（`IAlertSink`）**：`TenonAdmin.Alerting.Webhook` 与自定义的飞书、邮件或工单告警实现可同时并存，定时任务 Panic 与集成投递告警会自动分发到全部已注册出口。

### 主键发号器（`IIdGenerator`）的特殊说明

`IIdGenerator` 同样支持前置注册替换（例如改用 GUID v7 或自定义发号服务）。如果保留默认的雪花算法实现，内核在启动时会先获取 `WorkerIdAssignment` 节点租约，再通过 `SnowflakeIdGenerator.ForAssignment(...)` 绑定发号器；当租约失效或释放时，发号器会拒绝继续生成 ID，防止多副本场景下产生重复主键。

## 机制二：拆分为 `virtual` 的模板方法

对于包含多步逻辑的核心服务（如登录认证、用户管理），框架把长方法拆分为职责单一的 `virtual` 保护方法或公有方法。业务项目需要调整局部行为时，无需复制整个服务类，只需继承内置实现并覆写对应的步骤方法，再通过前置注册替换该服务即可。

例如继承 `AuthService` 后，可以只覆写 `BuildLoginOutput` 来补充自定义登录返回字段，其余的账号锁定、验证码校验、令牌签发和会话管理仍由基类完成。

::: tip 继承内置服务时的构造参数
继承内置服务类时，请直接以当前版本的构造函数签名为准，将基类所需的全部依赖参数完整转发。部分服务为了保持版本兼容性会为新增能力提供尾随可选参数，如果子类遗漏传递这些参数，虽然能够通过编译，但对应的可选功能（例如 TOTP 校验）将不会生效。
:::

## 机制三：业务程序集挂载与模块禁用

通过 `options.ApplicationAssemblies` 注册业务程序集后，框架会自动把其中的实体纳入 CodeFirst 建表范围，并把其中的控制器通过 `AddApplicationPart` 挂载到同一条 MVC 管道中（详细过程见[架构分层与项目结构](/zh/backend/architecture#接入自己的业务程序集)）。

如果需要彻底接管某个内置模块的接口路由，框架还提供了启动期模块禁用机制 `options.Api.DisabledModules`。内部由 `DisabledModuleConvention` 在 MVC 应用模型构建阶段移除带有对应 `[Module("...")]` 标记的内置控制器，从而腾出原路由供自定义控制器接管：

```csharp
builder.Services.AddTenonAdmin(builder.Configuration, options =>
{
    options.ApplicationAssemblies.Add(typeof(MyModule).Assembly);
    options.Api.DisabledModules = ["Dict"]; // 先禁用内置字典模块，再由自定义控制器接管相同路由
});
```

如果不先禁用内置模块就直接声明相同路由，应用启动阶段不会报错，但在请求实际命中该路由时会抛出 `AmbiguousMatchException` 路由冲突异常。

## 自动化契约测试保障

为了确保框架后续迭代不会破坏这些扩展点，`backend/tests/TenonAdmin.Tests/ReplaceabilityTests.cs` 维护了 **17 项核心可替换性契约测试**，覆盖了消费方最常用的全部替换场景：

| 测试分类 | 用例数 | 验证内容 |
| --- | --- | --- |
| 基础服务与消息渠道替换 | 4 | 替换 `IPasswordHasher`、`ISmsSender`、`IEmailSender`、`IRealtimePublisher` 后，容器解析到消费方实现 |
| 核心服务与定时任务前置 `TryAdd` | 3 | 验证 `IPasswordHasher`、`IAuthService`、`IFileService` 以及 `IJobService`、`IJobHandlerResolver`、`JobSchedulerService` 在前置注册时均优先于内置实现，且业务 `IAdminJob` 可被自动发现和列出 |
| Excel 导入导出接口替换 | 5 | 分别替换 `IExcelReader`、`IExcelWriter`、`IExcelTemplateBuilder`、`IImportRunner`、`IDictTextResolver` |
| 模板方法覆写与多实现扩展 | 2 | 覆写 `AuthService` 单个 `virtual` 步骤生效；自定义 `IExternalAuthProvider` 以追加方式并入登录提供者集合 |
| 模块禁用、路由接管与种子幂等 | 3 | 禁用内置模块后原接口返回 404；禁用后消费方控制器可接管同一路由；业务种子首启写入、二次启动幂等不重复 |

此外，宿主级可选包 `TenonAdmin.Workflow` 和 `TenonAdmin.Integration` 也各自维护了独立的可替换性契约测试，确保扩展包本身的服务同样遵循 `TryAdd*` 优先原则。

准备动手替换具体服务或覆写步骤时，请继续阅读[替换内置服务](/zh/guide/replace-service)。
