# 传统部署（单体 / 反向代理 / CDN）

如果不使用容器编排，可以根据团队现有的服务器与网络架构，在单体托管、反向代理和前后端分离跨源三种部署方式中选择一种。开始前请先完成[生产配置与安全基线](/zh/guide/deployment/)中的基础配置，并构建前端产物（Vue 为 `web/dist/`，React 为 `web-react/dist/`）。

## 单体部署

由 ASP.NET Core 后端进程直接托管前端静态文件并处理 API 请求，适合希望只维护一个进程和一个端口的内部系统。前后端同源，不需要配置 CORS。

### 部署步骤

1. 将前端构建产物 `web/dist/*`（React 模板为 `web-react/dist/*`）复制到宿主项目的 `wwwroot/` 目录。
2. 在宿主项目的 `Program.cs` 中添加标准的静态文件托管与 SPA 路由回退代码：

```csharp
var app = builder.Build();

app.UseStaticFiles();                  // 托管 wwwroot 下的前端静态产物
app.MapTenonAdmin();                   // 挂载后端 API 端点
app.MapFallbackToFile("index.html");   // 未匹配到 API 或静态文件时回退到前端入口

app.Run();
```

3. **必须把上传根目录移出 `wwwroot`**，例如配置为外部独立目录：

```json
{
  "TenonAdmin": {
    "Upload": {
      "RootPath": "./storage/upload"
    }
  }
}
```

::: danger 上传目录留在 `wwwroot` 下会导致鉴权绕过
框架默认上传目录是 `./wwwroot/upload`。正常下载文件走受权限保护的 `GET /api/v1/sys/file/{id}/download` 接口；一旦开启 `UseStaticFiles()` 且未移出上传目录，静态文件中间件会把 `wwwroot/upload/**` 全部匿名公开，任何人知道路径就能直接下载。

如果只是为了让页面上的 `<img src>` 正常显示图片，不需要公开整个上传目录。上传接口会返回带防伪签名的直链字段 `viewUrl`（格式为 `GET /api/v1/sys/file/{id}/view?sig=...`），图片可直接通过该签名链接加载，同时保证其他上传文件仍然受鉴权保护。
:::

### 验证要点

- 打开首页并登录，进入任意业务页面后刷新浏览器，确认页面正常加载不报 404。
- 访问 `/health/ready`，确认返回 `Healthy`。
- 确认上传文件只能通过受保护的下载接口或签名链接访问，不能通过 `/upload/...` 路径匿名获取。

## 反向代理部署

由 nginx 或 Caddy 托管前端静态文件，并将 `/api/` 和 `/health` 请求转发给后端进程。浏览器只访问代理域名，前后端同源，不需要配置 CORS。

::: tip 选 nginx 还是 Caddy
如果团队已经有成熟的 nginx 网关和证书管理流程，直接沿用 nginx 即可；如果希望服务器为真实域名自动申请和续期 HTTPS 证书，推荐选择 Caddy（需要域名解析和 80 / 443 端口正常开放，仅本地测试时才使用 `:80`）。
:::

### nginx 配置示例

将下面示例中的域名、静态目录和后端端口替换为实际值（示例仅演示 HTTP，生产环境请补充 HTTPS 证书配置）：

```nginx
server {
    listen 80;
    server_name admin.example.com;

    # 须大于等于 TenonAdmin:Upload:MaxSizeMb（默认 20MB），否则 nginx 默认 1m 会直接返回 413
    client_max_body_size 32m;

    root /var/www/tenon;          # web/dist 或 web-react/dist 的目录
    index index.html;

    location / {
        try_files $uri $uri/ /index.html;   # 前端 history 路由回退
    }

    location /api/ {
        proxy_pass http://127.0.0.1:5000;   # 后端监听地址
        proxy_set_header Host $host;
        proxy_set_header X-Real-IP $remote_addr;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
    }

    # 健康探针必须单独转发，否则会落入上面的 try_files 返回 index.html，导致后端宕机也误报 200
    location /health {
        proxy_pass http://127.0.0.1:5000;
        access_log off;
    }
}
```

### Caddy 配置示例

配置 Caddy 时，务必把 `/api/*`、`/health*` 和静态文件兜底分别放进独立的 `handle` 块中，不要把 `reverse_proxy` 和 `try_files` 平铺在同一层。因为 Caddy 按内置指令优先级执行（而不是按书写顺序），`try_files` 属于重写阶段，早于 `reverse_proxy`；平铺时 `/api/...` 请求在磁盘上找不到对应文件，会被提前改写为 `/index.html`，导致所有后端接口请求返回 HTML 页面。

```caddyfile
admin.example.com {
    # 须大于等于 TenonAdmin:Upload:MaxSizeMb（默认 20MB）
    request_body {
        max_size 32MB
    }

    handle /api/* {
        reverse_proxy 127.0.0.1:5000
    }

    handle /health* {
        reverse_proxy 127.0.0.1:5000
    }

    handle {
        root * /var/www/tenon
        try_files {path} /index.html
        file_server
    }
}
```

使用真实域名作为站点地址时，Caddy 会自动申请并续期 Let's Encrypt 证书；仅在本地测试无域名时改用 `:80`。

::: warning 别忘了在后端配置受信代理
代理转发请求后，必须在后端配置 `TenonAdmin:Api:ForwardedHeaders` 并声明受信代理 IP 或网段，否则后端看到的永远是代理地址，按 IP 限流和登录日志都会失真。完整配置与安全说明见[反向代理获取客户端真实 IP](/zh/guide/deployment/#反向代理获取客户端真实-ip)。
:::

如果启用了实时通知功能，还需按[实时通知](/zh/backend/realtime)在代理中补充 SignalR 和 WebSocket 转发配置。

### 验证要点

- 打开首页后进入任意深层菜单并刷新页面，确认路由回退正常。
- 请求 `/health/ready`，确认返回 `Healthy` 文本，而不是前端 HTML 页面。
- 登录后打开登录日志，确认记录的客户端 IP 是真实访客 IP，而不是代理服务器地址。

## 前后端分离跨源部署

当静态前端部署在 CDN 或独立域名（如 `https://admin.example.com`），而后端接口部署在另一个域名（如 `https://api.example.com`）时，浏览器会启用跨源检查。此时需要在前端指定 API 域名，并在后端明确放行前端来源。

### 1. 前端构建时指定 API 地址

无需修改前端业务代码，构建时通过环境变量注入后端域名即可（Vue 与 React 模板一致）：

```bash
VITE_API_BASE=https://api.example.com npm run build
```

### 2. 后端开启 CORS 白名单

框架默认拒绝所有跨源请求，需在后端配置中显式列出允许的前端源（协议、域名、端口必须与浏览器实际访问地址完全一致）：

```json
{
  "TenonAdmin": {
    "Api": {
      "Cors": {
        "AllowedOrigins": [ "https://admin.example.com" ],
        "AllowCredentials": true
      }
    }
  }
}
```

- `AllowedOrigins` 为空时，不放行任何跨源请求。
- `AllowCredentials` 仅在显式配置了 `AllowedOrigins` 时生效，不允许任意源配合凭据。
- CORS 中间件由框架自动注册在请求管道早期阶段，无需在 `Program.cs` 中手写 `app.UseCors()`。

### 3. 处理跨源图片预览地址

文件上传后返回的签名预览链接 `viewUrl` 默认由 `FileUrlSigner.BuildUrl` 生成相对路径（例如 `/api/v1/sys/file/{id}/view?sig=...`）。在跨源页面中直接放进 `<img src>` 时，浏览器会按前端域名拼接路径；如果前端域名或 CDN 没有把 `/api/*` 回源到 API 域名，图片会加载失败。

可以通过以下两种方式之一解决：

- 在 CDN 侧为 `/api/*` 配置回源规则，转发到 API 域名。
- 在后端[替换 `IFileUrlSigner`](/zh/guide/replace-service)，使其生成包含 API 域名的绝对 URL。

### 验证要点

打开浏览器开发者工具的网络面板，依次验证登录接口、浏览器跨源预检请求（OPTIONS）以及图片上传预览。如果接口全部正常而图片无法显示，优先检查 `viewUrl` 最终请求到的域名是否正确。
