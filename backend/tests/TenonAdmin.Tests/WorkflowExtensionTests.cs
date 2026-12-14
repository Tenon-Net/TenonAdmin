using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using TenonAdmin.SqlSugar;
using TenonAdmin.Workflow;

namespace TenonAdmin.Tests;

public class WorkflowExtensionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Outer_transaction_owns_start_and_completion_including_receipts_and_binders(bool complete)
    {
        using var app = Host();
        using var scope = app.Services.CreateScope();
        var (db, engine, start) = await Prepare(scope);
        var notifier = (Notifications)scope.ServiceProvider.GetRequiredService<IWorkflowNotifier>();
        db.Ado.BeginTran();
        var outer = db.Ado.Transaction;
        Assert.NotNull(outer);
        await db.Insertable(new BindingRow { Event = "consumer" }).ExecuteCommandAsync();
        var result = await engine.ExecuteAsync(start);
        Assert.Same(outer, db.Ado.Transaction);
        Assert.Equal(1, await db.Queryable<WfTask>().CountAsync());
        if (complete)
        {
            var done = await engine.ExecuteAsync(Approve(result));
            Assert.Equal(WfInstanceStatus.Approved, done.InstanceStatus);
            Assert.Same(outer, db.Ado.Transaction);
        }
        Assert.Equal(complete ? 2 : 1, await db.Queryable<WfOperationReceipt>().CountAsync());
        Assert.Equal(complete ? 4 : 2, await db.Queryable<BindingRow>().CountAsync());
        Assert.Equal(0, notifier.Calls);
        db.Ado.RollbackTran();
        Assert.False(await db.Queryable<BindingRow>().AnyAsync());
        Assert.False(await db.Queryable<WfInstance>().ClearFilter<IOrgScoped>().AnyAsync());
        Assert.False(await db.Queryable<WfTask>().AnyAsync());
        Assert.False(await db.Queryable<WfTaskActor>().AnyAsync());
        Assert.False(await db.Queryable<WfToken>().AnyAsync());
        Assert.False(await db.Queryable<WfHistory>().AnyAsync());
        Assert.False(await db.Queryable<WfHisTask>().AnyAsync());
        Assert.False(await db.Queryable<WfOperationReceipt>().AnyAsync());
    }

    [Fact]
    public async Task Outer_owner_also_receives_exceptions_and_retains_its_transaction()
    {
        using var app = Host("completed");
        using var scope = app.Services.CreateScope();
        var (db, engine, start) = await Prepare(scope);
        db.Ado.BeginTran();
        var outer = db.Ado.Transaction;
        var result = await engine.ExecuteAsync(start);
        await Assert.ThrowsAsync<BindingException>(() => engine.ExecuteAsync(Approve(result)));
        Assert.Same(outer, db.Ado.Transaction);
        Assert.True(await db.Queryable<BindingRow>().AnyAsync());
        db.Ado.RollbackTran();
        Assert.False(await db.Queryable<BindingRow>().AnyAsync());
    }

    [Fact]
    public async Task Matching_binders_receive_the_triggering_actor_comment_and_node_in_order()
    {
        using var app = Host();
        using var scope = app.Services.CreateScope();
        var (db, engine, start) = await Prepare(scope, secondNode: true);
        var first = await engine.ExecuteAsync(start);
        await engine.ExecuteAsync(Return(first));
        var again = await engine.ExecuteAsync(new ResubmitInstanceCmd
        {
            InstanceId = first.InstanceId, CallerUserId = 7, Comment = "重提",
        });
        var next = await engine.ExecuteAsync(Approve(again));
        await engine.ExecuteAsync(new CompleteTaskCmd
        {
            TaskId = next.CreatedTaskId!.Value, UserId = 22, Action = WfTaskAction.Reject, Comment = "不同意",
        });
        var other = await engine.ExecuteAsync(new StartInstanceCmd
        {
            DefinitionVersionId = start.DefinitionVersionId, StarterUserId = 7,
            BusinessKey = "b:2", VariablesJson = "{\"level\":2}",
        });
        await engine.ExecuteAsync(new CancelInstanceCmd { InstanceId = other.InstanceId, CallerUserId = 7, Comment = "撤回" });

        var rows = await db.Queryable<BindingRow>().OrderBy(r => r.Id).ToListAsync();
        Assert.Equal(new[] { "a:start", "a:return:start", "a:start", "a:resubmit", "a:approved", "a:completed", "b:start", "b:completed" },
            rows.Select(r => r.Event));
        Assert.All(rows, r => Assert.Equal(1234, r.DefinitionId));
        Assert.Equal((11L, "修改", "review"), (rows[1].Actor, rows[1].Comment, rows[1].Node));
        Assert.Equal((7L, "重提", "start"), (rows[3].Actor, rows[3].Comment, rows[3].Node));
        Assert.Equal((11L, "同意", "review"), (rows[4].Actor, rows[4].Comment, rows[4].Node));
        Assert.Equal((22L, "不同意", "final"), (rows[5].Actor, rows[5].Comment, rows[5].Node));
        Assert.Equal((7L, "撤回", "review"), (rows[7].Actor, rows[7].Comment, rows[7].Node));
        Assert.True(((Notifications)scope.ServiceProvider.GetRequiredService<IWorkflowNotifier>()).Calls > 0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Completion_preserves_the_final_approval_or_administrative_reason(bool terminate)
    {
        using var app = Host();
        using var scope = app.Services.CreateScope();
        var (db, engine, start) = await Prepare(scope);
        var first = await engine.ExecuteAsync(start);
        IWfCommand command = terminate
            ? new AdminTerminateCmd { InstanceId = first.InstanceId, AdminUserId = 42, Reason = "终止" }
            : Approve(first);
        await engine.ExecuteAsync(command);
        var row = Assert.Single(await db.Queryable<BindingRow>().Where(r => r.Event == "a:completed").ToListAsync());
        Assert.Equal(terminate ? 42L : 11L, row.Actor);
        Assert.Equal(terminate ? "终止" : "同意", row.Comment);
        Assert.Equal("review", row.Node);
    }

    [Theory]
    [InlineData("start")]
    [InlineData("return:start")]
    [InlineData("resubmit")]
    [InlineData("approved")]
    [InlineData("completed")]
    public async Task Later_matching_binder_failure_rolls_back_all_earlier_writes(string fail)
    {
        using var app = Host(fail);
        using var scope = app.Services.CreateScope();
        var (db, engine, start) = await Prepare(scope);
        IWfCommand cmd = start;
        if (fail != "start")
        {
            var first = await engine.ExecuteAsync(start);
            if (fail == "resubmit") await engine.ExecuteAsync(Return(first));
            cmd = fail switch
            {
                "return:start" => Return(first),
                "resubmit" => Resubmit(first),
                _ => Approve(first),
            };
        }

        var before = await Snapshot();
        await Assert.ThrowsAsync<BindingException>(() => engine.ExecuteAsync(cmd));
        Assert.Equal(before, await Snapshot());
        Assert.Null(db.Ado.Transaction);

        async Task<string> Snapshot() => System.Text.Json.JsonSerializer.Serialize(new
        {
            instances = await db.Queryable<WfInstance>().ClearFilter<IOrgScoped>().ToListAsync(),
            tasks = await db.Queryable<WfTask>().ToListAsync(),
            actors = await db.Queryable<WfTaskActor>().ToListAsync(),
            tokens = await db.Queryable<WfToken>().ToListAsync(),
            events = await db.Queryable<WfHistory>().CountAsync(),
            receipts = await db.Queryable<WfOperationReceipt>().CountAsync(),
            rows = await db.Queryable<BindingRow>().CountAsync(),
        });
    }

    [Fact]
    public async Task Provider_uses_instance_data_at_snapshot_cc_approval_and_resubmission()
    {
        using var app = Host();
        using var scope = app.Services.CreateScope();
        var (_, engine, start) = await Prepare(scope, withCc: true);
        var first = await engine.ExecuteAsync(start);
        Assert.Equal([11L], first.NewAssigneeUserIds);
        Assert.Equal([11L], first.NewCcUserIds);
        await engine.ExecuteAsync(Return(first));
        var second = await engine.ExecuteAsync(Resubmit(first));
        Assert.Equal([22L], second.NewAssigneeUserIds);
        var other = await engine.ExecuteAsync(new StartInstanceCmd
        {
            DefinitionVersionId = start.DefinitionVersionId, StarterUserId = 7, BusinessKey = "b:1", VariablesJson = start.VariablesJson,
        });
        Assert.Equal([33L], other.NewAssigneeUserIds);
        var calls = scope.ServiceProvider.GetRequiredService<List<ApproverResolveContext>>();
        Assert.Equal(new[] { "cc", "cc", "review", "cc", "cc", "review", "cc", "cc", "review" }, calls.Select(c => c.NodeId));
        Assert.All(calls.Take(6), c => Assert.Equal(first.InstanceId, c.InstanceId));
        Assert.All(calls.Skip(6), c => Assert.Equal(other.InstanceId, c.InstanceId));
    }

    private static CompleteTaskCmd Approve(WfEngineResult first) => new()
    {
        TaskId = first.CreatedTaskId!.Value, UserId = first.NewAssigneeUserIds.Single(), Action = WfTaskAction.Approve,
        Comment = "同意", RequestId = "approve",
    };

    private static ReturnTaskCmd Return(WfEngineResult first) => new()
    {
        TaskId = first.CreatedTaskId!.Value, UserId = 11, Comment = "修改", RequestId = "return",
    };

    private static ResubmitInstanceCmd Resubmit(WfEngineResult first) => new()
    {
        InstanceId = first.InstanceId, CallerUserId = 7, Comment = "重提", VariablesJson = "{\"level\":2}", RequestId = "resubmit",
    };

    private static WorkflowAppFactory Host(string? fail = null) => new()
    {
        Overrides = s =>
        {
            s.AddScoped<IWorkflowNotifier, Notifications>();
            s.AddScoped<IWorkflowFormBinder>(sp => new Binder(sp.GetRequiredService<ISqlSugarClient>(), "a"));
            s.AddScoped<IWorkflowFormBinder>(sp => new Binder(sp.GetRequiredService<ISqlSugarClient>(), "b"));
            if (fail != null)
                s.AddScoped<IWorkflowFormBinder>(sp => new Binder(sp.GetRequiredService<ISqlSugarClient>(), "a", fail));
            s.AddScoped<List<ApproverResolveContext>>();
            s.Insert(0, ServiceDescriptor.Scoped<IApproverProvider>(sp =>
                new Provider(ApproverProviderKeys.MultiLeader, sp.GetRequiredService<List<ApproverResolveContext>>())));
            s.AddScoped<IApproverProvider>(sp => new Provider("custom", sp.GetRequiredService<List<ApproverResolveContext>>()));
        },
    };

    private static async Task<(ISqlSugarClient, IWorkflowEngine, StartInstanceCmd)> Prepare(
        IServiceScope scope, bool secondNode = false, bool withCc = false)
    {
        var db = scope.ServiceProvider.GetRequiredService<ISqlSugarClient>();
        db.CodeFirst.InitTables<BindingRow>();
        var node = new WfNode
        {
            Id = "review", Type = WfNodeType.Approval,
            Props = new() { Assignee = new() { Provider = "custom" }, ReturnPolicy = WfReturnPolicy.Prev },
        };
        if (secondNode)
            node.Next = new() { Id = "final", Type = WfNodeType.Approval, Props = new() { Assignee = new() { Provider = "custom" } } };
        if (withCc)
            node = new() { Id = "cc", Type = WfNodeType.Cc, Props = new() { Assignee = new() { Provider = ApproverProviderKeys.MultiLeader } }, Next = node };
        var version = new WfDefinitionVersion
        {
            DefinitionId = 1234, Version = 1,
            ModelJson = WfModelJson.Serialize(new() { Root = new() { Id = "start", Type = WfNodeType.Start, Next = node } }),
        };
        await db.Insertable(version).ExecuteCommandAsync();
        return (db, scope.ServiceProvider.GetRequiredService<IWorkflowEngine>(), new()
        {
            DefinitionVersionId = version.Id, StarterUserId = 7, StarterOrgId = 1,
            BusinessKey = "a:1", VariablesJson = "{\"level\":1}", RequestId = "start",
        });
    }

    [SugarTable("test_wf_binding")]
    public class BindingRow : BaseEntity
    {
        public string Event { get; set; } = "";
        [SugarColumn(IsNullable = true)] public long? DefinitionId { get; set; }
        [SugarColumn(IsNullable = true)] public long? Actor { get; set; }
        [SugarColumn(IsNullable = true)] public string? Comment { get; set; }
        [SugarColumn(IsNullable = true)] public string? Node { get; set; }
    }

    private sealed class BindingException : Exception;

    private sealed class Binder(ISqlSugarClient db, string prefix, string? fail = null) : NoOpWorkflowFormBinder
    {
        public override bool CanHandle(WfFormBindContext context) => context.BusinessKey?.StartsWith(prefix + ":") == true;
        public override Task ValidateOnStartAsync(WfFormBindContext context, CancellationToken cancellationToken) => Write("start", context);
        public override Task OnInstanceCompletedAsync(WfFormBindContext context, CancellationToken cancellationToken) => Write("completed", context);
        public override Task OnTaskReturnedAsync(WfFormBindContext context, string targetNodeId, CancellationToken cancellationToken) => Write("return:" + targetNodeId, context);
        public override Task OnInstanceResubmittingAsync(WfFormBindContext context, CancellationToken cancellationToken) => Write("resubmit", context);
        public override Task OnNodeApprovedAsync(WfFormBindContext context, CancellationToken cancellationToken) => Write("approved", context);

        private async Task Write(string name, WfFormBindContext ctx)
        {
            await db.Insertable(new BindingRow
            {
                Event = prefix + ":" + name, DefinitionId = ctx.DefinitionId,
                Actor = ctx.ActorUserId, Comment = ctx.Comment, Node = ctx.NodeId,
            }).ExecuteCommandAsync();
            if (name == fail) throw new BindingException();
        }
    }

    private sealed class Provider(string key, List<ApproverResolveContext> calls) : IApproverProvider
    {
        public string Key => key;
        public Task<IReadOnlyList<long>> ResolveAsync(ApproverResolveContext context, CancellationToken cancellationToken)
        {
            calls.Add(context);
            long user = context.BusinessKey == "b:1" ? 33 : context.NodeId == "final" || context.VariablesJson == "{\"level\":2}" ? 22 : 11;
            return Task.FromResult<IReadOnlyList<long>>([user]);
        }
    }

    private sealed class Notifications : IWorkflowNotifier
    {
        public int Calls { get; private set; }
        public Task TaskAssignedAsync(WfNotifyContext ctx, IReadOnlyList<long> userIds, CancellationToken cancellationToken) { Calls++; return Task.CompletedTask; }
        public Task InstanceCompletedAsync(WfNotifyContext ctx, CancellationToken cancellationToken) { Calls++; return Task.CompletedTask; }
        public Task TaskUrgedAsync(WfNotifyContext ctx, long taskId, long? fromUserId, IReadOnlyList<long> toUserIds, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
