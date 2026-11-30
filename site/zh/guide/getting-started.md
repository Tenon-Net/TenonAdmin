# 快速开始

不需要先装数据库，只要本地有 .NET 10 SDK 和 Node.js，几分钟就能把 TenonAdmin 跑起来。后端默认使用 SQLite，首次启动时会自动建库、建表，并创建初始菜单和超级管理员账号。

开始前请准备以下环境：

- **.NET 10 SDK** 与 **Git**
- **Node.js 22.12 或更高版本**（运行前端模板）

前后端请使用同一版本；若安装了工作流、Excel 等可选扩展包，也应与 `TenonAdmin` 主包保持版本一致。正式版本记录见[更新日志](/zh/changelog)，仓库 `dev` 分支可能包含尚未发布的功能。

## 第一步：把示例跑起来并登录

### 1. 启动示例后端

在终端执行以下命令（后续后端命令均在仓库根目录运行）：

```bash
git clone --branch dev --single-branch https://github.com/Tenon-Net/TenonAdmin.git
cd TenonAdmin
dotnet run --project backend/samples/MinimalHost
```

保持这个终端运行。控制台输出 `http://localhost:5100` 监听地址，说明后端已启动。SQLite 数据文件保存在 `backend/samples/MinimalHost/data/` 目录下。

首次启动且用户表为空时，控制台会打印超级管理员账号 `superAdmin` 和一个 16 位随机密码（已剔除 `0/O`、`1/l/I` 等易混淆字符）：

```text
╔══════════════════════════════════════════════════════╗
║  TenonAdmin 首次启动,已创建超级管理员                  ║
║  账号: superAdmin
║  密码: xxxxxxxxxxxxxxxx
║  此密码仅本次显示,请登录后立即修改!                    ║
╚══════════════════════════════════════════════════════╝
```

::: warning 随机密码只打印一次
请立即复制保存这个密码。只要数据库中已存在用户，后续重启都不会再次生成密码，也不会覆盖已有账号。

若在不需要保留数据的本地实验环境中漏看了密码，可停止服务后删掉 `backend/samples/MinimalHost/data/` 下的数据库文件，重新运行 `dotnet run` 即可重新初始化。生产环境严禁删库，需通过已有管理员账号重置密码，操作前务必先备份。
:::

### 2. 启动前端并登录后台

另开一个终端，从仓库根目录任选一套前端启动。Vue 模板使用 Naive UI，React 模板使用 Ant Design，两套连接同一个后端，选一套即可：

::: code-group

```bash [Vue（web/）]
cd web
npm install
npm run dev
```

```bash [React（web-react/）]
cd web-react
npm install
npm run dev
```

:::

启动后在浏览器访问对应地址：

- Vue 模板：`http://localhost:5175`
- React 模板：`http://localhost:5174`

用 `superAdmin` 和刚保存的密码登录，登录后建议顺手修改初始密码。进入左侧「用户管理」看到管理员账号列表，就说明前后端已经完全连通。

[![Vue 用户管理页面，点击查看原图](/screenshots/vue-admin.png)](/screenshots/vue-admin.png)

本地开发服务器会自动把 `/api` 和 `/openapi` 请求代理到 `http://localhost:5100`，无需额外配置跨域。如果后端运行在其他地址或端口，可以通过环境变量 `TENON_API_TARGET` 指定代理目标。登录失败或连接异常时，先确认后端终端仍在运行并核对密码，更多排查步骤见[常见问题](/zh/faq)。

## 第二步：三行代码接进你自己的项目

体验完示例后，可以在自己的 ASP.NET Core 项目中直接通过 NuGet 引入 TenonAdmin：

```bash
dotnet add package TenonAdmin
```

打开你的 `Program.cs`，在 `Build()` 之前注册服务、在 `Run()` 之前挂载路由。最小可运行代码如下：

```csharp
using TenonAdmin.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddTenonAdmin(builder.Configuration);

var app = builder.Build();

app.MapTenonAdmin();

app.Run();
```

这两行代码帮你完成了基础接入：

- `AddTenonAdmin`：读取配置，注册数据库、JWT 认证、角色权限、数据权限、缓存和审计日志等全部内置服务。
- `MapTenonAdmin`：挂载后台接口路由、健康检查端点，以及仅在 `Development` 环境下开放的 OpenAPI 文档。

不写任何数据库配置时，默认使用 SQLite 并开启内存缓存，适合本地开发或单实例部署。如果准备多实例水平扩展，请参考[Docker 部署与多副本扩容](/zh/guide/deployment/docker)接入 Redis，并确认共享存储和实例编号配置。

如果你需要更细粒度的包依赖控制，也可以按层单独引用 `TenonAdmin.AspNetCore`、`TenonAdmin.Services`、`TenonAdmin.SqlSugar` 或 `TenonAdmin.Core`，各层职责见[核心概念](/zh/guide/concepts)和[架构分层与项目结构](/zh/backend/architecture)。

> 在 1.0 正式版之前，部分 API 仍可能演进，破坏性变更都会在[更新日志](/zh/changelog)中明确列出。

## 第三步：切换到正式数据库

默认配置使用 SQLite，数据库文件路径为 `Data Source=./data/admin.db`（相对应用根目录解析）。切换到正式数据库无需修改 C# 代码，只需在 `appsettings.json` 中配置 `TenonAdmin:Database` 下的 `DbType` 和 `ConnectionString`。目前支持 `Sqlite`、`MySql`、`SqlServer` 和 `PostgreSQL` 四种数据库：

```json
{
  "TenonAdmin": {
    "Database": {
      "DbType": "MySql",
      "ConnectionString": "Server=127.0.0.1;Port=3306;Database=tenon;User ID=root;Password=root;AllowPublicKeyRetrieval=true;SSL Mode=None;"
    }
  }
}
```

在容器或 Linux 环境中，使用环境变量覆盖配置更方便（用双下划线 `__` 表示层级）：

```bash
TenonAdmin__Database__DbType='MySql'
TenonAdmin__Database__ConnectionString='Server=db;Port=3306;Database=tenon;User ID=...;Password=...'
```

这里切换的是主库连接。如果同一个进程还需要同时连接日志库或已有业务库，请查看[配置多数据库连接](/zh/guide/multi-database)。

::: warning 生产环境不会自动建表
当 `ASPNETCORE_ENVIRONMENT=Production` 时，即使配置了 CodeFirst，框架也**不会**自动建表或修改表结构，以防线上误操作影响生产数据。

首次在空库上部署生产环境时，可以临时开启 `EnableCodeFirstInProduction: true` 初始化一次后再关闭，或由 DBA 执行建表脚本。完整上线清单见[生产配置与安全基线](/zh/guide/deployment/)。
:::

## 下一步做什么

跑通基础环境后，可以按需要继续阅读：

- 想先搞清楚框架和业务代码的边界：[核心概念](/zh/guide/concepts)
- 想把前端模板拉到自己项目里开发：[选择前端模板](/zh/guide/frontend-templates)
- 想直接动手写一个自己的增删改查功能：[开发后端模块](/zh/guide/business-module)

## 附录：检查健康端点与手动登录调试

在自动化部署、CI 流水线或排查前后端连通问题时，可以直接用 `curl` 验证后端状态与接口认证。

### 1. 检查三个基础端点

```bash
# 存活探针：仅检查进程是否存活，不连接外部依赖
curl http://localhost:5100/health

# 就绪探针：数据库和缓存都可用时返回 Healthy
curl http://localhost:5100/health/ready

# OpenAPI 文档：仅在 Development 环境挂载，供前端生成接口类型
curl http://localhost:5100/openapi/v1.json
```

前两个端点正常返回 `Healthy`；`/openapi/v1.json` 返回接口描述 JSON。生产环境默认关闭 OpenAPI 文档，线上请求返回 `404` 属于正常安全行为。

### 2. 为本地开发或 CI 配置固定初始密码

在团队共享环境、CI 测试或频繁删库重跑时，如果不想每次去控制台抄随机密码，可以复制示例配置模板：

1. 将 `backend/samples/MinimalHost/appsettings.Development.json.example` 复制并重命名为 `appsettings.Development.json`。
2. 在其中设置 `Seed:AdminPassword`：

```json
{
  "TenonAdmin": {
    "Seed": {
      "AdminAccount": "superAdmin",
      "AdminPassword": "你的密码"
    }
  }
}
```

`appsettings.Development.json` 已被 `.gitignore` 排除，不会提交到版本库。配置后首次启动不再打印随机密码，直接按你填写的账号密码创建超级管理员。同样注意，该配置只在 `sys_user` 表为空时生效，无法用来重置已有账号的密码。

### 3. 用 curl 登录并调用受保护接口

图形验证码默认关闭（`Security:Captcha:Enabled` 默认为 `false`），直接提交账号密码即可登录：

```bash
curl -X POST http://localhost:5100/api/v1/auth/login \
  -H "Content-Type: application/json" \
  -d '{"account":"superAdmin","password":"<你的密码>"}'
```

登录成功后，响应体的 `data.accessToken` 即为访问令牌：

```json
{
  "code": 0,
  "data": {
    "accessToken": "eyJ...",
    "expiresAt": "...",
    "refreshToken": "...",
    "mustChangePassword": false
  }
}
```

初始化的超级管理员不会强制首次改密，因此 `mustChangePassword` 为 `false`；管理员新建的普通用户或被重置过密码的账号，该字段为 `true`，前端会引导跳转至改密页面。

带上 `accessToken` 调用内置的最小受保护接口 `GET /api/v1/ping`：

```bash
curl http://localhost:5100/api/v1/ping \
  -H "Authorization: Bearer <accessToken>"
```

正常返回：

```json
{
  "code": 0,
  "data": {
    "pong": true,
    "account": "superAdmin",
    "at": "2026-07-01T08:00:00Z"
  }
}
```

如果未携带令牌、令牌过期或会话已被管理员强制下线，接口会返回 HTTP `401`，响应体中的业务错误码为 `40006`。超级管理员默认带有 `sadm` 声明，会跳过角色权限校验；普通用户调用受保护接口前，需要在后台「菜单管理」配置路由并在「角色管理」完成授权。
