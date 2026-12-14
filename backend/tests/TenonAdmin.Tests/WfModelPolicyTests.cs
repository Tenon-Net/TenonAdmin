using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.Workflow;

namespace TenonAdmin.Tests;

public class WfModelPolicyTests
{
    private const string InstancePath = "/api/v1/workflow/instance";
    private const string TaskPath = "/api/v1/workflow/task";
    private const string Password = "Test@123456";

    [Fact]
    public void Models_without_action_policy_properties_keep_all_actions_enabled()
    {
        var model = WfModelJson.Deserialize("""{"version":1,"root":{"id":"start","type":"start"}}""");

        Assert.NotNull(model);
        Assert.True(model.AllowStandaloneStart);
        Assert.True(model.AllowTransfer);
        Assert.True(model.AllowDelegate);
        Assert.True(model.AllowReturn);
        Assert.True(model.AllowDirectResubmit);
        Assert.True(model.AllowCancel);
    }

    [Fact]
    public async Task Disabled_actions_are_rejected_through_http_and_engine_but_internal_start_still_works()
    {
        using var factory = new WorkflowAppFactory();
        using var admin = await ClientFor(factory, "superAdmin");
        var starterId = await AddUser(admin, "policy-starter");
        var approverId = await AddUser(admin, "policy-approver");
        using var starter = await ClientFor(factory, "policy-starter");
        using var approver = await ClientFor(factory, "policy-approver");

        var definitionId = await Publish(admin, "受控流程", approverId, new
        {
            allowStandaloneStart = false,
            allowTransfer = false,
            allowDelegate = false,
            allowReturn = false,
            allowDirectResubmit = false,
            allowCancel = false,
        });
        var standaloneId = await Publish(admin, "通用流程", approverId, new { });
        var startable = await Get(starter, $"{InstancePath}/startable");
        AssertOk(startable);
        var startableIds = startable.GetProperty("data").EnumerateArray()
            .Select(item => item.GetProperty("id").GetInt64()).ToList();
        Assert.Contains(standaloneId, startableIds);
        Assert.DoesNotContain(definitionId, startableIds);
        AssertDisabled(await Get(starter, $"{InstancePath}/startable/{definitionId}"), WorkflowErrorCode.StandaloneStartNotAllowed);
        AssertDisabled(await Post(starter, $"{InstancePath}/start", new { definitionId }), WorkflowErrorCode.StandaloneStartNotAllowed);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        var versionId = await db.Queryable<WfDefinitionVersion>()
            .Where(v => v.DefinitionId == definitionId)
            .Select(v => v.Id)
            .FirstAsync();
        var engine = scope.ServiceProvider.GetRequiredService<IWorkflowEngine>();
        var started = await engine.ExecuteAsync(new StartInstanceCmd
        {
            DefinitionVersionId = versionId,
            StarterUserId = starterId,
        });
        Assert.Equal(WfInstanceStatus.Running, started.InstanceStatus);
        var instanceId = started.InstanceId;
        var taskId = Assert.IsType<long>(started.CreatedTaskId);
        var detail = await Get(approver, $"{InstancePath}/{instanceId}");
        AssertOk(detail);
        var model = detail.GetProperty("data").GetProperty("model");
        var fields = new[]
        {
            "allowStandaloneStart", "allowTransfer", "allowDelegate", "allowReturn", "allowDirectResubmit", "allowCancel",
        };
        foreach (var field in fields)
            Assert.False(model.GetProperty(field).GetBoolean());

        var taskActions = new (string Route, int Code, IWfCommand Command)[]
        {
            ("transfer", WorkflowErrorCode.TransferNotAllowed,
                new TransferTaskCmd { TaskId = taskId, UserId = approverId, ToUserId = starterId }),
            ("delegate", WorkflowErrorCode.DelegateNotAllowed,
                new DelegateTaskCmd { TaskId = taskId, UserId = approverId, ToUserId = starterId }),
            ("return", WorkflowErrorCode.ReturnNotAllowed,
                new ReturnTaskCmd { TaskId = taskId, UserId = approverId, Comment = "需要调整" }),
        };
        foreach (var (route, code, command) in taskActions)
        {
            AssertDisabled(await Post(approver, $"{TaskPath}/{route}", new
            {
                taskId, toUserId = starterId, comment = "需要调整",
            }), code);
            await AssertDisabled(engine, command, code);
        }

        AssertDisabled(await Post(starter, $"{InstancePath}/cancel", new { instanceId }), WorkflowErrorCode.CancelNotAllowed);
        await AssertDisabled(engine, new CancelInstanceCmd
        {
            InstanceId = instanceId,
            CallerUserId = starterId,
        }, WorkflowErrorCode.CancelNotAllowed);

        Assert.False(await db.Queryable<WfHisTask>().AnyAsync(row => row.InstanceId == instanceId));
        var approved = await Post(approver, $"{TaskPath}/approve", new { taskId });
        AssertOk(approved);
        Assert.Equal((int)WfInstanceStatus.Approved, approved.GetProperty("data").GetProperty("instanceStatus").GetInt32());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Resubmit_uses_the_published_model_policy_for_a_returned_instance(bool allowed)
    {
        using var factory = new WorkflowAppFactory();
        using var admin = await ClientFor(factory, "superAdmin");
        var starterId = await AddUser(admin, "policy-resubmit-starter");
        var approverId = await AddUser(admin, "policy-resubmit-approver");
        using var starter = await ClientFor(factory, "policy-resubmit-starter");
        using var approver = await ClientFor(factory, "policy-resubmit-approver");

        var definitionId = await Publish(admin, "重提流程", approverId,
            allowed ? new { } : (object)new { allowDirectResubmit = false });
        var started = await Post(starter, $"{InstancePath}/start", new { definitionId });
        AssertOk(started);
        var instanceId = started.GetProperty("data").GetProperty("instanceId").GetInt64();
        var taskId = started.GetProperty("data").GetProperty("createdTaskId").GetInt64();
        AssertOk(await Post(approver, $"{TaskPath}/return", new { taskId, comment = "补充资料" }));

        var resubmitted = await Post(starter, $"{InstancePath}/resubmit", new { instanceId });
        if (allowed)
        {
            AssertOk(resubmitted);
            Assert.NotEqual(taskId, resubmitted.GetProperty("data").GetProperty("createdTaskId").GetInt64());
            return;
        }

        AssertDisabled(resubmitted, WorkflowErrorCode.ResubmitNotAllowed);
        using var scope = factory.Services.CreateScope();
        var engine = scope.ServiceProvider.GetRequiredService<IWorkflowEngine>();
        await AssertDisabled(engine, new ResubmitInstanceCmd
        {
            InstanceId = instanceId,
            CallerUserId = starterId,
        }, WorkflowErrorCode.ResubmitNotAllowed);
        var detail = await Get(starter, $"{InstancePath}/{instanceId}");
        AssertOk(detail);
        Assert.True(detail.GetProperty("data").GetProperty("returnedToStarter").GetBoolean());
    }

    [Fact]
    public async Task Read_policies_add_detail_and_history_access_only_for_authorized_business_viewers()
    {
        var grantingPolicy = new BusinessReadPolicy();
        using var factory = new WorkflowAppFactory
        {
            Overrides = services =>
            {
                services.AddScoped<IWorkflowInstanceReadPolicy, DenyingReadPolicy>();
                services.AddSingleton<IWorkflowInstanceReadPolicy>(grantingPolicy);
            },
        };
        using var admin = await ClientFor(factory, "superAdmin");
        await AddUser(admin, "policy-read-starter");
        var approverId = await AddUser(admin, "policy-read-approver");
        grantingPolicy.ReaderId = await AddUser(admin, "policy-business-reader");
        await AddUser(admin, "policy-unrelated-reader");
        using var starter = await ClientFor(factory, "policy-read-starter");
        using var reader = await ClientFor(factory, "policy-business-reader");
        using var unrelated = await ClientFor(factory, "policy-unrelated-reader");
        var definitionId = await Publish(admin, "只读策略流程", approverId, new { });
        var started = await Post(starter, $"{InstancePath}/start", new { definitionId, businessKey = "business:42" });
        AssertOk(started);
        var instanceId = started.GetProperty("data").GetProperty("instanceId").GetInt64();
        var taskId = started.GetProperty("data").GetProperty("createdTaskId").GetInt64();

        AssertOk(await Get(starter, $"{InstancePath}/{instanceId}"));
        Assert.Equal(0, grantingPolicy.Calls);
        var detail = await Get(reader, $"{InstancePath}/{instanceId}");
        AssertOk(detail);
        Assert.Equal("business:42", detail.GetProperty("data").GetProperty("businessKey").GetString());
        Assert.Empty(detail.GetProperty("data").GetProperty("myPendingTasks").EnumerateArray());
        AssertOk(await Get(reader, $"{InstancePath}/history/{instanceId}"));
        Assert.Equal(2, grantingPolicy.Calls);

        AssertCode(await Get(unrelated, $"{InstancePath}/{instanceId}"), WorkflowErrorCode.InstanceAccessDenied);
        AssertCode(await Get(unrelated, $"{InstancePath}/history/{instanceId}"), WorkflowErrorCode.InstanceAccessDenied);
        AssertCode(await Get(reader, $"{InstancePath}/ai-decisions/{instanceId}"), WorkflowErrorCode.InstanceAccessDenied);
        AssertCode(await Post(reader, $"{TaskPath}/approve", new { taskId }), WorkflowErrorCode.TaskConflict);
        AssertCode(await Post(reader, $"{InstancePath}/cancel", new { instanceId }), WorkflowErrorCode.CancelNotAllowed);
    }

    private static async Task AssertDisabled(IWorkflowEngine engine, IWfCommand command, int code)
    {
        var error = await Assert.ThrowsAsync<AdminException>(() => engine.ExecuteAsync(command));
        Assert.Equal(code, (int)error.Code);
        Assert.Equal("modelDisabled", error.Args?["reason"]);
    }

    private static void AssertDisabled(JsonElement result, int code)
    {
        AssertCode(result, code);
        Assert.Equal("modelDisabled", result.GetProperty("args").GetProperty("reason").GetString());
    }

    private static void AssertOk(JsonElement result) => AssertCode(result, 0);

    private static void AssertCode(JsonElement result, int code) =>
        Assert.True(result.GetProperty("code").GetInt32() == code, result.GetRawText());

    private static async Task<HttpClient> ClientFor(WorkflowAppFactory factory, string account)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await client.LoginToken(account, Password));
        return client;
    }

    private static async Task<long> AddUser(HttpClient admin, string account)
    {
        var result = await Post(admin, "/api/v1/sys/user", new
        {
            account, password = Password, name = account, enabled = true, orgId = 1, roleIds = new long[] { 2 },
        });
        AssertOk(result);
        return result.GetProperty("data").GetProperty("id").GetInt64();
    }

    private static async Task<long> Publish(HttpClient admin, string name, long approverId, object policy)
    {
        var model = JsonSerializer.SerializeToElement(policy).EnumerateObject()
            .ToDictionary(property => property.Name, property => (object)property.Value);
        model["root"] = new
        {
            id = "start", type = "start", name = "发起",
            next = new
            {
                id = "approval", type = "approval", name = "审批",
                props = new
                {
                    assignee = new { provider = "user", @params = new { userIds = new[] { approverId } } },
                    mode = "any",
                    returnPolicy = "prev",
                },
            },
        };
        var added = await Post(admin, "/api/v1/workflow/definition/add", new { name, model });
        AssertOk(added);
        var id = added.GetProperty("data").GetInt64();
        AssertOk(await Post(admin, "/api/v1/workflow/definition/publish", new { id }));
        return id;
    }

    private static async Task<JsonElement> Get(HttpClient client, string path) =>
        await (await client.GetAsync(path)).ReadEnvelope();

    private static async Task<JsonElement> Post(HttpClient client, string path, object body) =>
        await (await client.PostJson(path, body)).ReadEnvelope();

    private sealed class DenyingReadPolicy : IWorkflowInstanceReadPolicy
    {
        public Task<bool> CanReadAsync(WfInstance instance, long userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }

    private sealed class BusinessReadPolicy : IWorkflowInstanceReadPolicy
    {
        public long ReaderId { get; set; }
        public int Calls { get; private set; }

        public Task<bool> CanReadAsync(WfInstance instance, long userId, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(userId == ReaderId && instance.BusinessKey == "business:42");
        }
    }
}
