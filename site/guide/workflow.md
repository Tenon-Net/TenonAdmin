# Approval Workflows

Business processes that require rule-based multi-person confirmation—such as leave requests, expense claims, and contract sealing—can orchestrate nodes, assignees, and routing conditions with approval workflows. Delivered as the optional package `TenonAdmin.Workflow`, it comes with a workflow designer, approval center, and monitor pages built into both the Vue and React frontend templates.

## Installation and Setup

Check the [Changelog](/changelog) to confirm the release version, then install matching versions of `TenonAdmin` and the workflow package in your backend project:

```bash
dotnet add package TenonAdmin
dotnet add package TenonAdmin.Workflow
```

Register workflow services and mount the assembly in `Program.cs`:

```csharp
using TenonAdmin.AspNetCore;
using TenonAdmin.Workflow;

var builder = WebApplication.CreateBuilder(args);

// 1. Register workflow services (must be called before AddTenonAdmin)
builder.Services.AddTenonAdminWorkflow(builder.Configuration);

// 2. Enable workflow table creation and route discovery inside AddTenonAdmin
builder.Services.AddTenonAdmin(builder.Configuration, options =>
{
    options.ApplicationAssemblies.Add(typeof(Program).Assembly);
    options.UseWorkflow();
});

var app = builder.Build();
app.MapTenonAdmin();
app.Run();
```

`AddTenonAdminWorkflow` must be called before `AddTenonAdmin` so replaceable extension points resolve in the expected order. `UseWorkflow()` includes workflow tables in auto-table creation and mounts workflow management and approval endpoints. `backend/samples/MinimalHost` is already wired this way; if you use the standalone project template, install and register the package as shown above.

**Granting role permissions**: In **Role Management**, grant regular employees the menus and corresponding button permissions under **Business Center → Approval Center** (menu access alone does not authorize approval API calls). Grant workflow administrators workflow definition, workflow monitor, and long-term delegation permissions under **System → Workflow Management**. Long-term delegation applies only to tasks created after the rule takes effect and does not reassign existing pending tasks; existing tasks can be transferred or delegated from the task detail page.

## Designing and Running Your First Approval

For a first run, start `MinimalHost` and your frontend by following [Quick Start](/guide/getting-started), then sign in as `superAdmin`:

1. Go to **System → Workflow Management → Workflow Definitions**, create a draft, and give it a name. Open the workflow designer, add an approval node after the Start node, and assign an active user (for a first test, pick the current admin).
2. Save and click **Publish**. Only published definitions appear on the start page.
3. Go to **Business Center → Approval Center → Start Workflow**, select the published workflow, fill out the form, and submit.
4. Open the task under **My Pending Approvals** and approve it, then inspect the result and history under **My Requests** and **My Completed Tasks**. Administrators can also view global status under **System → Workflow Management → Workflow Monitor**.

Once the single-node flow works, expand it in the designer with built-in forms, field read/write permissions, conditional branches, parallel branches, CC, and long-term delegation. If a workflow does not appear on the start page, check that its definition is published; if an assignee cannot see a pending task, check their role permissions.

Below is an expense approval flow with conditional branches. Click the image to view full size:

[![Workflow designer: approval nodes and conditional branches](/screenshots/workflow-designer.png)](/screenshots/workflow-designer.png)

On the detail page, approvers can review the submitted form and history before choosing to approve, reject, return, or transfer:

[![Approval details and processing history](/screenshots/workflow-approval.png)](/screenshots/workflow-approval.png)

## Starting an Approval from Business Code

Besides letting users submit built-in forms directly from the Approval Center, business modules (such as leave requests or purchase orders) often start an approval from backend code when saving a record and link it to the business document.

Inject `IWfInstanceService` into your business service and call `StartAsync`:

```csharp
using System.Text.Json;
using TenonAdmin.Core;
using TenonAdmin.Workflow;

public class LeaveOrderService(
    IRepository<LeaveOrder> orders,
    IWfInstanceService wfInstances,
    ICurrentUser currentUser) : ILeaveOrderService
{
    public async Task<long> SubmitAsync(SubmitLeaveInput input, CancellationToken cancellationToken = default)
    {
        var order = new LeaveOrder
        {
            ApplicantId = currentUser.UserId,
            Days = input.Days,
            Reason = input.Reason,
            ApprovalStatus = "Pending",
        };
        await orders.InsertAsync(order);

        // Start the workflow, linking the document via BusinessKey and passing summary fields for conditional branches in VariablesJson
        var result = await wfInstances.StartAsync(
            new WfStartInput
            {
                DefinitionId = input.WorkflowDefinitionId,
                BusinessKey = $"leave:{order.Id}",
                VariablesJson = JsonSerializer.Serialize(new
                {
                    days = order.Days,
                    reason = order.Reason,
                }),
                // Optional idempotency key to prevent duplicate instances on network retries
                RequestId = input.RequestId,
            },
            starterUserId: currentUser.UserId,
            starterOrgId: currentUser.OrgId,
            cancellationToken: cancellationToken);

        order.WorkflowInstanceId = result.InstanceId;
        await orders.UpdateAsync(order);

        return result.InstanceId;
    }
}
```

Core fields of `WfStartInput`:

| Field | Description |
|---|---|
| `DefinitionId` | ID of the published workflow definition |
| `BusinessKey` | Unique key of the business document (e.g., `leave:10086`), used for status write-back and exact lookup in Workflow Monitor |
| `VariablesJson` | JSON summary variables (such as amount, days, type) used to evaluate conditional branches and display in approval lists |
| `SelectedUserIdsByNode` | Optional; maps node IDs to user ID lists when nodes are configured for "starter-selected approvers" |
| `RequestId` | Optional idempotency key (up to 64 trimmed characters, no line breaks); retries with the same key return the initial result |

`StartAsync` returns a `WfEngineResult` containing `InstanceId`, `InstanceStatus`, `CreatedTaskId`, and the first node's assignees (`NewAssigneeUserIds`). If your business code also needs starter cancellation or resubmission after a return, call `IWfInstanceService.CancelAsync` and `ResubmitAsync`.

## Updating Business Data on Completion and Customizing Notifications

Every extension point in the workflow engine is registered via DI `TryAdd`. Register your own implementation **before** `AddTenonAdminWorkflow()` and the framework picks it up automatically.

### 1. Pre-Start Validation and Terminal Write-Back (Replacing `IWorkflowFormBinder`)

The default implementation is a no-op (`NoOpWorkflowFormBinder`). Implementing `IWorkflowFormBinder` lets you validate business records before a workflow starts and automatically update business tables when an instance is approved, rejected, cancelled, or terminated by an administrator:

```csharp
using TenonAdmin.Core;
using TenonAdmin.Workflow;

public class OrderWorkflowFormBinder(IRepository<LeaveOrder> orders) : IWorkflowFormBinder
{
    public async Task ValidateOnStartAsync(
        WfFormBindContext context, CancellationToken cancellationToken = default)
    {
        if (context.BusinessKey is null || !context.BusinessKey.StartsWith("leave:"))
            return;

        var orderId = long.Parse(context.BusinessKey["leave:".Length..]);
        var order = await orders.GetByIdAsync(orderId);
        AdminException.ThrowIf(order is null, ErrorCode.NotFound);
    }

    public async Task OnInstanceCompletedAsync(
        WfFormBindContext context, CancellationToken cancellationToken = default)
    {
        if (context.BusinessKey is null || !context.BusinessKey.StartsWith("leave:"))
            return;

        var orderId = long.Parse(context.BusinessKey["leave:".Length..]);
        var order = await orders.GetByIdAsync(orderId);
        if (order is null) return;

        order.ApprovalStatus = context.Status switch
        {
            WfInstanceStatus.Approved => "Approved",
            WfInstanceStatus.Rejected => "Rejected",
            WfInstanceStatus.Cancelled => "Cancelled",
            WfInstanceStatus.Terminated => "Terminated",
            _ => order.ApprovalStatus,
        };
        await orders.UpdateAsync(order);
    }
}
```

Register it in `Program.cs` before `AddTenonAdminWorkflow`:

```csharp
builder.Services.AddScoped<IWorkflowFormBinder, OrderWorkflowFormBinder>();
builder.Services.AddTenonAdminWorkflow(builder.Configuration);
```

### 2. Custom Approval Notifications (Replacing `IWorkflowNotifier`)

By default, `WfDefaultNotifier` sends real-time in-app notices. To also push alerts via WeCom, DingTalk, SMS, or email, register a custom `IWorkflowNotifier` before `AddTenonAdminWorkflow`:

```csharp
using TenonAdmin.Workflow;

public class CustomWorkflowNotifier(IMessagePushService push) : IWorkflowNotifier
{
    public Task TaskAssignedAsync(
        WfNotifyContext ctx, IReadOnlyList<long> userIds, CancellationToken cancellationToken = default)
        => push.SendTodoAsync(userIds, $"New approval task: {ctx.NodeName}", ctx.BusinessKey, cancellationToken);

    public Task InstanceCompletedAsync(
        WfNotifyContext ctx, CancellationToken cancellationToken = default)
        => push.SendResultAsync(ctx.StarterUserId, ctx.Status, ctx.BusinessKey, cancellationToken);

    public Task TaskUrgedAsync(
        WfNotifyContext ctx, long taskId, long? fromUserId,
        IReadOnlyList<long> toUserIds, CancellationToken cancellationToken = default)
        => push.SendUrgeAsync(toUserIds, ctx.NodeName, ctx.BusinessKey, cancellationToken);
}
```

`IWorkflowNotifier` also provides default no-op methods `TaskRecalledAsync` (notifying original assignees when a task is recalled) and `TaskSignChangedAsync` (notifying affected assignees after add-sign or remove-sign), which you can override as needed.

### 3. External Message Delivery (Replacing `IWfOutboxTransport`)

The workflow module's default outbox transport is `NoOpWfOutboxTransport`, which fails immediately when invoked. To reliably deliver workflow events to an external HTTP endpoint or message queue, register your own `IWfOutboxTransport` before `AddTenonAdminWorkflow`:

```csharp
using TenonAdmin.Workflow;

public class HttpWorkflowOutboxTransport(HttpClient http) : IWfOutboxTransport
{
    public async Task<WfOutboxDispatchResult> DispatchAsync(
        WfOutboxMessage message, CancellationToken cancellationToken)
    {
        try
        {
            using var resp = await http.PostAsync(
                "https://partner.example.com/workflow-events",
                new StringContent(message.PayloadJson ?? "{}"),
                cancellationToken);

            return resp.IsSuccessStatusCode
                ? WfOutboxDispatchResult.Succeeded($"HTTP {(int)resp.StatusCode}")
                : WfOutboxDispatchResult.RetryableFailure((int)resp.StatusCode, "External service temporarily unavailable");
        }
        catch (HttpRequestException ex)
        {
            return WfOutboxDispatchResult.RetryableFailure(summary: ex.Message);
        }
    }
}
```

`DispatchAsync` executes outside the database transaction; do not directly mutate workflow tables or advance approval nodes inside it. Results support three factory methods: `Succeeded`, `RetryableFailure` (with optional `retryAfter`), and `TerminalFailure` (non-retryable terminal failure).

## Operations Monitoring and Current Boundaries

### Understanding "Blocked Workflows" and Runtime Status Evaluation

Any non-terminal workflow instance has `Status = 1` (`WfInstanceStatus.Running`), which does not guarantee that a regular approver currently has an actionable pending task. Two special cases exist:

- **Returned to starter** (`returnedToStarter = true`): The workflow was returned to the applicant to edit and resubmit; because it has not ended, `status` remains `1`.
- **Blocked** (`blockedNodeIds` non-empty): Execution paused at a node that **did not produce any pending task**. Common causes include an approval node resolving to no eligible assignee (such as an unset department head), or an asynchronous Webhook or AI Decision node waiting for background execution to complete.

With parallel branches, one branch may be blocked while another still has active pending tasks (`hasPendingTask = true`), known as "partially blocked." When building custom frontends or dashboards, evaluate status in this exact order to match the built-in Vue and React UIs:

| Order | Condition | Meaning | Built-in UI Label |
|---|---|---|---|
| 1 | `returnedToStarter = true` | Returned to the starter, awaiting edits and resubmission | Returned to starter |
| 2 | `returnedToStarter = false`, `status = 1`, non-empty `blockedNodeIds`, `hasPendingTask = true` | Partially blocked: a branch is paused with no pending task while another branch still has one | Running (node blocked) |
| 3 | `returnedToStarter = false`, `status = 1`, non-empty `blockedNodeIds`, `hasPendingTask = false` | Fully blocked: no actionable pending task exists; admin intervention required | Blocked |
| 4 | None of the above | Display directly by `status` (`1` Running, `2` Approved, `3` Rejected, `4` Cancelled, `5` Terminated) | Running / Approved, etc. |

Because `blockedNodeIds` also includes Webhook or AI Decision nodes waiting for asynchronous completion, do not treat a non-empty list as definitive proof of a missing approver. When a node cannot recover on its own or the applicant needs to edit and resubmit, an administrator can force-transfer, skip the node, force-return, or terminate the instance in **Workflow Monitor** or the instance detail page (instances already in the **Returned to starter** state only allow termination).

### Monitor Filters and Current Boundaries

- **Monitor endpoint filters**: `GET /api/v1/workflow/instance/monitor` supports `Status`, `DefinitionId`, `BusinessKey` (exact match), `StarterUserId`, `ActorUserId` (matches current pending or historical actors), and `CcUserId`. Built-in monitor pages expose status, business key, starter, actor, and CC filters; `DefinitionId` can be passed directly via the API.
- **Derived-state filtering limits**: The monitor endpoint does not currently provide dedicated query parameters for "blocked only," "partially blocked only," or "returned to starter only." Querying `Status = 1` returns all non-terminal instances; clients may classify the current page using the table above, but must not treat the client-filtered page count as a global total.
- **External outbox management**: Without a real `IWfOutboxTransport` registered, outgoing messages enter a failed state. Listing and replaying failed records are currently available via backend APIs only, with no full admin UI page yet.
- **AI Decision nodes**: Currently operate in shadow evaluation mode only. Background evaluation runs and records audit results without automatically approving, rejecting, or advancing the workflow.
