# Traditional Deployment (Monolith / Proxy / CDN)

If you are not running containers or orchestration, pick one of three traditional layouts—monolith hosting, reverse proxy, or split cross-origin deployment—based on your existing servers and network setup. Complete the baseline settings in [Production Config & Security Baseline](/guide/deployment/) and build the frontend bundle (`web/dist/` for Vue or `web-react/dist/` for React) before following the steps below.

## Monolith Deployment

In a monolith deployment, the ASP.NET Core backend process serves both the frontend static files and the API. This fits internal systems where you prefer to operate a single process on a single port. Because the frontend and API share the same origin, no CORS configuration is needed.

### Steps

1. Copy the built frontend files from `web/dist/*` (or `web-react/dist/*` for React) into your host project's `wwwroot/` directory.
2. Add standard static-file hosting and SPA fallback routing in the host project's `Program.cs`:

```csharp
var app = builder.Build();

app.UseStaticFiles();                  // Serve frontend static assets from wwwroot
app.MapTenonAdmin();                   // Map backend API endpoints
app.MapFallbackToFile("index.html");   // Fall back to the SPA entry point for unmatched routes

app.Run();
```

3. **Move the upload root outside `wwwroot`**, for example to a separate storage directory:

```json
{
  "TenonAdmin": {
    "Upload": {
      "RootPath": "./storage/upload"
    }
  }
}
```

::: danger Leaving the Upload Directory Inside `wwwroot` Bypasses Auth
The default upload directory is `./wwwroot/upload`. Normal file downloads go through the permission-checked `GET /api/v1/sys/file/{id}/download` endpoint. If you enable `UseStaticFiles()` without moving `Upload:RootPath` outside `wwwroot`, the static-file middleware exposes everything under `wwwroot/upload/**` anonymously to anyone who knows or guesses a path.

You do not need to expose the upload directory just to render images in `<img src>`. The upload API returns a signed preview URL in `viewUrl` (`GET /api/v1/sys/file/{id}/view?sig=...`), allowing browsers to load images directly while keeping all other uploaded files protected behind authentication.
:::

### Verification

- Open the app, sign in, navigate to any business route, and refresh the browser—the page should reload without returning `404`.
- Request `/health/ready` and confirm it returns `Healthy`.
- Confirm uploaded files can only be fetched through the authenticated download endpoint or signed preview URL, and cannot be accessed anonymously via `/upload/...`.

## Reverse Proxy Deployment

In this layout, nginx or Caddy serves the frontend static files and forwards `/api/` and `/health` traffic to the backend process. Browsers talk only to the proxy domain, so the frontend and API remain same-origin and require no CORS setup.

::: tip Choosing Between nginx and Caddy
If your team already runs nginx gateways with established certificate management, stick with nginx. If you want automatic HTTPS certificate provisioning and renewal for a real domain, Caddy is simpler (make sure DNS resolves to the server and ports 80 and 443 are open; use `:80` only for local testing).
:::

### nginx Example

Replace the domain name, static root, and backend address with your own values (this example shows HTTP only—add TLS certificates for production):

```nginx
server {
    listen 80;
    server_name admin.example.com;

    # Must be >= TenonAdmin:Upload:MaxSizeMb (default 20MB), otherwise nginx's 1m default returns 413
    client_max_body_size 32m;

    root /var/www/tenon;          # Path to web/dist or web-react/dist
    index index.html;

    location / {
        try_files $uri $uri/ /index.html;   # SPA history-mode fallback
    }

    location /api/ {
        proxy_pass http://127.0.0.1:5000;   # Backend listen address
        proxy_set_header Host $host;
        proxy_set_header X-Real-IP $remote_addr;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
    }

    # Proxy health probes explicitly; otherwise try_files returns index.html with 200 even when the backend is down
    location /health {
        proxy_pass http://127.0.0.1:5000;
        access_log off;
    }
}
```

### Caddy Example

When writing a Caddyfile, place `/api/*`, `/health*`, and the static-file fallback in separate `handle` blocks rather than putting `reverse_proxy` and `try_files` flat at the same level. Caddy executes directives by built-in directive order rather than file order, and `try_files` runs in the rewrite phase before `reverse_proxy`. If left flat, `/api/...` paths do not exist on disk and get rewritten to `/index.html`, causing every API call to return HTML.

```caddyfile
admin.example.com {
    # Must be >= TenonAdmin:Upload:MaxSizeMb (default 20MB)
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

With a real domain name as the site address, Caddy automatically obtains and renews Let's Encrypt certificates; use `:80` only when testing locally without a domain.

::: warning Configure Trusted Proxies on the Backend
After putting a reverse proxy in front of the backend, you must configure `TenonAdmin:Api:ForwardedHeaders` with your trusted proxy IPs or CIDR ranges. Otherwise the backend only sees the proxy's IP, breaking per-IP rate limiting and login logs. See [Getting the Real Client IP Behind a Reverse Proxy](/guide/deployment/#getting-the-real-client-ip-behind-a-reverse-proxy) for the full configuration and security details.
:::

If realtime notifications are enabled, add SignalR and WebSocket proxy rules as described in [Realtime Notifications (SignalR)](/backend/realtime).

### Verification

- Open the app, navigate to a nested route, and refresh the page to confirm SPA fallback works.
- Request `/health/ready` and confirm the response is plain text `Healthy`, not the frontend HTML page.
- Sign in and check the login log to confirm the recorded IP is the visitor's real IP rather than the proxy address.

## Split Cross-Origin Deployment

When the static frontend is served from a CDN or separate domain (for example `https://admin.example.com`) and the API runs on another domain (such as `https://api.example.com`), browsers enforce cross-origin checks. You need to point the frontend build at the API domain and allow the frontend origin on the backend.

### 1. Set the API Base URL at Build Time

No frontend code changes are required—inject the API domain through an environment variable at build time (identical for Vue and React templates):

```bash
VITE_API_BASE=https://api.example.com npm run build
```

### 2. Enable a CORS Allowlist on the Backend

The framework rejects all cross-origin requests by default. Explicitly list the allowed frontend origins on the backend (scheme, host, and port must match the browser's actual origin):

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

- When `AllowedOrigins` is empty, no cross-origin requests are allowed.
- `AllowCredentials` takes effect only when `AllowedOrigins` is explicitly configured; wildcard origins with credentials are not permitted.
- The framework registers CORS middleware early in the request pipeline automatically, so do not call `app.UseCors()` manually in `Program.cs`.

### 3. Handle Cross-Origin Image Preview URLs

Signed preview URLs returned after upload (`viewUrl`) are generated by `FileUrlSigner.BuildUrl` as relative paths by default (for example `/api/v1/sys/file/{id}/view?sig=...`). When placed directly in `<img src>` on a cross-origin page, the browser resolves the relative path against the frontend domain; if the frontend domain or CDN does not forward `/api/*` to the API origin, images will fail to load.

Solve this in one of two ways:

- Add an origin rule on the CDN that forwards `/api/*` to the API domain.
- [Replace `IFileUrlSigner`](/guide/replace-service) on the backend so it emits absolute URLs pointing to the API domain.

### Verification

Open the browser's Network panel and check the login request, CORS preflight (`OPTIONS`) requests, and image upload previews. If API calls succeed but images fail to render, check which domain `viewUrl` actually resolves to.
