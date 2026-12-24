using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TenonAdmin.Core;
using TenonAdmin.SqlSugar;
using TenonAdmin.Workflow;

namespace TenonAdmin.Tests;

/// <summary>
/// 面向业务发起方的 <see cref="IWfPublishedDefinitionReader"/> 只读解析回归：
/// 覆盖无登录态初始化的全局共享定义在 <c>Self</c> 数据范围下可读、状态/软删过滤、多机构同名消歧以及管理端接口范围不被放宽。
/// </summary>
public class WfPublishedDefinitionReaderTests
{
    [Fact]
    public async Task Shared_definition_is_readable_under_self_scope_while_direct_repo_is_filtered()
    {
        using var factory = new WorkflowAppFactory();
        _ = factory.CreateClient();

        long sharedId;
        long sharedVersionId;
        using (var seedScope = factory.Services.CreateScope())
        {
            var (def, version) = await InsertDefinitionAsync(
                seedScope.ServiceProvider,
                name: "共享请假流程",
                status: WfDefinitionStatus.Published,
                currentVersion: 2,
                createOrgId: null,
                createUserId: null,
                formComponent: "forms/LeaveForm.vue");
            sharedId = def.Id;
            sharedVersionId = version.Id;
        }

        using var scope = factory.Services.CreateScope();
        using var scopeGuard = WithSelfScope(scope.ServiceProvider, 999);

        var repo = scope.ServiceProvider.GetRequiredService<IRepository<WfDefinition>>();
        Assert.Null(await repo.AsQueryable().Where(d => d.Id == sharedId).FirstAsync());

        var reader = scope.ServiceProvider.GetRequiredService<IWfPublishedDefinitionReader>();
        var byId = await reader.GetPublishedAsync(sharedId);
        Assert.NotNull(byId);
        Assert.Equal(sharedId, byId!.DefinitionId);
        Assert.Equal(sharedVersionId, byId.DefinitionVersionId);
        Assert.Equal("共享请假流程", byId.Name);
        Assert.Equal(2, byId.Version);
        Assert.Equal("forms/LeaveForm.vue", byId.FormComponent);
        Assert.Null(byId.CreateOrgId);
        Assert.Equal("start", byId.Model.Root.Id);

        var byName = await reader.GetPublishedByNameAsync("  共享请假流程  ");
        Assert.NotNull(byName);
        Assert.Equal(sharedId, byName!.DefinitionId);
        Assert.Equal(sharedVersionId, byName.DefinitionVersionId);

        // 管理端 IWfDefinitionService.GetAsync 仍受 IOrgScoped 约束，不会被只读解析放宽
        var definitionService = scope.ServiceProvider.GetRequiredService<IWfDefinitionService>();
        var ex = await Assert.ThrowsAsync<AdminException>(() => definitionService.GetAsync(sharedId));
        Assert.Equal(WorkflowErrorCode.DefinitionNotFound, (int)ex.Code);
    }

    [Fact]
    public async Task Returns_null_for_invalid_inputs_draft_disabled_deleted_and_missing_version()
    {
        using var factory = new WorkflowAppFactory();
        _ = factory.CreateClient();

        long draftId;
        long disabledId;
        long deletedId;
        long missingVersionId;
        using (var seedScope = factory.Services.CreateScope())
        {
            var sp = seedScope.ServiceProvider;
            (var draft, _) = await InsertDefinitionAsync(sp, "草稿流程", WfDefinitionStatus.Draft, 0, null, null);
            (var disabled, _) = await InsertDefinitionAsync(sp, "停用流程", WfDefinitionStatus.Disabled, 1, null, null);
            (var deleted, _) = await InsertDefinitionAsync(sp, "已删流程", WfDefinitionStatus.Published, 1, null, null, isDelete: true);
            (var missingVersion, _) = await InsertDefinitionAsync(sp, "缺快照流程", WfDefinitionStatus.Published, 1, null, null, createVersion: false);
            draftId = draft.Id;
            disabledId = disabled.Id;
            deletedId = deleted.Id;
            missingVersionId = missingVersion.Id;
        }

        using var scope = factory.Services.CreateScope();
        var reader = scope.ServiceProvider.GetRequiredService<IWfPublishedDefinitionReader>();

        Assert.Null(await reader.GetPublishedAsync(0));
        Assert.Null(await reader.GetPublishedAsync(-10));
        Assert.Null(await reader.GetPublishedAsync(999999999));
        Assert.Null(await reader.GetPublishedAsync(draftId));
        Assert.Null(await reader.GetPublishedAsync(disabledId));
        Assert.Null(await reader.GetPublishedAsync(deletedId));
        Assert.Null(await reader.GetPublishedAsync(missingVersionId));

        Assert.Null(await reader.GetPublishedByNameAsync(""));
        Assert.Null(await reader.GetPublishedByNameAsync("   "));
        Assert.Null(await reader.GetPublishedByNameAsync("不存在的流程"));
        Assert.Null(await reader.GetPublishedByNameAsync("草稿流程"));
        Assert.Null(await reader.GetPublishedByNameAsync("停用流程"));
        Assert.Null(await reader.GetPublishedByNameAsync("已删流程"));
        Assert.Null(await reader.GetPublishedByNameAsync("缺快照流程"));
    }

    [Fact]
    public async Task Org_owned_published_definition_respects_org_isolation_and_authorized_scopes()
    {
        using var factory = new WorkflowAppFactory();
        _ = factory.CreateClient();

        long orgOneDefId;
        long platformSharedDefId;
        using (var seedScope = factory.Services.CreateScope())
        {
            (var def, _) = await InsertDefinitionAsync(
                seedScope.ServiceProvider,
                name: "机构一报销",
                status: WfDefinitionStatus.Published,
                currentVersion: 1,
                createOrgId: 1,
                createUserId: 101);
            orgOneDefId = def.Id;

            (var platformShared, _) = await InsertDefinitionAsync(
                seedScope.ServiceProvider,
                name: "平台共享流程",
                status: WfDefinitionStatus.Published,
                currentVersion: 1,
                createOrgId: null,
                createUserId: 1);
            platformSharedDefId = platformShared.Id;
        }

        using var scope = factory.Services.CreateScope();
        var spRead = scope.ServiceProvider;

        // 机构 2 用户在 Self 或 Org(2) 范围下不得跨机构读取机构 1 定义，但仍可读取 CreateOrgId == null 的平台共享定义
        using (WithScope(spRead, DataScopeResult.Restricted([], includeSelf: true, userId: 202)))
        {
            var orgTwoReader = CreateReader(spRead, new StubCurrentUser(202, 2));
            Assert.Null(await orgTwoReader.GetPublishedAsync(orgOneDefId));
            Assert.Null(await orgTwoReader.GetPublishedByNameAsync("机构一报销"));

            Assert.Equal(platformSharedDefId, (await orgTwoReader.GetPublishedAsync(platformSharedDefId))?.DefinitionId);
            Assert.Equal(platformSharedDefId, (await orgTwoReader.GetPublishedByNameAsync("平台共享流程"))?.DefinitionId);
        }

        using (WithScope(spRead, DataScopeResult.Restricted([2], includeSelf: false, userId: 202)))
        {
            var orgTwoScopedReader = CreateReader(spRead, new StubCurrentUser(202, 2));
            Assert.Null(await orgTwoScopedReader.GetPublishedAsync(orgOneDefId));
            Assert.Null(await orgTwoScopedReader.GetPublishedByNameAsync("机构一报销"));
        }

        // 同机构（OrgId = 1）另一用户在 Self 范围下可读取本机构定义
        using (WithScope(spRead, DataScopeResult.Restricted([], includeSelf: true, userId: 102)))
        {
            var sameOrgReader = CreateReader(spRead, new StubCurrentUser(102, 1));
            Assert.Equal(orgOneDefId, (await sameOrgReader.GetPublishedAsync(orgOneDefId))?.DefinitionId);
            Assert.Equal(orgOneDefId, (await sameOrgReader.GetPublishedByNameAsync("机构一报销"))?.DefinitionId);
        }

        // 机构 2 用户的数据范围显式包含机构 1 时可读
        using (WithScope(spRead, DataScopeResult.Restricted([1, 2], includeSelf: false, userId: 202)))
        {
            var authorizedReader = CreateReader(spRead, new StubCurrentUser(202, 2));
            Assert.Equal(orgOneDefId, (await authorizedReader.GetPublishedAsync(orgOneDefId))?.DefinitionId);
            Assert.Equal(orgOneDefId, (await authorizedReader.GetPublishedByNameAsync("机构一报销"))?.DefinitionId);
        }
    }

    [Fact]
    public async Task Same_name_disambiguates_current_org_then_shared_and_throws_when_ambiguous()
    {
        using var factory = new WorkflowAppFactory();
        _ = factory.CreateClient();

        long org10WithSharedId;
        long sharedWithOrg10Id;
        long org10OnlyId;
        using (var seedScope = factory.Services.CreateScope())
        {
            var sp = seedScope.ServiceProvider;
            (var org10WithShared, _) = await InsertDefinitionAsync(sp, "采购审批", WfDefinitionStatus.Published, 1, 10, 101);
            (var sharedWithOrg10, _) = await InsertDefinitionAsync(sp, "采购审批", WfDefinitionStatus.Published, 1, null, null);
            org10WithSharedId = org10WithShared.Id;
            sharedWithOrg10Id = sharedWithOrg10.Id;

            (var org10Only, _) = await InsertDefinitionAsync(sp, "合同审批", WfDefinitionStatus.Published, 1, 10, 101);
            await InsertDefinitionAsync(sp, "合同审批", WfDefinitionStatus.Published, 1, 20, 201);
            org10OnlyId = org10Only.Id;

            await InsertDefinitionAsync(sp, "重复共享", WfDefinitionStatus.Published, 1, null, null);
            await InsertDefinitionAsync(sp, "重复共享", WfDefinitionStatus.Published, 1, null, null);
        }

        using var scope = factory.Services.CreateScope();
        var spRead = scope.ServiceProvider;

        using (WithScope(spRead, DataScopeResult.Restricted([], includeSelf: true, userId: 999)))
        {
            // 机构 10 + 全局共享：机构 10 取本机构，机构 20 取全局共享
            Assert.Equal(org10WithSharedId, (await CreateReader(spRead, new StubCurrentUser(1, 10)).GetPublishedByNameAsync("采购审批"))!.DefinitionId);
            Assert.Equal(sharedWithOrg10Id, (await CreateReader(spRead, new StubCurrentUser(2, 20)).GetPublishedByNameAsync("采购审批"))!.DefinitionId);

            // 机构 10 + 机构 20（无共享）：机构 10 命中本机构，机构 30 在 Self 范围下不可见（返回 null）
            Assert.Equal(org10OnlyId, (await CreateReader(spRead, new StubCurrentUser(1, 10)).GetPublishedByNameAsync("合同审批"))!.DefinitionId);
            Assert.Null(await CreateReader(spRead, new StubCurrentUser(3, 30)).GetPublishedByNameAsync("合同审批"));

            // 两条全局共享同名：抛 48056
            var exDupShared = await Assert.ThrowsAsync<AdminException>(() =>
                CreateReader(spRead, new StubCurrentUser(1, 10)).GetPublishedByNameAsync("重复共享"));
            Assert.Equal(WorkflowErrorCode.DefinitionNameAmbiguous, (int)exDupShared.Code);
        }

        // Unrestricted 范围下机构 10 + 机构 20 同名且无共享：机构 30 / 无机构无法唯一消歧，抛 48056
        using (WithScope(spRead, DataScopeResult.Unrestricted))
        {
            var exOrg30 = await Assert.ThrowsAsync<AdminException>(() =>
                CreateReader(spRead, new StubCurrentUser(3, 30)).GetPublishedByNameAsync("合同审批"));
            Assert.Equal(WorkflowErrorCode.DefinitionNameAmbiguous, (int)exOrg30.Code);
            var exNoOrg = await Assert.ThrowsAsync<AdminException>(() =>
                CreateReader(spRead, new StubCurrentUser(3, null)).GetPublishedByNameAsync("合同审批"));
            Assert.Equal(WorkflowErrorCode.DefinitionNameAmbiguous, (int)exNoOrg.Code);
        }
    }

    private static IDisposable WithSelfScope(IServiceProvider sp, long userId) =>
        WithScope(sp, DataScopeResult.Restricted([], includeSelf: true, userId: userId));

    private static IDisposable WithScope(IServiceProvider sp, DataScopeResult dataScope)
    {
        var accessor = sp.GetRequiredService<IHttpContextAccessor>();
        var previous = accessor.HttpContext;
        accessor.HttpContext = new DefaultHttpContext();
        sp.GetRequiredService<IDataScopeContext>().Current = dataScope;
        return new HttpContextReset(accessor, previous);
    }

    private sealed class HttpContextReset(IHttpContextAccessor accessor, HttpContext? previous) : IDisposable
    {
        public void Dispose() => accessor.HttpContext = previous;
    }

    private static WfDefinitionService CreateReader(IServiceProvider sp, ICurrentUser currentUser) =>
        new(
            sp.GetRequiredService<IRepository<WfDefinition>>(),
            sp.GetRequiredService<IRepository<WfDefinitionVersion>>(),
            sp.GetServices<IApproverProvider>(),
            sp.GetRequiredService<TimeProvider>(),
            currentUser);

    private static async Task<(WfDefinition Definition, WfDefinitionVersion Version)> InsertDefinitionAsync(
        IServiceProvider sp,
        string name,
        WfDefinitionStatus status,
        int currentVersion,
        long? createOrgId,
        long? createUserId,
        string? formComponent = null,
        bool isDelete = false,
        bool createVersion = true)
    {
        var db = sp.GetRequiredService<IRepository<WfDefinition>>().Db;
        var def = new WfDefinition
        {
            Name = name,
            Status = status,
            CurrentVersion = currentVersion,
            CreateOrgId = createOrgId,
            CreateUserId = createUserId,
            IsDelete = isDelete,
        };
        await db.Insertable(def).ExecuteCommandAsync();

        var version = new WfDefinitionVersion
        {
            DefinitionId = def.Id,
            Version = Math.Max(currentVersion, 1),
            ModelJson = WfModelJson.Serialize(new WfModel
            {
                Version = WfModelJson.CurrentVersion,
                FormComponent = formComponent,
                Root = new WfNode { Id = "start", Type = WfNodeType.Start, Name = "开始" },
            }),
        };
        if (createVersion)
            await db.Insertable(version).ExecuteCommandAsync();

        return (def, version);
    }

    private sealed class StubCurrentUser(long? userId, long? orgId) : ICurrentUser
    {
        public bool IsAuthenticated => UserId.HasValue;
        public long? UserId { get; } = userId;
        public string? SessionId => null;
        public bool IsSuperAdmin => false;
        public long? OrgId { get; } = orgId;
        public string? IpAddress => null;
        public string? UserAgent => null;
    }
}
