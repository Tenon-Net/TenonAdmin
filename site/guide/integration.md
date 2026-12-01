# System Integration: Quick Start

When connecting your application to external ERPs, warehouse systems, or partner services, `TenonAdmin.Integration` provides two independent capability paths:

- **Scenario 1 (External systems call you)**: Expose protected open APIs with centralized partner application identity, API key credentials, endpoint authorization, data-scope isolation, rate limiting, and call logs.
- **Scenario 2 (You call external systems)**: Issue safe outbound HTTP calls from business code, or enqueue deliveries inside the same database transaction for reliable background dispatch (with automatic retries, status queries, and manual reconciliation).

Both paths are **completely independent—use only what you need** without configuring the other. Before getting started, distinguish four commonly confused concepts:

| Capability | Represents | Typical Use |
|---|---|---|
| Integration application | A machine identity for an external system (ERP, warehouse, partner service) | Calling open APIs with endpoint and business data-scope grants |
| Portal application | A business entry inside the admin UI | Organizing frontend menus and navigation; does not issue API credentials |
| External login (SSO) | A human user signing in to the admin UI | Unified employee authentication |
| Approval workflow | An internal business approval document | Orchestrating approval nodes, assignees, and conditional branches |

Integration applications do not inherit admin user roles, and configuring a menu in a portal does not grant API permissions to an integration application.

When implementing open API controllers, custom data-scope policies, outbound clients, or reliable delivery adapters, see [System Integration: Developer Reference](./integration-reference.md).

::: info Package version
`TenonAdmin.Integration` is an optional package and is not pulled in automatically by the `TenonAdmin` meta-package. Keep its version aligned with `TenonAdmin`.
:::

## Installing and Enabling the Module

For a new project, install the templates with `dotnet new install TenonAdmin.Templates`, then run `dotnet new tenon-app --integration -n PartnerAdmin` to generate a project with complete open API, plain outbound call, and reliable delivery examples (under `Integrations/`).

For an existing project, complete these two steps:

```bash
dotnet add package TenonAdmin.Integration
```

Register the services and enable the module in `Program.cs`:

```csharp
using TenonAdmin.AspNetCore;
using TenonAdmin.Integration;

var builder = WebApplication.CreateBuilder(args);

// 1. Register option validation, the open API auth scheme, and built-in services
builder.Services.AddTenonAdminIntegration(builder.Configuration);

// 2. Call UseIntegration() inside AddTenonAdmin options to enable table creation and route discovery
builder.Services.AddTenonAdmin(builder.Configuration, options =>
{
    options.ApplicationAssemblies.Add(typeof(Program).Assembly);
    options.UseIntegration();
});

var app = builder.Build();
app.MapTenonAdmin();
app.Run();
```

If you call `AddTenonAdminIntegration()` without `options.UseIntegration()`, the application refuses to start so background delivery jobs never run against missing tables. To replace any built-in service in the module, register your implementation before `AddTenonAdminIntegration()`.

Installing the module provides the integration infrastructure only—it does not generate business open APIs or delivery tasks on its own. To walk through the full API testing and delivery flow locally, run the source samples [`IntegrationSample`](https://github.com/Tenon-Net/TenonAdmin/tree/main/backend/samples/IntegrationSample) and [`IntegrationMockPartner`](https://github.com/Tenon-Net/TenonAdmin/tree/main/backend/samples/IntegrationMockPartner) from the repository root in three terminals:

```bash
# Terminal 1: Start the local mock partner (http://127.0.0.1:5300)
dotnet run --no-launch-profile --project backend/samples/IntegrationMockPartner

# Terminal 2: Start the sample backend (http://localhost:5100)
ASPNETCORE_URLS=http://localhost:5100 \
TenonAdmin__Integration__Outbound__Targets__partner__Secret=partner-secret \
  dotnet run --no-launch-profile --project backend/samples/IntegrationSample

# Terminal 3: Start the Vue admin UI (http://localhost:5175)
npm --prefix web install
npm --prefix web run dev
```

`partner-secret` above is a fixed secret used only by the local demo. On first startup, sign in with the super-admin password printed to the console. Calling the sample endpoint `POST /api/v1/sample/partner-ticket` creates a test ticket and produces a delivery task in the admin UI. If you already have your own business endpoints, skip the local sample and jump straight to the scenario you need below.

## Scenario 1: External Systems Calling Your Open API

Once your backend has open API controllers (see [System Integration: Developer Reference](./integration-reference.md)), complete these four steps in the admin UI to onboard a partner and verify access.

### 1. Create an Integration Application

Sign in to the admin UI, go to **Third-party Integration → Integration Apps**, and click **Add**. Create one application per independent partner rather than sharing credentials across multiple systems.

Focus on four fields:

1. **Application code**: A stable, recognizable identifier such as `partner-warehouse`; do not reuse it for another system after launch.
2. **Application name**: A human-readable name for operations and business staff, such as "East China Warehouse API".
3. **Owning organization**: Select when organization isolation applies; used as the default owning organization for rows written by this application (only super admins can assign or change it).
4. **Rate limit**: Maximum requests per minute allowed for this application; `0` means unlimited (lifting the cap to `0` is restricted to super admins) and should be set deliberately.

::: info Regular administrator creation
Regular administrators with the add permission can create integration apps, but new apps start **disabled** without an owning organization; a super admin must enable the app, assign an owning organization if needed, and issue credentials before calls can succeed.
:::

[![Integration application list showing application code, rate limit, active credentials, status, and actions](/screenshots/integration-apps.png)](/screenshots/integration-apps.png)

In the table, click **Credentials** to manage API keys, click **More** to configure endpoint and data permissions, and click **Download OpenAPI Document (JSON)** above the table to export the integration spec.

### 2. Issue and Safeguard Credentials

On the target application row, click **Credentials → Issue Credential**. The complete credential looks like `tna_<key-id>.<secret>` and is **displayed only once** on issue or rotation. The database and admin list retain only the identifiable `<key-id>`, so the plaintext cannot be retrieved later.

Take three actions as soon as you receive the plaintext:

1. Store it in the caller's secret manager or protected environment variable—never in source control, chat logs, or ticket screenshots.
2. Record the integration owner, purpose, and expiration date so long-lived keys do not go unowned.
3. Use **Rotate** for periodic key rollover: the system issues a new credential while keeping the old one active during an overlap window so the caller can switch smoothly before you revoke the old key. If compromise is suspected, revoke immediately.

::: info Permission restrictions
Issuing, rotating, or extending credentials widens or prolongs application access and is **restricted to super admins** (regular administrators receive `41003` even if they hold the button permission). Revoking a credential is a stop-loss action and can be delegated to regular administrators via button permissions.
:::

### 3. Grant Endpoints and Data Scopes

A newly created application has no endpoint permissions. Open its **API & Data Permissions** and apply least privilege across two layers:

1. **Endpoint grants**: Check only the open endpoints the caller actually needs. Permission codes use normalized routes such as `GET:/api/open/v1/orders`.
2. **Data scopes**: Bind allowed values for every data scope declared by those endpoints. If an endpoint declares a scope that the application has not bound, requests are rejected rather than falling back to all data.

| Data Scope | Typical Use | Admin Grant Method |
|---|---|---|
| `none` | Endpoint does not read or write scoped data | No business scope value needed |
| `org` | Isolation by organization and descendant organizations | Select allowed organizations |
| Custom scope | Isolation by partner code, warehouse, or tenant | Pick from options returned by the custom scope policy |

Just like issuing credentials, granting endpoints, binding data scopes, enabling an application, or changing its owning organization widens or restores access and is **restricted to super admins**. Regular administrators with appropriate permissions can view settings or perform stop-loss actions such as disabling apps or revoking keys.

### 4. Download the Separate OpenAPI Document for Testing

Return to **Integration Apps** and click **Download OpenAPI Document (JSON)**. This document includes only open endpoints and can be imported directly into Postman, Apifox, or an SDK generator. Always export the document through this protected admin action in production—never make open endpoints anonymous for testing convenience.

Save the test credential in a local environment variable in your API client and pass it in the `X-Api-Key` header. Verify permission boundaries in this 4-step order:

1. Call an authorized endpoint with its required scope bound and confirm normal business output.
2. Call an ungranted endpoint and confirm HTTP `403` with error code `49002`.
3. Temporarily remove a required data scope and retry; confirm HTTP `403` with error code `49003`.
4. Revoke the test credential and retry; confirm HTTP `401` with error code `49001`.

After verification, issue the production credential and deliver it to the target environment.

## Scenario 2: Reliably Delivering Data to External Systems

When your system needs to push records to an external partner with the guarantee that "if the local save succeeds, the partner will receive it (with automatic retries and manual fallback)," configure and monitor delivery as follows.

### 1. Configure External Targets and Secrets

Define named targets under `TenonAdmin:Integration:Outbound:Targets` in `appsettings.json` (without secrets, safe to commit):

```json
{
  "TenonAdmin": {
    "Integration": {
      "Outbound": {
        "Targets": {
          "partner": {
            "BaseUrl": "https://partner.example.com/api/",
            "TimeoutSeconds": 10,
            "TrustedCidrs": [],
            "Auth": {
              "Type": "Bearer"
            }
          }
        }
      }
    }
  }
}
```

Inject the target's secret through the environment variable `TenonAdmin__Integration__Outbound__Targets__partner__Secret`, `dotnet user-secrets`, or a secret manager—never commit it to configuration files in source control. For security, loopback and private addresses are blocked by default; to reach an internal system, add its explicit CIDR ranges to `TrustedCidrs` (link-local and cloud metadata addresses are always blocked).

### 2. Distinguish Delivery Keys from Business Keys

Implement `IDeliveryAdapter` and call `IDeliveryOutbox.EnqueueAsync` inside your local database transaction (see [System Integration: Developer Reference](./integration-reference.md) for complete code). Enqueueing requires two identifiers that are easy to mix up:

- **`DeliveryKey`**: Globally unique idempotency identifier for this outbound delivery task, such as `order-sync:10086`. Every automatic retry and manual resend reuses the same `DeliveryKey`, which the external system relies on to deduplicate execution.
- **`BusinessKey`**: The local business document number or primary key, such as `10086`. Used to search the delivery task list by document ID and locate the local record during manual reconciliation.

Put only pure business fields in `Payload`—never include secrets or auth tokens. The framework reads target credentials dynamically on each send attempt.

### 3. Monitor and Handle Delivery Tasks in the Admin UI

Go to **Third-party Integration → Delivery Tasks** to filter tasks by delivery key, adapter, business operation, or business key:

[![Delivery task list showing delivery key, adapter, operation, business key, status, attempt count, and next processing time](/screenshots/delivery-tasks.png)](/screenshots/delivery-tasks.png)

Status meanings and recommended actions:

| Status | Meaning and Next Step |
|---|---|
| Pending / Processing | Waiting for background scan or currently claimed by the dispatcher |
| Accepted, awaiting confirmation | Partner accepted the request (e.g., HTTP 202) without reporting a final result; do not treat as succeeded |
| Succeeded | Partner explicitly confirmed completion |
| Needs reconciliation | Outcome is unknown (e.g., timeout or dropped connection) and current capabilities do not allow safe auto-resend; verify with the partner before acting |
| Retry exhausted / Failed | Retry count or time limit reached, or partner rejected / failed authentication; fix the cause before retrying manually |
| Cancelled | Intentionally closed by an administrator; no further automatic dispatch |

Click **Detail** to view the timeline of every attempt, call IDs, and the actions currently permitted. Manual retry, confirm succeeded, confirm not executed, and cancel are re-validated by the server and preserve the original delivery key; confirmation actions require a note for auditability.

## Inspecting Call Records and Common Issues

The module separates inbound and outbound call logs for independent tracking:

- **Open API Call Logs**: External systems calling you. Records the application, credential ID, endpoint, HTTP status, error code, duration, source IP, and trace ID (`X-Trace-Id`).
- **Third-party API Call Logs**: Your system calling external targets. Records the target name, business operation, HTTP method, status code, outcome category, failure reason, duration, and call ID.

When troubleshooting a delivery failure, grab the call ID from the delivery task detail and look it up in **Third-party API Call Logs** to see the exact network result. For open API issues, correlate the response's `X-Trace-Id` header across **Open API Call Logs** and server logs. For security, neither log stores authentication headers, request bodies, or response bodies.

### Pre-Launch Checklist

- The application starts cleanly and the **Third-party Integration** menu is visible in the admin UI.
- The test application has only the minimum required endpoints and data scopes granted.
- Credentials and outbound target secrets live in environment variables or a secret manager, with no plaintext in source control or logs.
- The separate OpenAPI document has been verified for authorized access, unauthorized rejection, and post-revocation failure.
- Test business operations enqueue delivery tasks that correlate with call records via call IDs.

### Quick Troubleshooting

| Symptom | Check First |
|---|---|
| Startup reports missing `UseIntegration()` | Verify `options.UseIntegration()` is called inside the `AddTenonAdmin` options callback |
| Open API returns `401` / `49001` | Check whether `X-Api-Key` is complete, the credential is expired or revoked, or the app is disabled |
| Open API returns `403` / `49002` | Check whether the normalized route is granted to the application |
| Open API returns `403` / `49003` | Check whether the endpoint's declared data scope is bound on the application |
| Open API returns `429` | Check the per-minute app rate limit (`49005`) or excessive auth failures from the source (`49006`) |
| Outbound outcome is `target_blocked` | Resolved IP was blocked; add the exact internal CIDR range to `TrustedCidrs` |
| Outbound outcome is `credential_missing` | Check that environment variables or your secret provider supply the target's `Secret` |
| Stuck in "Accepted, awaiting confirmation" | Check whether the partner supports status queries or whether the callback endpoint is granted and being invoked |
| Task enters "Needs reconciliation" | Verify actual execution with the partner, then select **Confirm Succeeded** or **Confirm Not Executed** in the detail view; do not create a duplicate task to bypass reconciliation |
