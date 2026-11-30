# Request Pipeline

Add the parameterless `[RolePermission]` attribute to a business controller action, and TenonAdmin derives its permission code automatically from the route template (for example, `GET:/api/v1/ping`). You never hardcode permission strings—checking the route in the role menu UI is enough to grant access. Every HTTP request travels through authentication, session validation, role authorization, data-scope context resolution, controller execution, and unified response wrapping before JSON is returned.

## Request Pipeline Overview

```text
HTTP Request
  │
  ├─ ① JWT Authentication  Validates token signature & expiry; preserves raw claims (sub / sid / sadm / org / unique_name)
  │                        Returns HTTP 401 with unified error envelope (40006) if unauthenticated or expired
  │
  ├─ ② Session & RBAC      [RolePermission] / [ActiveSession] authorization filter
  │                        Verifies server-side session sid is active (forced sign-out takes effect immediately)
  │                        Super-admin (sadm = true) bypasses permission checks
  │                        Regular users are matched against role permission codes ("VERB:/route-template")
  │
  ├─ ③ Data Scope Context  Resolves the user's effective organization scope during authorization into IDataScopeContext
  │                        Subsequent DB reads and writes filter automatically by organization scope
  │
  ├─ ④ Controller & Logic  Runs controller action and domain services, querying DB or throwing business exceptions
  │
  └─ ⑤ Response & Errors   ResultEnvelopeFilter wraps 2xx business objects into Result<T>
                           AdminExceptionFilter turns expected business exceptions into numeric error-code responses
```

## Quick Troubleshooting by Symptom

When debugging an endpoint issue, follow the pipeline stages in order:

| Symptom | Check First |
| --- | --- |
| Unauthenticated or expired token returns HTTP 401 | ① JWT signing key, token lifetime, and claims |
| Signed in normally, but endpoint returns HTTP 403 Forbidden | ② Permission code derived from the route template, role menu assignments, and permission cache |
| Controller runs, but returned records have the wrong scope | ③ Whether the entity implements `IOrgScoped`, its `CreateOrgId` value, and data-scope configuration |
| Runtime JSON has an outer `data` wrapper, but generated frontend types do not | ⑤ Whether the controller action explicitly declares `Result<T>` as its return type |

The first three stages run before your controller action executes. If a breakpoint inside your controller is never hit, check the token, session, and permission configuration before looking at SQL or DTOs.

## ① Authentication: JWT Bearer

The backend uses ASP.NET Core's built-in `Microsoft.AspNetCore.Authentication.JwtBearer` middleware, configured in `TenonAdminSetup.cs`:

```csharp
services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<SymmetricSecurityKey>((o, signingKey) =>
    {
        o.MapInboundClaims = false; // Keep raw claim names without legacy XML namespace mapping
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = options.Jwt.Issuer,
            IssuerSigningKey = signingKey,
            ValidateAudience = false,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            NameClaimType = JwtRegisteredClaimNames.UniqueName,
        };
        o.Events = new JwtBearerEvents { OnChallenge = /* return unified Result<T> envelope */ };
    });
```

**Preserving raw claim names**: By default, .NET remaps standard JWT claims such as `sub` to long XML namespace URIs. Setting `MapInboundClaims = false` preserves the original claim names, defined centrally in `TokenClaimNames` (`Core/Security/ITokenProvider.cs`):

| Claim | Constant | Meaning |
| --- | --- | --- |
| `sub` | `JwtRegisteredClaimNames.Sub` | User primary key ID |
| `sid` | `TokenClaimNames.SESSION_ID` | Session ID used for online session tracking and forced sign-out |
| `sadm` | `TokenClaimNames.SUPER_ADMIN` | Super-admin flag; `"true"` skips permission-code matching |
| `org` | `TokenClaimNames.ORG_ID` | User's home organization ID |
| `unique_name` | `JwtRegisteredClaimNames.UniqueName` | Login account name, mapped to `User.Identity.Name` |

**Unified 401 response envelope**: When a token is missing or expired, `JwtBearer` normally sends an empty HTTP 401 body. TenonAdmin overrides `OnChallenge` to return the same `Result<T>` structure used by business endpoints (with `ErrorCode.TokenInvalid`, numeric code `40006`):

```csharp
OnChallenge = async ctx =>
{
    ctx.HandleResponse();
    ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
    ctx.Response.ContentType = "application/json";
    await ctx.Response.WriteAsJsonAsync(Result<object>.Fail(ErrorCode.TokenInvalid));
};
```

As a result, the frontend receives the exact same JSON shape for unauthenticated, expired, and forbidden responses, so a single interceptor can handle all errors by numeric code.

::: tip Authentication is required by default
`MapTenonAdmin()` calls `MapControllers().RequireAuthorization()`, so every controller endpoint requires authentication unless explicitly marked with `[AllowAnonymous]` (such as login, CAPTCHA, and health checks).
:::

## ② Session Validation & `[RolePermission]` Authorization

Endpoint-level authorization is enforced by `RolePermissionAttribute`, which implements `IAsyncAuthorizationFilter`. It takes no string arguments and executes in the following order:

```csharp
// 1. Must already be authenticated via JWT
if (user.Identity?.IsAuthenticated != true)
    // Return 401 with ErrorCode 40006

// 2. Verify the server-side session is still active (applies to super-admins too)
var sessionId = user.FindFirstValue(TokenClaimNames.SESSION_ID);
if (!await sessions.IsActiveAsync(sessionId))
    // Return 401 with ErrorCode 40006

// 3. Super-admins bypass permission matching and receive unrestricted data scope
if (user.HasClaim(TokenClaimNames.SUPER_ADMIN, "true"))
{
    scopeContext.Current = DataScopeResult.Unrestricted;
    return;
}

// 4. Regular users: resolve data scope into IDataScopeContext
// 5. Match the permission code derived from the current route
var code = PermissionCode.Build(method, routeTemplate);
if (!codes.Contains(code))
    // Return 403 with ErrorCode 41001
```

**Permission codes come straight from normalized routes**: `PermissionCode.Build` is the single source of truth across the entire backend:

```csharp
public static string Build(string httpMethod, string? routeTemplate) =>
    $"{httpMethod.ToUpperInvariant()}:/{(routeTemplate ?? "").TrimStart('/').ToLowerInvariant()}";
// Example: GET:/api/v1/ping or DELETE:/api/v1/sys/role/{id}
```

Because the code is built from the route template rather than the runtime URL, parameterized routes such as `role/{id}` always produce a stable code. The authorization filter, the route list in menu management (`MenuController.Routes`), and default operation log names all call the same helper so configuration and enforcement never drift.

**Immediate forced sign-out**: Every request checks `ISessionService.IsActiveAsync(sid)`. When an administrator kicks a user from Online Users, the session is marked revoked in the database and evicted from cache immediately—even if the user's access token has not expired yet, their very next request returns `401`.

::: tip Use `[ActiveSession]` for endpoints open to any signed-in user
Profile, change-password, and logout endpoints do not belong in role menus, yet they must still honor forced sign-out. Decorate them with `[ActiveSession]` instead of `[RolePermission]`: it verifies authentication and session liveness while skipping permission-code matching. Using ASP.NET Core's plain `[Authorize]` would let a revoked access token keep hitting the endpoint until the JWT expires.
:::

## ③ Data Scope Context: `IDataScopeContext`

Once authorization passes, the filter resolves the user's effective organization scope and writes it into the request-scoped `IDataScopeContext`:

```csharp
// Super-admin
scopeContext.Current = DataScopeResult.Unrestricted;

// Regular user (reads from cache first)
var userId = long.Parse(user.FindFirstValue(JwtRegisteredClaimNames.Sub)!);
scopeContext.Current = await dataScopeProvider.ResolveAsync(userId, abort);
```

Resolving this before the controller runs ensures every subsequent database query applies the filter automatically. For any entity inheriting from `DataEntity` (or implementing `IOrgScoped`), SqlSugar's global query filter appends the organization predicate automatically—no manual filtering in business services. Update and delete operations also check the target record against the current scope before writing, preventing cross-organization tampering. See [Multi-Org Data Permissions](./data-scope.md) for the full design.

## ④ Controller Execution & Unified Response Wrapping

After the controller runs, global filters normalize both normal return values and business exceptions so the frontend always receives a consistent JSON envelope.

### Automatic Wrapping for Success Responses

`ResultEnvelopeFilter` (implementing `IAsyncResultFilter`) acts as a safety net for controller results. If an action returns `return dto;` directly, the filter wraps it in `Result<T>`:

```csharp
public static bool TryWrap(IActionResult result, out ObjectResult wrapped)
{
    wrapped = null!;
    if (result is not ObjectResult obj) return false;                     // Keep file downloads and status-only results as-is
    if (obj.Value is IResultEnvelope) return false;                       // Already Result<T> — pass through
    if (obj.StatusCode is int sc && (sc < 200 || sc >= 300)) return false; // Do not wrap non-2xx responses
    wrapped = new ObjectResult(Result<object?>.Ok(obj.Value)) { StatusCode = obj.StatusCode };
    return true;
}
```

::: warning Explicitly declare `Result<T>` when generating frontend TypeScript types
`ResultEnvelopeFilter` runs during result execution, which ASP.NET Core's OpenAPI analyzer cannot see. If a controller action returns `Dto` instead of `Result<Dto>`, the generated OpenAPI schema omits the outer envelope and `npm run gen:api` produces types that do not match the runtime JSON. Declare `Result<T>` explicitly on public actions just like the built-in controllers do.
:::

### Business Exceptions vs. Unhandled System Exceptions

Expected business failures—wrong password, expired CAPTCHA, missing permissions—throw `AdminException`. `AdminExceptionFilter` catches it and returns a JSON response containing the numeric error code:

```csharp
public void OnException(ExceptionContext context)
{
    if (context.Exception is not AdminException ex) return;
    logger.LogInformation("业务失败 {Code}({MsgKey}):{Path}", (int)ex.Code, ex.MsgKey, ...);
    context.Result = new ObjectResult(Result<object>.From(ex));
    context.ExceptionHandled = true;
}
```

Two conventions apply to exception handling:

- **Business errors and bugs are handled separately**: Expected business failures are logged at `Information` level so they do not trigger false alerts. Unhandled system exceptions are not swallowed here; `ExceptionLogFilter` records the exception details out-of-band and lets ASP.NET Core return HTTP 500 with the full stack trace intact.
- **Errors carry numeric codes and arguments only**: The unified envelope contains `{ code, msgKey, args, message }`, where `code` is the numeric `ErrorCode` value. The backend does not translate error messages—the frontend localizes them using `code` or `msgKey`.

## End-to-End Request Walkthrough

Consider a regular user calling the "Delete Role" endpoint (`DELETE /api/v1/sys/role/{id}`):

1. **JWT authentication**: Validates the Bearer token signature and lifetime, extracting `sub`, `sid`, `sadm`, and `org` claims.
2. **Session check**: Verifies whether the session for `sid` is still active; if the user was kicked offline, returns `401` (`40006`) immediately.
3. **Role permission check**: Since the user is not a super-admin, computes `DELETE:/api/v1/sys/role/{id}` and checks the user's permission set; returns `403` (`41001`) on a miss.
4. **Data scope injection**: Resolves the user's effective organization IDs into `IDataScopeContext`.
5. **Controller & data access**: Runs role deletion; before deleting, the repository verifies that the target role falls within the user's data scope.
6. **Response output**: Returns the unified `Result<T>` envelope on success, or converts an `AdminException` (for example, when deleting a protected role) into a unified error response with the corresponding numeric code.
