# 审批工作流

请假、费用报销、合同盖章等需要多人按规则确认的业务，可以通过审批工作流编排节点、审批人与流转条件。工作流以独立可选包 `TenonAdmin.Workflow` 提供，配套的流程设计器、审批中心和流程监控页面已内置在 Vue 与 React 前端模板中。

## 安装与启用

先查看[更新日志](/zh/changelog)确认版本，在后端项目中安装与 `TenonAdmin` 同版本的工作流包：

```bash
dotnet add package TenonAdmin
dotnet add package TenonAdmin.Workflow
```

在 `Program.cs` 中完成服务注册和程序集挂载：

```csharp
using TenonAdmin.AspNetCore;
using TenonAdmin.Workflow;

var builder = WebApplication.CreateBuilder(args);

// 1. 注册工作流服务（必须在 AddTenonAdmin 之前调用）
builder.Services.AddTenonAdminWorkflow(builder.Configuration);

// 2. 在 AddTenonAdmin 中启用工作流实体建表与路由发现
builder.Services.AddTenonAdmin(builder.Configuration, options =>
{
    options.ApplicationAssemblies.Add(typeof(Program).Assembly);
    options.UseWorkflow();
});

var app = builder.Build();
app.MapTenonAdmin();
app.Run();
```

`AddTenonAdminWorkflow` 必须在 `AddTenonAdmin` 之前调用，确保可替换扩展点按约定生效；`UseWorkflow()` 负责把工作流数据表纳入自动建表范围，并挂载工作流管理与审批接口。仓库中的 `backend/samples/MinimalHost` 已按此方式接入；如果使用独立项目模板，需要按上述步骤自行安装与注册。

**给角色授权**：普通员工在「角色管理」中需要分配「业务中心 → 审批中心」下的菜单及对应按钮权限（只给菜单不给按钮权限无法调用审批接口）；流程管理员则分配「系统 → 流程管理」下的流程定义、流程监控和长期委托权限。长期委托只对规则生效后新产生的待办有效，不会改派已存在的待办；已有待办可通过详情页的转办或委托处理。

## 设计并跑通一条审批

首次体验可以按[快速开始](/zh/guide/getting-started)启动 `MinimalHost` 和前端，使用 `superAdmin` 登录：

1. 进入「系统 → 流程管理 → 流程定义」，新建草稿并输入流程名称。打开流程设计器，在开始节点后添加一个审批节点，指定一个可登录的办理人（首次验证可直接选当前管理员）。
2. 保存并点击「发布」。只有已发布的流程定义才会出现在发起页。
3. 进入「业务中心 → 审批中心 → 发起流程」，选择刚发布的流程，填写表单内容并提交。
4. 进入「待我审批」打开待办并同意；随后在「我发起的」和「我已办的」查看审批结果与处理记录。管理员也可以在「系统 → 流程管理 → 流程监控」查看全局流转状态。

跑通单节点流程后，可以在设计器中继续配置内置表单、字段读写权限、条件分支、并行分支、抄送和长期委托。如果发起页找不到流程，先确认流程定义是否已发布；如果办理人看不到待办，检查对应账号的角色权限。

下图展示带条件分支的报销审批设计，点击图片可查看原图：

[![流程设计器：审批节点与条件分支](/screenshots/workflow-designer.png)](/screenshots/workflow-designer.png)

审批人在详情页可以核对申请表单内容与流转记录，再决定同意、拒绝、退回或转办：

[![审批详情与办理记录](/screenshots/workflow-approval.png)](/screenshots/workflow-approval.png)

## 在业务代码中发起审批并关联单据

除了让用户在「审批中心」直接填写内置表单发起，常见业务场景是在自己的业务模块（例如请假单、采购单）提交保存时，由后端代码发起审批并关联业务单据。

在业务服务中注入 `IWfInstanceService`，调用 `StartAsync` 即可发起流程：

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

        // 发起工作流，通过 BusinessKey 关联业务单据，VariablesJson 传入条件分支需要的摘要字段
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
                // 可选幂等键：避免网络超时重试时重复发起多条审批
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

`WfStartInput` 的核心字段说明如下：

| 字段 | 说明 |
|---|---|
| `DefinitionId` | 已发布的流程定义 ID |
| `BusinessKey` | 业务单据唯一键（例如 `leave:10086`），用于回调回写业务状态和在流程监控页精确检索 |
| `VariablesJson` | 发起摘要变量 JSON（如金额、天数、类型），供条件分支求值和审批列表展示 |
| `SelectedUserIdsByNode` | 可选；当流程节点配置了「发起人自选审批人」时，按节点 ID 传入所选用户 ID 列表 |
| `RequestId` | 可选幂等请求键（去空白后不超过 64 字符且不含换行）；相同请求重试时直接返回首次结果 |

`StartAsync` 返回的 `WfEngineResult` 包含新建的 `InstanceId`、`InstanceStatus`、`CreatedTaskId` 以及首节点办理人 `NewAssigneeUserIds`。如果需要在业务代码中支持发起人撤回或被退回后重新提交，同样可以通过 `IWfInstanceService.CancelAsync` 和 `ResubmitAsync` 完成。

## 审批结束后回写业务数据与自定义通知

工作流引擎的所有扩展点都通过依赖注入 `TryAdd` 注册。只要在 `AddTenonAdminWorkflow()` **之前**注册你自己的实现，框架就会自动接管。

### 1. 发起前校验与终态回写（替换 `IWorkflowFormBinder`）

默认实现是空操作 `NoOpWorkflowFormBinder`。实现 `IWorkflowFormBinder` 可以在流程发起前校验业务单据状态，并在流程审批通过、拒绝、撤销或被管理员终止时自动回写业务表：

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

在 `Program.cs` 中注册（务必放在 `AddTenonAdminWorkflow` 之前）：

```csharp
builder.Services.AddScoped<IWorkflowFormBinder, OrderWorkflowFormBinder>();
builder.Services.AddTenonAdminWorkflow(builder.Configuration);
```

### 2. 自定义审批通知（替换 `IWorkflowNotifier`）

框架默认通过 `WfDefaultNotifier` 推送站内实时通知。如果需要同步发送企业微信、钉钉、短信或邮件提醒，在 `AddTenonAdminWorkflow` 之前注册自定义 `IWorkflowNotifier`：

```csharp
using TenonAdmin.Workflow;

public class CustomWorkflowNotifier(IMessagePushService push) : IWorkflowNotifier
{
    public Task TaskAssignedAsync(
        WfNotifyContext ctx, IReadOnlyList<long> userIds, CancellationToken cancellationToken = default)
        => push.SendTodoAsync(userIds, $"您有新的待审批事项：{ctx.NodeName}", ctx.BusinessKey, cancellationToken);

    public Task InstanceCompletedAsync(
        WfNotifyContext ctx, CancellationToken cancellationToken = default)
        => push.SendResultAsync(ctx.StarterUserId, ctx.Status, ctx.BusinessKey, cancellationToken);

    public Task TaskUrgedAsync(
        WfNotifyContext ctx, long taskId, long? fromUserId,
        IReadOnlyList<long> toUserIds, CancellationToken cancellationToken = default)
        => push.SendUrgeAsync(toUserIds, ctx.NodeName, ctx.BusinessKey, cancellationToken);
}
```

`IWorkflowNotifier` 还提供了带默认空实现的 `TaskRecalledAsync`（拿回待办后通知原办理人）和 `TaskSignChangedAsync`（加签或减签后通知相关办理人），按需重写即可。

### 3. 接入外部消息投递（替换 `IWfOutboxTransport`）

工作流内置的发件箱通道默认是 `NoOpWfOutboxTransport`，调用后会直接返回失败。如果流程需要向外部 HTTP 服务或消息队列可靠发送事件，须在 `AddTenonAdminWorkflow` 之前注册自己的 `IWfOutboxTransport` 实现：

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
                : WfOutboxDispatchResult.RetryableFailure((int)resp.StatusCode, "外部服务暂不可用");
        }
        catch (HttpRequestException ex)
        {
            return WfOutboxDispatchResult.RetryableFailure(summary: ex.Message);
        }
    }
}
```

`DispatchAsync` 在数据库事务之外执行，禁止在实现内直接操作工作流表或推进审批节点。返回结果支持三种工厂方法：`Succeeded`（成功）、`RetryableFailure`（可重试失败，可指定 `retryAfter`）和 `TerminalFailure`（不可重试的终态失败）。

## 运维监控与能力边界

### 理解「流程阻断」与运行时状态判断

审批实例未结束时，状态值都是 `Status = 1`（`WfInstanceStatus.Running`），但这并不代表当前一定有普通审批人可以处理的待办。常见有两种特殊情况：

- **退回发起人**（`returnedToStarter = true`）：流程被退回给申请人，等待申请人修改表单后重新提交，此时流程尚未结束，因此 `status` 仍是 `1`。
- **流程阻断**（`blockedNodeIds` 非空）：流程执行到某个节点后停了下来，但该节点**没有生成任何可供办理的待办任务**。典型原因包括：审批节点按规则找不到符合条件的办理人（例如部门负责人未配置），或者 Webhook、AI 决策等异步节点正在等待后台任务执行完成。

当存在并行分支时，可能一条分支已经阻断，另一条分支仍有正常待办（`hasPendingTask = true`），即「部分阻断」。自行对接前端或统计看板时，请按下面顺序判断状态，与内置 Vue、React 页面保持一致：

| 顺序 | 判断条件 | 含义 | 内置界面显示 |
|---|---|---|---|
| 1 | `returnedToStarter = true` | 已退回给发起人，等待修改后重提 | 退回发起人 |
| 2 | `returnedToStarter = false`、`status = 1`、`blockedNodeIds` 非空、`hasPendingTask = true` | 部分阻断：有分支停在无待办节点，但其他分支仍有待办 | 审批中（有节点已阻断） |
| 3 | `returnedToStarter = false`、`status = 1`、`blockedNodeIds` 非空、`hasPendingTask = false` | 完全阻断：当前没有任何可办理的待办，需管理员介入 | 已阻断 |
| 4 | 不符合前三项 | 直接按 `status` 展示（`1` 运行中、`2` 通过、`3` 拒绝、`4` 撤销、`5` 终止） | 审批中 / 已通过等 |

因为 `blockedNodeIds` 也包含正在等待异步执行的 Webhook 或 AI 决策节点，不能仅凭它非空就直接断定是审批人配置缺失。确认节点无法自动恢复或需要发起人修改重提时，管理员可在「流程监控」或实例详情页执行强制转办、跳过节点、强制退回或终止实例（已处于「退回发起人」等待重提态的实例仅允许终止）。

### 监控筛选与当前边界

- **监控接口筛选**：`GET /api/v1/workflow/instance/monitor` 支持按 `Status`、`DefinitionId`、`BusinessKey`（精确匹配）、`StarterUserId`、`ActorUserId`（匹配当前待办人或历史办理人）和 `CcUserId` 筛选。内置监控页面提供状态、业务键、发起人、办理人和抄送人筛选，`DefinitionId` 可直接通过接口传入。
- **状态筛查限制**：监控接口目前未单独提供「仅看阻断」「仅看部分阻断」或「仅看退回发起人」的查询参数。按 `Status = 1` 查询会返回所有未结束的实例；接入方可以在前端对当前页数据按上表分类展示，但不要把当前页过滤后的数量当作全局统计总数。
- **外部发件箱管理**：未注册真实 `IWfOutboxTransport` 时，外发消息会进入失败状态。失败记录的查询与重放目前仅提供后端 API，尚未提供完整的管理后台页面。
- **AI 决策节点**：目前仅作为旁路评估模式运行，后台会调用评估逻辑并记录审计结果，不会自动同意、拒绝或推进审批流转。
