using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using SqlSugar;
using TenonAdmin.Core;
using TenonAdmin.Mcp;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Tests;

public class McpToolTests
{
    private static readonly McpToolContext Caller = new(10, false, ["GET:/api/v1/sys/log/op/page"]);
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    [Fact]
    public void DiagnosticTools_RegisterEachToolOnce()
    {
        var services = new ServiceCollection();
        DiagnosticTools.Register(services);
        DiagnosticTools.Register(services);
        Assert.Equal(6, services.Count(descriptor => descriptor.ServiceType == typeof(IMcpTool)));
    }

    [Fact]
    public async Task CurrentUser_ProjectsOnlyApprovedPermissionsAndActiveRoles()
    {
        const long bigId = 9_007_199_254_740_993;
        using var db = OpenDatabase();
        db.CodeFirst.InitTables<SysRole>();
        await db.Insertable(new SysRole[] { new() { Id = 11, Code = "diag" }, new() { Id = 12, Code = "disabled", Enabled = false } })
            .ExecuteCommandAsync();

        var profiles = new PersonalStub();
        var tool = new CurrentUserTool(profiles, new RbacStub(), new SqlSugarRepository<SysRole>(db));
        var currentCaller = Caller with { UserId = bigId };
        var result = JsonSerializer.SerializeToElement(await tool.ExecuteAsync(default, currentCaller, default), WebJson);

        Assert.Equal(bigId, profiles.RequestedId);
        Assert.Equal("9007199254740993", result.GetProperty("user").GetProperty("id").GetString());
        Assert.False(result.GetProperty("user").TryGetProperty("account", out _));
        Assert.False(result.GetProperty("user").TryGetProperty("phone", out _));
        Assert.Equal(11, Assert.Single(result.GetProperty("roles").EnumerateArray()).GetProperty("id").GetInt32());
        Assert.Equal("GET:/api/v1/sys/log/op/page", Assert.Single(result.GetProperty("permissions").EnumerateArray()).GetString());
    }

    [Theory]
    [InlineData("""{"roleId":9007199254740993}""")]
    [InlineData("""{"roleId":"9223372036854775808"}""")]
    [InlineData("""{"roleId":"0"}""")]
    [InlineData("""{"roleId":null}""")]
    [InlineData("""{"roleId":12,"roleId":13}""")]
    [InlineData("""{"roleId":12,"unknown":true}""")]
    [InlineData("null")]
    [InlineData("{}")]
    public async Task RoleInspection_RejectsMalformedArgumentsBeforeQuery(string json)
    {
        var insight = new InsightStub();
        var tool = new InspectRolePermissionsTool(insight, new TestScope());
        using var args = JsonDocument.Parse(json);
        var failure = await Assert.ThrowsAsync<AdminException>(() => tool.ExecuteAsync(args.RootElement, Caller, default));
        Assert.Equal(McpErrors.InvalidArguments, failure.Code);
        Assert.Null(insight.RequestedId);
    }

    [Fact]
    public async Task RoleInspection_HidesOutOfScopeUsersAndGlobalCounts()
    {
        var insight = new InsightStub
        {
            RoleTrace = new()
            {
                Role = new() { Id = 42, CustomOrgIds = [7, 8], Remark = "private-role-remark" },
                Holders = [new() { Id = 1, OrgId = 7 }, new() { Id = 2, OrgId = 8 }],
                TotalHolderCount = 50,
            },
        };
        var tool = new InspectRolePermissionsTool(insight, new TestScope
        {
            Current = DataScopeResult.Restricted([7], includeSelf: false, Caller.UserId),
        });
        using var args = JsonDocument.Parse("""{"roleId":"9007199254740993"}""");
        var result = JsonSerializer.SerializeToElement(await tool.ExecuteAsync(args.RootElement, Caller, default), WebJson);

        Assert.Equal(9_007_199_254_740_993L, insight.RequestedId);
        Assert.Equal(1, Assert.Single(result.GetProperty("holders").EnumerateArray()).GetProperty("id").GetInt32());
        Assert.Equal(7, Assert.Single(result.GetProperty("customOrgIds").EnumerateArray()).GetInt32());
        Assert.False(result.TryGetProperty("totalHolderCount", out _));
        Assert.False(result.GetProperty("role").TryGetProperty("remark", out _));
    }

    [Fact]
    public async Task UserInspection_ConsidersAllEnabledMenusForAPermissionAndChecksTargetScope()
    {
        const string permission = "GET:/api/v1/biz/report";
        using var db = OpenDatabase();
        db.CodeFirst.InitTables<SysMenu>();
        await db.Insertable(new SysMenu[]
        {
            new() { Id = 11, Permission = permission, Enabled = true },
            new() { Id = 12, Permission = permission, Enabled = true },
            new() { Id = 13, Permission = permission, Enabled = false },
        }).ExecuteCommandAsync();
        var insight = new InsightStub
        {
            UserTrace = new()
            {
                User = new() { Id = 25, OrgId = 7, Enabled = true },
                Roles = [new() { RoleId = 41, Enabled = true, GrantedMenuIds = [12] }],
                EffectiveMenuIds = [12],
            },
        };
        var scope = new TestScope { Current = DataScopeResult.Restricted([7], includeSelf: false, Caller.UserId) };
        var tool = new InspectUserPermissionsTool(insight, new SqlSugarRepository<SysMenu>(db), scope);
        using var args = JsonDocument.Parse("""{"userId":25,"permission":"GET:/api/v1/biz/report"}""");
        var result = JsonSerializer.SerializeToElement(await tool.ExecuteAsync(args.RootElement, Caller, default), WebJson);

        var target = result.GetProperty("target");
        Assert.True(target.GetProperty("hasPermission").GetBoolean());
        Assert.Equal(new[] { 11, 12 }, target.GetProperty("matchingMenuIds").EnumerateArray().Select(id => id.GetInt32()));
        Assert.Equal(41, Assert.Single(target.GetProperty("sourceRoleIds").EnumerateArray()).GetInt32());

        scope.Current = DataScopeResult.Restricted([8], includeSelf: false, Caller.UserId);
        var failure = await Assert.ThrowsAsync<AdminException>(() => tool.ExecuteAsync(args.RootElement, Caller, default));
        Assert.Equal(ErrorCode.OrgOutOfScope, failure.Code);
    }

    [Fact]
    public async Task ExceptionLogs_ReturnRouteTemplateAndSafeFieldsInBoundedTimeWindow()
    {
        var now = DateTimeOffset.Parse("2026-12-21T03:15:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var logs = new LogStub();
        var tool = new QueryExceptionLogsTool(logs, Routes(), new FixedTimeProvider(now), new TestScope());
        using var args = JsonDocument.Parse("""{"path":"/api/dev/jobs/{id}","lookbackHours":2,"limit":1}""");
        var result = JsonSerializer.SerializeToElement(await tool.ExecuteAsync(args.RootElement, Caller, default), WebJson);

        Assert.True(tool.RequiresSession);
        Assert.True(tool.RequiresUnrestrictedScope);
        Assert.NotNull(logs.ExceptionInput);
        Assert.InRange(logs.ExceptionInput.Size, 1, 50);
        Assert.Equal(now.UtcDateTime.AddHours(-2), logs.ExceptionInput.StartTime);
        Assert.Equal(now.UtcDateTime, logs.ExceptionInput.EndTime);
        Assert.Equal("/api/dev/jobs/", logs.ExceptionInput.Path);
        var item = Assert.Single(result.GetProperty("items").EnumerateArray());
        Assert.Equal("/api/dev/jobs/{id}", item.GetProperty("path").GetString());
        Assert.Equal("trace-id", item.GetProperty("traceId").GetString());
        Assert.Equal("System.InvalidOperationException", item.GetProperty("exceptionType").GetString());
        Assert.DoesNotContain("private", result.GetRawText());
    }

    [Theory]
    [InlineData("""{"limit":51}""")]
    [InlineData("""{"lookbackHours":169}""")]
    [InlineData("""{"path":"/api/dev/jobs/private-path-value"}""")]
    [InlineData("""{"success":"false"}""")]
    public async Task OperationLogs_RejectUnboundedOrRawPathInput(string json)
    {
        var logs = new LogStub();
        var tool = new QueryOperationLogsTool(logs, Routes(), TimeProvider.System, new TestScope());
        using var args = JsonDocument.Parse(json);
        var failure = await Assert.ThrowsAsync<AdminException>(() => tool.ExecuteAsync(args.RootElement, Caller, default));
        Assert.Equal(McpErrors.InvalidArguments, failure.Code);
        Assert.Null(logs.OperationInput);
    }

    [Fact]
    public async Task OperationLogs_RequireUnrestrictedScopeAndOmitRawParameters()
    {
        var logs = new LogStub();
        var scope = new TestScope { Current = DataScopeResult.Restricted([1], includeSelf: false, Caller.UserId) };
        var tool = new QueryOperationLogsTool(logs, Routes(), TimeProvider.System, scope);
        using var args = JsonDocument.Parse("""{"success":false}""");
        var failure = await Assert.ThrowsAsync<AdminException>(() => tool.ExecuteAsync(args.RootElement, Caller, default));
        Assert.Equal(ErrorCode.NoPermission, failure.Code);
        Assert.Null(logs.OperationInput);

        scope.Current = DataScopeResult.Unrestricted;
        var result = JsonSerializer.SerializeToElement(await tool.ExecuteAsync(args.RootElement, Caller, default), WebJson);
        Assert.NotNull(logs.OperationInput);
        Assert.False(logs.OperationInput.Success);
        var item = Assert.Single(result.GetProperty("items").EnumerateArray());
        Assert.Equal("/api/dev/jobs/{id}", item.GetProperty("path").GetString());
        Assert.Equal(13L, item.GetProperty("elapsedMs").GetInt64());
        Assert.DoesNotContain("private", result.GetRawText());
    }

    private static EndpointDataSource Routes() => new DefaultEndpointDataSource(
        new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse("/api/dev/jobs/{id}"), 0,
            new EndpointMetadataCollection(new HttpMethodMetadata(["POST"])), "test route"));

    private static SqlSugarClient OpenDatabase()
    {
        var database = new SqlSugarClient(new ConnectionConfig
        {
            DbType = DbType.Sqlite,
            ConnectionString = "Data Source=:memory:",
            InitKeyType = InitKeyType.Attribute,
            IsAutoCloseConnection = false,
        });
        database.Open();
        return database;
    }

    private sealed class TestScope : IDataScopeContext
    {
        public DataScopeResult Current { get; set; } = DataScopeResult.Unrestricted;
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class PersonalStub() : PersonalService(null!, null!, null!, null!)
    {
        public long? RequestedId { get; private set; }

        public override Task<UserProfile> GetProfileAsync(long userId)
        {
            RequestedId = userId;
            return Task.FromResult(new UserProfile
            {
                Id = userId, Account = "private-account", Phone = "private-phone", Name = "开发人员", IsSuperAdmin = false,
            });
        }
    }

    private sealed class RbacStub() : RbacService(null!, null!, null!, null!, null!, null!)
    {
        public override Task<IReadOnlyCollection<long>> GetUserRoleIdsAsync(long userId) =>
            Task.FromResult<IReadOnlyCollection<long>>([11, 12]);
    }

    private sealed class InsightStub : IPermissionInsightService
    {
        public long? RequestedId { get; private set; }
        public UserPermissionTrace UserTrace { get; init; } = new();
        public RolePermissionTrace RoleTrace { get; init; } = new();

        public Task<RolePermissionTrace> InspectRoleAsync(long roleId, CancellationToken cancellationToken)
        {
            RequestedId = roleId;
            return Task.FromResult(RoleTrace);
        }

        public Task<UserPermissionTrace> InspectUserAsync(long userId, CancellationToken cancellationToken)
        {
            RequestedId = userId;
            return Task.FromResult(UserTrace);
        }
        public Task<PermissionInsightOverview> GetOverviewAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<PagedList<InsightUserItem>> SearchUsersAsync(InsightUserQueryInput input, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<MenuPermissionTrace> InspectMenuAsync(long menuId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class LogStub() : LogService(null!, null!, null!, null!, null!, null!)
    {
        public ExceptionLogPageInput? ExceptionInput { get; private set; }
        public OpLogPageInput? OperationInput { get; private set; }

        public override Task<PagedList<SysExceptionLog>> PageExceptionAsync(ExceptionLogPageInput input)
        {
            ExceptionInput = input;
            var row = new SysExceptionLog
            {
                HttpMethod = "POST", Path = "/api/dev/jobs/private-path-value", TraceId = "trace-id",
                ExceptionType = "System.InvalidOperationException", Message = "private-message", StackTrace = "private-stack",
                UserAgent = "private-agent", Ip = "private-ip",
            };
            return Task.FromResult(new PagedList<SysExceptionLog> { Items = [row, row] });
        }

        public override Task<PagedList<SysOpLog>> PageOperationAsync(OpLogPageInput input)
        {
            OperationInput = input;
            return Task.FromResult(new PagedList<SysOpLog>
            {
                Items =
                [
                    new SysOpLog
                    {
                        HttpMethod = "POST", Path = "/api/dev/jobs/private-path-value", Title = "private-title",
                        ExceptionMessage = "private-exception", ParamJson = "private-parameters", ResultCode = 50000,
                        ElapsedMs = 13,
                    },
                ],
            });
        }
    }
}
