using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.Workflow;

namespace TenonAdmin.Tests;

/// <summary>阻断和退回发起人要在详情和「我发起的」里能看出来。</summary>
public class WfRuntimePauseTests
{
    private const string Password = "Test@123456";

    [Fact]
    public async Task Missing_approver_is_blocked_on_detail_and_in_my_list()
    {
        using var f = new WorkflowAppFactory();
        var admin = await ClientFor(f, "superAdmin");
        await AddUser(admin, "wf-pause-block-starter");
        var definitionId = await Publish(admin, "阻断可见", LeaderModel());
        var starter = await ClientFor(f, "wf-pause-block-starter");

        var detailDef = await (await starter.GetAsync($"/api/v1/workflow/instance/startable/{definitionId}")).ReadEnvelope();
        Assert.True(detailDef.GetProperty("data").GetProperty("mayBlockWithoutApprover").GetBoolean());

        var start = await PostEnvelope(starter, "/api/v1/workflow/instance/start", new { definitionId });
        var instanceId = start.GetProperty("data").GetProperty("instanceId").GetInt64();
        var detail = await (await starter.GetAsync($"/api/v1/workflow/instance/{instanceId}")).ReadEnvelope();
        Assert.Equal(0, detail.GetProperty("code").GetInt32());
        var data = detail.GetProperty("data");
        Assert.Equal("leader", Assert.Single(data.GetProperty("blockedNodeIds").EnumerateArray()).GetString());
        Assert.Equal("leader", Assert.Single(data.GetProperty("currentNodeIds").EnumerateArray()).GetString());
        Assert.False(data.GetProperty("returnedToStarter").GetBoolean());
        Assert.False(data.GetProperty("hasPendingTask").GetBoolean());

        var mine = await (await starter.GetAsync("/api/v1/workflow/instance/page?Current=1&Size=20")).ReadEnvelope();
        var row = Assert.Single(mine.GetProperty("data").GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetInt64() == instanceId);
        Assert.Equal("leader", Assert.Single(row.GetProperty("blockedNodeIds").EnumerateArray()).GetString());
        Assert.False(row.GetProperty("returnedToStarter").GetBoolean());
    }

    [Fact]
    public async Task Blocked_instance_keeps_form_values_for_starter_and_admin()
    {
        using var f = new WorkflowAppFactory();
        var admin = await ClientFor(f, "superAdmin");
        await AddUser(admin, "wf-pause-form-starter");
        var definitionId = await Publish(admin, "阻断仍可见表单", BlockedFormModel());
        var starter = await ClientFor(f, "wf-pause-form-starter");

        var start = await PostEnvelope(starter, "/api/v1/workflow/instance/start", new
        {
            definitionId,
            variablesJson = """{"amount":8000,"reason":"差旅"}""",
        });
        Assert.Equal(0, start.GetProperty("code").GetInt32());
        var instanceId = start.GetProperty("data").GetProperty("instanceId").GetInt64();

        foreach (var client in new[] { starter, admin })
        {
            var detail = await (await client.GetAsync($"/api/v1/workflow/instance/{instanceId}")).ReadEnvelope();
            Assert.Equal(0, detail.GetProperty("code").GetInt32());
            var data = detail.GetProperty("data");
            Assert.Equal("leader", Assert.Single(data.GetProperty("blockedNodeIds").EnumerateArray()).GetString());
            Assert.False(data.GetProperty("hasPendingTask").GetBoolean());
            using var values = JsonDocument.Parse(data.GetProperty("variablesJson").GetString()!);
            Assert.Equal(8000, values.RootElement.GetProperty("amount").GetDecimal());
            Assert.Equal("差旅", values.RootElement.GetProperty("reason").GetString());
            Assert.Equal(2, data.GetProperty("model").GetProperty("formSchema").GetProperty("fields").GetArrayLength());
        }
    }

    [Fact]
    public async Task Return_to_the_starter_is_marked_on_detail_and_in_my_list()
    {
        using var f = new WorkflowAppFactory();
        var admin = await ClientFor(f, "superAdmin");
        await AddUser(admin, "wf-pause-return-starter");
        var approverId = await AddUser(admin, "wf-pause-return-approver");
        var definitionId = await Publish(admin, "退回发起人", ReturnToStartModel(approverId));
        var starter = await ClientFor(f, "wf-pause-return-starter");
        var approver = await ClientFor(f, "wf-pause-return-approver");

        var start = await PostEnvelope(starter, "/api/v1/workflow/instance/start", new { definitionId });
        var instanceId = start.GetProperty("data").GetProperty("instanceId").GetInt64();
        var taskId = start.GetProperty("data").GetProperty("createdTaskId").GetInt64();
        Assert.Equal(0, (await PostEnvelope(approver, "/api/v1/workflow/task/return", new { taskId, comment = "办理意见" })).GetProperty("code").GetInt32());

        var detail = await (await starter.GetAsync($"/api/v1/workflow/instance/{instanceId}")).ReadEnvelope();
        var data = detail.GetProperty("data");
        Assert.True(data.GetProperty("returnedToStarter").GetBoolean());
        Assert.Equal("start", Assert.Single(data.GetProperty("currentNodeIds").EnumerateArray()).GetString());
        Assert.Empty(data.GetProperty("blockedNodeIds").EnumerateArray());
        Assert.False(data.GetProperty("hasPendingTask").GetBoolean());

        var mine = await (await starter.GetAsync("/api/v1/workflow/instance/page?Current=1&Size=20")).ReadEnvelope();
        var row = Assert.Single(mine.GetProperty("data").GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetInt64() == instanceId);
        Assert.True(row.GetProperty("returnedToStarter").GetBoolean());
    }

    [Fact]
    public void Public_runtime_pause_handles_unsorted_events_non_start_return_and_parallel_tokens()
    {
        var model = new WfModel
        {
            Root = new WfNode
            {
                Id = "start",
                Type = WfNodeType.Start,
                Next = new WfNode
                {
                    Id = "node1",
                    Type = WfNodeType.Approval,
                    Name = "首节点审批",
                    Next = new WfNode { Id = "node2", Type = WfNodeType.Approval, Name = "复核" },
                },
            },
        };

        var singleRootToken = new[]
        {
            new WfToken { Id = 10, InstanceId = 1, NodeId = "node1", Status = WfTokenStatus.Active },
        };

        // 逆序传入事件仍按 (Sequence, CreateTime, Id) 判定最新生命周期事件。
        var descendingReturned = new[]
        {
            new WfHistory { Id = 3, Sequence = 3, EventType = WfHistoryEventType.TaskReturned },
            new WfHistory { Id = 2, Sequence = 2, EventType = WfHistoryEventType.InstanceResubmitted },
            new WfHistory { Id = 1, Sequence = 1, EventType = WfHistoryEventType.TaskReturned },
        };
        Assert.True(WfRuntimePause.CanWaitForResubmit(singleRootToken, hasOpenTask: false));
        Assert.False(WfRuntimePause.CanWaitForResubmit(singleRootToken, hasOpenTask: true));
        Assert.True(WfRuntimePause.IsReturnedAwaitingResubmit(descendingReturned, singleRootToken, hasOpenTask: false));
        Assert.False(WfRuntimePause.IsReturnedAwaitingResubmit(descendingReturned, singleRootToken, hasOpenTask: true));

        var returnedSnapshot = WfRuntimePause.Describe(model, singleRootToken, [], returnedAwaitingResubmit: true);
        Assert.True(returnedSnapshot.ReturnedToStarter);
        Assert.Empty(returnedSnapshot.BlockedNodeIds);
        Assert.False(returnedSnapshot.HasPendingTask);
        Assert.Equal(["node1"], returnedSnapshot.CurrentNodeIds);

        // 最新为 InstanceResubmitted 时不再判为退回等待重提,同节点无待办按阻断处理。
        var descendingResubmitted = new[]
        {
            new WfHistory { Id = 4, Sequence = 4, EventType = WfHistoryEventType.InstanceResubmitted },
            new WfHistory { Id = 3, Sequence = 3, EventType = WfHistoryEventType.TaskReturned },
        };
        Assert.False(WfRuntimePause.IsReturnedAwaitingResubmit(descendingResubmitted, singleRootToken, hasOpenTask: false));
        var blockedSnapshot = WfRuntimePause.Describe(model, singleRootToken, [], returnedAwaitingResubmit: false);
        Assert.False(blockedSnapshot.ReturnedToStarter);
        Assert.Equal(["node1"], blockedSnapshot.BlockedNodeIds);

        // 并行分叉存在 WaitingJoin 或子 token 时不可等待重提。
        var parallelTokens = new[]
        {
            new WfToken { Id = 10, InstanceId = 1, NodeId = "par", Status = WfTokenStatus.WaitingJoin, ForkId = 99 },
            new WfToken { Id = 11, InstanceId = 1, NodeId = "node1", Status = WfTokenStatus.Active, ParentTokenId = 10, ForkId = 99 },
        };
        Assert.False(WfRuntimePause.CanWaitForResubmit(parallelTokens, hasOpenTask: false));
        Assert.False(WfRuntimePause.IsReturnedAwaitingResubmit(descendingReturned, parallelTokens, hasOpenTask: false));
    }

    [Fact]
    public async Task Batch_pause_reader_projects_mixed_states_and_respects_org_data_scope()
    {
        using var f = new WorkflowAppFactory();
        var admin = await ClientFor(f, "superAdmin");
        await AddUser(admin, "wf-pause-batch-starter");
        var approverId = await AddUser(admin, "wf-pause-batch-approver");
        var secondId = await AddUser(admin, "wf-pause-batch-second");

        var pendingDefId = await Publish(admin, "批量对账-待办", ReturnToStartModel(approverId));
        var blockedDefId = await Publish(admin, "批量对账-阻断", LeaderModel());
        var twoStepDefId = await Publish(admin, "批量对账-非起点退回", TwoStepReturnToNode1Model(approverId, secondId));

        var starter = await ClientFor(f, "wf-pause-batch-starter");
        var approver = await ClientFor(f, "wf-pause-batch-approver");
        var second = await ClientFor(f, "wf-pause-batch-second");

        // 1. 待办运行中
        var pendingStart = await PostEnvelope(starter, "/api/v1/workflow/instance/start", new { definitionId = pendingDefId });
        var pendingId = pendingStart.GetProperty("data").GetProperty("instanceId").GetInt64();

        // 2. 阻断运行中
        var blockedStart = await PostEnvelope(starter, "/api/v1/workflow/instance/start", new { definitionId = blockedDefId });
        var blockedId = blockedStart.GetProperty("data").GetProperty("instanceId").GetInt64();

        // 3. 退回非起点审批节点(node1)等待重提
        var returnStart = await PostEnvelope(starter, "/api/v1/workflow/instance/start", new { definitionId = twoStepDefId });
        var returnedId = returnStart.GetProperty("data").GetProperty("instanceId").GetInt64();
        var step1Task = returnStart.GetProperty("data").GetProperty("createdTaskId").GetInt64();
        var step1Approve = await PostEnvelope(approver, "/api/v1/workflow/task/approve", new { taskId = step1Task });
        var step2Task = step1Approve.GetProperty("data").GetProperty("createdTaskId").GetInt64();
        Assert.Equal(0, (await PostEnvelope(second, "/api/v1/workflow/task/return",
            new { taskId = step2Task, comment = "退回首节点修改" })).GetProperty("code").GetInt32());

        // 4. 完结(已通过)
        var doneStart = await PostEnvelope(starter, "/api/v1/workflow/instance/start", new { definitionId = pendingDefId });
        var doneId = doneStart.GetProperty("data").GetProperty("instanceId").GetInt64();
        var doneTask = doneStart.GetProperty("data").GetProperty("createdTaskId").GetInt64();
        Assert.Equal(0, (await PostEnvelope(approver, "/api/v1/workflow/task/approve", new { taskId = doneTask }))
            .GetProperty("code").GetInt32());

        using (var scope = f.Services.CreateScope())
        {
            var reader = scope.ServiceProvider.GetRequiredService<IWfRuntimePauseReader>();
            var states = await reader.GetPauseStatesAsync([pendingId, blockedId, returnedId, doneId, pendingId, 0, -1, 999_999_999]);

            Assert.Equal(4, states.Count);

            var pending = states[pendingId];
            Assert.Equal(WfInstanceStatus.Running, pending.Status);
            Assert.True(pending.HasPendingTask);
            Assert.False(pending.ReturnedToStarter);
            Assert.Empty(pending.BlockedNodeIds);
            Assert.Equal(["approval"], pending.CurrentNodeIds);

            var blocked = states[blockedId];
            Assert.Equal(WfInstanceStatus.Running, blocked.Status);
            Assert.False(blocked.HasPendingTask);
            Assert.False(blocked.ReturnedToStarter);
            Assert.Equal(["leader"], blocked.BlockedNodeIds);
            Assert.Equal(["leader"], blocked.CurrentNodeIds);

            var returned = states[returnedId];
            Assert.Equal(WfInstanceStatus.Running, returned.Status);
            Assert.False(returned.HasPendingTask);
            Assert.True(returned.ReturnedToStarter);
            Assert.Empty(returned.BlockedNodeIds);
            Assert.Equal(["node1"], returned.CurrentNodeIds);

            var done = states[doneId];
            Assert.Equal(WfInstanceStatus.Approved, done.Status);
            Assert.False(done.HasPendingTask);
            Assert.False(done.ReturnedToStarter);
            Assert.Empty(done.BlockedNodeIds);
            Assert.Empty(done.CurrentNodeIds);
        }

        // 机构数据范围过滤:将 pendingId 移至其他机构并限定当前上下文只看机构 1 时,不应返回跨机构实例。
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
            await db.Updateable<WfInstance>()
                .SetColumns(i => new WfInstance { CreateOrgId = 999 })
                .Where(i => i.Id == pendingId)
                .ExecuteCommandAsync();

            var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
            var dataScope = scope.ServiceProvider.GetRequiredService<IDataScopeContext>();
            var previousHttpContext = accessor.HttpContext;
            var previousScope = dataScope.Current;
            try
            {
                accessor.HttpContext = new DefaultHttpContext();
                dataScope.Current = DataScopeResult.Restricted([1], includeSelf: false, userId: 0);
                var reader = scope.ServiceProvider.GetRequiredService<IWfRuntimePauseReader>();
                var scoped = await reader.GetPauseStatesAsync([pendingId, blockedId]);
                Assert.False(scoped.ContainsKey(pendingId));
                Assert.True(scoped.ContainsKey(blockedId));
            }
            finally
            {
                dataScope.Current = previousScope;
                accessor.HttpContext = previousHttpContext;
            }
        }
    }

    private static object TwoStepReturnToNode1Model(long firstUserId, long secondUserId) => new
    {
        version = 1,
        root = new
        {
            id = "start",
            type = "start",
            name = "发起",
            next = new
            {
                id = "node1",
                type = "approval",
                name = "初审",
                props = new
                {
                    assignee = new { provider = "user", @params = new Dictionary<string, object> { ["userIds"] = new[] { firstUserId } } },
                    mode = "any",
                },
                next = new
                {
                    id = "node2",
                    type = "approval",
                    name = "复核",
                    props = new
                    {
                        assignee = new { provider = "user", @params = new Dictionary<string, object> { ["userIds"] = new[] { secondUserId } } },
                        mode = "any",
                        returnPolicy = "prev",
                    },
                    next = (object?)null,
                },
            },
        },
    };

    private static object LeaderModel() => new
    {
        version = 1,
        root = new
        {
            id = "start", type = "start", name = "发起",
            next = new
            {
                id = "leader", type = "approval", name = "部门主管",
                props = new
                {
                    assignee = new { provider = "leader", @params = new { level = 1 } },
                    mode = "any",
                },
                next = (object?)null,
            },
        },
    };

    private static object BlockedFormModel() => new
    {
        version = 1,
        formSchema = new
        {
            version = 1,
            fields = new object[]
            {
                new { key = "amount", label = "金额", type = "money", required = true },
                new { key = "reason", label = "事由", type = "textarea", required = true },
            },
        },
        root = new
        {
            id = "start", type = "start", name = "发起",
            next = new
            {
                id = "leader", type = "approval", name = "直属主管V2",
                props = new
                {
                    assignee = new { provider = "leader", @params = new { level = 1 } },
                    mode = "any",
                    formPerms = new object[]
                    {
                        new { field = "amount", access = "hidden" },
                        new { field = "reason", access = "hidden" },
                    },
                },
                next = (object?)null,
            },
        },
    };

    private static object ReturnToStartModel(long approverId) => new
    {
        version = 1,
        root = new
        {
            id = "start", type = "start", name = "发起",
            next = new
            {
                id = "approval", type = "approval", name = "审批",
                props = new
                {
                    assignee = new { provider = "user", @params = new Dictionary<string, object> { ["userIds"] = new[] { approverId } } },
                    mode = "any",
                    returnPolicy = "prev",
                },
                next = (object?)null,
            },
        },
    };

    private static async Task<HttpClient> ClientFor(WorkflowAppFactory f, string account)
    {
        var client = f.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await client.LoginToken(account, Password));
        return client;
    }

    private static async Task<long> AddUser(HttpClient admin, string account)
    {
        var env = await PostEnvelope(admin, "/api/v1/sys/user", new
        {
            account, password = Password, name = account, enabled = true, orgId = 1, roleIds = new[] { 2L },
        });
        Assert.Equal(0, env.GetProperty("code").GetInt32());
        return env.GetProperty("data").GetProperty("id").GetInt64();
    }

    private static async Task<long> Publish(HttpClient admin, string name, object model)
    {
        var added = await PostEnvelope(admin, "/api/v1/workflow/definition/add", new { name, model });
        Assert.Equal(0, added.GetProperty("code").GetInt32());
        var id = added.GetProperty("data").GetInt64();
        Assert.Equal(0, (await PostEnvelope(admin, "/api/v1/workflow/definition/publish", new { id })).GetProperty("code").GetInt32());
        return id;
    }

    private static async Task<JsonElement> PostEnvelope(HttpClient client, string path, object body) =>
        await (await client.PostJson(path, body)).ReadEnvelope();
}
