# 外部登录（SSO）

TenonAdmin 内置标准 OIDC 单点登录，同时提供 5 个官方厂商扩展包：`TenonAdmin.Auth.WeCom`（企业微信）、`TenonAdmin.Auth.DingTalk`（钉钉）、`TenonAdmin.Auth.GitHub`（GitHub）、`TenonAdmin.Auth.WeChat`（微信开放平台）和 `TenonAdmin.Auth.Feishu`（飞书与 Lark）。出于安全考虑，外部账号首次登录时默认不会自动创建本地用户，需要先由管理员建号并完成绑定；如果企业身份提供方已统一管理员工入离职，也可以在系统配置中按渠道开启自动开户策略。

## 支持的登录渠道与注册方式

六种外部登录渠道按「核心内置 + 可选厂商包」两种方式提供：

| 渠道 `Code` | 所属包 | 配置节路径 | 接入场景 |
| --- | --- | --- | --- |
| 自定义（默认 `oidc`） | 内置（`TenonAdmin.AspNetCore`） | `TenonAdmin:ExternalAuth:Oidc` | 标准 OIDC，兼容 Keycloak、Microsoft Entra、Authing、Auth0 等 |
| `wecom` | `TenonAdmin.Auth.WeCom` | `TenonAdmin:ExternalAuth:WeCom` | 企业微信 PC 扫码与网页授权登录 |
| `dingtalk` | `TenonAdmin.Auth.DingTalk` | `TenonAdmin:ExternalAuth:DingTalk` | 钉钉 PC 扫码与网页授权登录 |
| `github` | `TenonAdmin.Auth.GitHub` | `TenonAdmin:ExternalAuth:GitHub` | GitHub OAuth App 登录 |
| `wechat` | `TenonAdmin.Auth.WeChat` | `TenonAdmin:ExternalAuth:WeChat` | 微信开放平台网站应用扫码登录 |
| `feishu` | `TenonAdmin.Auth.Feishu` | `TenonAdmin:ExternalAuth:Feishu` | 飞书与国际版 Lark OAuth2 授权码登录 |

内置 OIDC 直接复用 ASP.NET Core 认证栈自带的 `Microsoft.IdentityModel.*` 完成发现文档获取、JWKS 拉取与 `id_token` 验签。五个厂商包都只依赖 `TenonAdmin.Core` 和 `Microsoft.*`，通过标准 `HttpClient` 调用平台接口，不引入额外厂商 SDK。

项目只需安装实际用到的厂商包，并在 `Program.cs` 的 `AddTenonAdmin()` **之前**调用对应注册方法。各扩展包都会自动按 `Code` 与内置 OIDC 并存，如果配置节中未填写对应应用 ID（如 `CorpId`、`AppKey`、`ClientId`、`AppId`），注册方法会自动跳过，不会在登录页展示无效入口：

```csharp
var builder = WebApplication.CreateBuilder(args);

// 按需注册已安装的第三方登录包（必须位于 AddTenonAdmin 之前）
builder.Services.AddTenonAdminWeComAuth(builder.Configuration);
builder.Services.AddTenonAdminDingTalkAuth(builder.Configuration);
builder.Services.AddTenonAdminGitHubAuth(builder.Configuration);
builder.Services.AddTenonAdminWeChatAuth(builder.Configuration);
builder.Services.AddTenonAdminFeishuAuth(builder.Configuration);

builder.Services.AddTenonAdmin(builder.Configuration);

var app = builder.Build();
app.MapTenonAdmin();
app.Run();
```

## 配置方式：连接凭据与运营策略分离

为了防止应用密钥落盘到业务数据库表，外部登录将配置拆分为「部署期连接凭据」和「运行时运营策略」两处管理。

### 1. 连接凭据配置（`appsettings.json`）

回调基址、前端结果页路径以及各平台的客户端凭据均通过 `appsettings.json` 或环境变量提供，密钥全程仅保存在服务端，不会下发给浏览器：

```jsonc
{
  "TenonAdmin": {
    "ExternalAuth": {
      "CallbackBaseUrl": "https://admin.example.com",
      "FrontendResultPath": "/oauth/callback",
      "Oidc": [
        {
          "Code": "keycloak",
          "DisplayName": "企业统一登录",
          "Icon": "ph:shield-check-duotone",
          "Authority": "https://sso.example.com/realms/corp",
          "ClientId": "tenon-admin",
          "ClientSecret": "your-oidc-client-secret",
          "Scopes": "openid profile email",
          "UsePkce": true
        }
      ],
      "WeCom": {
        "Code": "wecom",
        "DisplayName": "企业微信",
        "Icon": "ph:qr-code-duotone",
        "CorpId": "wwxxxxxxxxxxxxxxxx",
        "AgentId": "1000002",
        "CorpSecret": "your-wecom-corp-secret"
      },
      "DingTalk": {
        "Code": "dingtalk",
        "DisplayName": "钉钉",
        "Icon": "ph:qr-code-duotone",
        "AppKey": "dingxxxxxxxxxxxxxxxx",
        "AppSecret": "your-dingtalk-app-secret"
      },
      "GitHub": {
        "DisplayName": "GitHub",
        "Icon": "mdi:github",
        "ClientId": "Ov23liXXXXXXXXXXXXXX",
        "ClientSecret": "your-github-client-secret"
      },
      "WeChat": {
        "DisplayName": "微信",
        "Icon": "ic:baseline-wechat",
        "AppId": "wxxxxxxxxxxxxxxxxx",
        "AppSecret": "your-wechat-app-secret"
      },
      "Feishu": {
        "DisplayName": "飞书",
        "AppId": "cli_xxxxxxxxxxxxxxxx",
        "AppSecret": "your-feishu-app-secret"
      }
    }
  }
}
```

配置说明：

- **`CallbackBaseUrl`**：后端对外可访问的完整基址，用于拼接提交给身份提供方的 `redirect_uri`。留空时会从当前请求自动推断；部署在反向代理后请务必显式填写，避免推断出内网地址导致回调不匹配。
- **`FrontendResultPath`**：登录完成后重定向回前端的结果页路径，默认 `/oauth/callback`。
- **生产 HTTPS 要求**：内置 OIDC 仅在开发环境放行 `http://` 发现文档地址，生产环境强制要求 `https://`。
- **固定渠道码与国际版切换**：`GitHub` 固定使用 `github`，`WeChat` 固定使用 `wechat`，`Feishu` 固定使用 `feishu`（支持通过 `AuthorizeEndpoint` 与 `ApiBaseUrl` 切换到 Lark 国际版）；`Oidc`、`WeCom`、`DingTalk` 支持通过 `Code` 自定义渠道标识。

### 2. 运营策略配置（`sys_config`）

是否启用某个登录入口、是否允许首次登录自动开户以及默认权限，保存在系统配置表 `sys_config` 中，在后台修改后立即生效。配置键按渠道 `code` 组织：

| 配置键 | 默认值 | 说明 |
| --- | --- | --- |
| `sys.externalauth.{code}.enabled` | 启用 | 控制该渠道是否在登录页显示并允许发起认证 |
| `sys.externalauth.{code}.provisioning` | 拒绝 | 未绑定本地账号时，是否允许首次登录自动创建账号 |
| `sys.externalauth.{code}.defaultRoleIds` | 空 | 允许自动开户时，新账号默认分配的角色 ID 列表 |
| `sys.externalauth.{code}.defaultOrgId` | 空 | 允许自动开户时，新账号默认归属的机构 ID |

不配置任何系统配置键时，默认行为就是「渠道启用 + 拒绝自动开户」。这些键统一由 `ISysUserExternalService` 读取。

## 开户与绑定策略

表 `sys_user_external` 通过 `(Provider, Subject)` 唯一索引维护外部身份与本地用户的映射关系。当用户首次通过外部渠道登录且查不到绑定记录时，系统按该渠道的 `provisioning` 策略处理：

- **拒绝自动开户（默认，推荐）**：返回错误码 `OAuthAccountNotBound`（`40016`）。管理员先在后台创建本地账号并分配角色与机构，用户登录后在个人中心绑定外部身份。这种方式可以防止未知外部账号意外进入后台。
- **允许自动开户（JIT）**：自动创建本地用户，写入随机占位密码且不强制改密，并按照 `defaultRoleIds` 和 `defaultOrgId` 授予默认角色与机构。**建议仅在身份提供方已经负责员工入离职和组织治理时开启**，开启前务必配置好默认角色与机构，并使用新测试账号完整验证首次登录后的权限范围。

外部身份解析为本地用户的方法设计为 `virtual`。如果需要实现「按企业邮箱自动关联已有本地账号」等定制规则，继承并覆写对应步骤即可，无需修改内核源码。

## 完整登录流程与接口清单

所有外部登录接口都挂载在 `/api/v1/auth/external` 下：

| 接口 | 认证要求 | 用途 |
| --- | --- | --- |
| `GET /api/v1/auth/external/providers` | 匿名 | 获取当前启用的渠道列表（仅返回 `code`、显示名与图标，不含密钥），供登录页渲染按钮 |
| `GET /api/v1/auth/external/providers/all` | 角色权限 | 管理端查询全部已注册渠道及启用状态 |
| `GET /api/v1/auth/external/{provider}/authorize` | 匿名 | 生成一次性 `state` 与校验参数，302 跳转至第三方授权页 |
| `GET /api/v1/auth/external/{provider}/callback` | 匿名 | 接收第三方平台回调，校验身份并生成一次性票据后 302 跳转回前端结果页 |
| `POST /api/v1/auth/external/exchange` | 匿名 | 前端结果页提交一次性 `ticket` 换取正式令牌 |
| `GET /api/v1/auth/external/bindings` | 活跃会话 | 查询当前登录用户已绑定的外部账号列表 |
| `POST /api/v1/auth/external/{provider}/bind` | 活跃会话 | 为当前登录用户发起外部账号绑定 |

### 跳转与换票示例

`authorize` 和 `callback` 均为浏览器整页重定向接口，**不要使用 `fetch` 或 Axios 直接请求**。完整的授权跳转与换票流程如下：

1. 前端点击第三方登录按钮，直接导航至 `/api/v1/auth/external/{provider}/authorize`。
2. 服务端生成一次性 `state` 存入缓存并下发防登录 CSRF 的绑定 Cookie，随后 302 跳转到身份提供方授权页。
3. 用户确认授权后，身份提供方回调 `/api/v1/auth/external/{provider}/callback`。服务端通过 `cache.GetAndRemoveAsync` 原子读取并删除 `state`，同时核对浏览器绑定 Cookie；换取外部身份并解析出本地 `SysUser` 后，复用 `AuthService.CreateTokenAsync` 创建会话（因此完全共享并发会话、强制下线、Cookie 模式与刷新令牌轮换策略）。
4. 回调接口不会将访问令牌直接拼在重定向地址中，而是生成一次性 `ticket` 存入缓存，再 302 重定向到前端结果页（默认 `/oauth/callback`）：

```text
登录成功：GET /oauth/callback?ticket=<一次性票据>
登录失败：GET /oauth/callback?error=40015
```

5. 前端结果页读取 URL 中的 `ticket`，再通过 JSON 接口换取正式令牌：

```bash
curl -X POST http://localhost:5100/api/v1/auth/external/exchange \
  -H "Content-Type: application/json" \
  -d '{"ticket":"<回调带回来的一次性票据>"}'
```

返回结构与普通账号密码登录保持一致：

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

`ticket` 同样通过 `GetAndRemoveAsync` 原子读取删除，仅能使用一次；重复提交会返回 `OAuthStateInvalid`（`40014`）。

### 联调排查建议

- **访问 `authorize` 没有发生 302 跳转**：检查渠道是否已在 `Program.cs` 中注册、配置节凭据是否填写完整，以及 `sys.externalauth.{code}.enabled` 是否处于启用状态。
- **第三方平台没有回调到 `callback`**：核对 `TenonAdmin:ExternalAuth:CallbackBaseUrl` 与第三方平台控制台登记的回调地址是否完全一致。
- **已跳回前端结果页但 `exchange` 失败**：确认没有重复触发换票请求；如果是多副本部署，确认已启用 Redis 缓存以在节点间共享 `state` 和 `ticket`。

## 常见错误码

| 错误码 | 枚举名 | 常见原因 |
| --- | --- | --- |
| `40013` | `OAuthProviderDisabled` | 该外部登录渠道已被系统配置关闭 |
| `40014` | `OAuthStateInvalid` | `state` 或 `ticket` 不存在、已过期、已被消费，或浏览器校验 Cookie 不匹配 |
| `40015` | `OAuthExchangeFailed` | 用户取消授权，或向第三方平台换取用户信息失败 |
| `40016` | `OAuthAccountNotBound` | 外部身份未绑定本地账号，且该渠道未开启自动开户 |
| `40017` | `OAuthAlreadyBound` | 该外部身份已经绑定到其他本地账号 |

新增或调整错误码文案时，请按[前后端契约](/zh/frontend/api-contract)同步维护前后端错误码国际化映射。
