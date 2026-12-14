using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TenonAdmin.Core;
using TenonAdmin.Services;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Tests;

/// <summary>
/// 独立 Worker 的组合根(scheduling-ledger §10.2):装配得出调度器、WorkerId 守卫、租约参数守卫。
/// Worker 是「API 停了任务照跑」的官方配方。未显式 WorkerId 时与 API 共用文件锁抢号。
/// </summary>
public class WorkerSetupTests
{
    private static IConfiguration Config(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static Dictionary<string, string?> Baseline(string dbFile) => new()
    {
        ["TenonAdmin:Database:DbType"] = "Sqlite",
        ["TenonAdmin:Database:ConnectionString"] = $"Data Source={dbFile}",
        ["TenonAdmin:Database:EnableCodeFirst"] = "false",   // schema 归 API 侧所有
        ["TenonAdmin:Database:EnableSeed"] = "false",
        ["TenonAdmin:Id:WorkerId"] = "7",
    };

    /// <summary>照 samples/WorkerHost 的真实姿势装配:Generic Host + 一行 AddTenonAdminWorker。</summary>
    [Fact]
    public async Task Development_worker_host_resolves_the_scheduler_and_its_dependencies()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"tenon-worker-{Guid.NewGuid():N}.db");
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = Environments.Development,
        });
        var settings = Baseline(dbFile);
        settings["TenonAdmin:Jwt:ExpireMinutes"] = "45";
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddTenonAdminWorker(builder.Configuration);

        using var host = builder.Build();
        Assert.Null(host.Services.GetService<ITokenProvider>());
        Assert.Equal(45, host.Services.GetRequiredService<AdminJwtOptions>().ExpireMinutes);
        var scheduler = host.Services.GetRequiredService<JobSchedulerService>();
        Assert.NotNull(host.Services.GetRequiredService<JobExecutor>());
        Assert.NotNull(host.Services.GetRequiredService<IJobHandlerResolver>());
        Assert.Equal($"{Environment.MachineName}#7", scheduler.NodeName);
        // 双注册:同一实例既可解析也被托管(不会被实例化两份)
        Assert.Contains(host.Services.GetServices<IHostedService>(), s => ReferenceEquals(s, scheduler));
        // 三个内置处理器随 Services 层一起进来了(Worker 不装 AspNetCore 也照样跑任务)
        using var scope = host.Services.CreateScope();
        var handlers = scope.ServiceProvider.GetServices<IAdminJob>().Select(h => h.Name).ToList();
        Assert.Contains(typeof(JobLogCleanupJob).FullName, handlers);
        // Worker 任务可以管理用户及会话，只有刷新流程要求宿主装配签发器。
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IUserService>());
        var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => sessions.RefreshAsync(""));
        Assert.Contains(nameof(ITokenProvider), error.Message);
        var auth = scope.ServiceProvider.GetRequiredService<IAuthService>();
        var loginError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            auth.LoginAsync(new LoginInput { Account = "worker", Password = "" }));
        Assert.Contains(nameof(ITokenProvider), loginError.Message);

        TestDb.Cleanup(dbFile, dbFile);
    }

    [Fact]
    public async Task Development_worker_uses_a_pre_registered_token_provider()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = Environments.Development,
        });
        builder.Configuration.AddInMemoryCollection(Baseline(":memory:"));
        var tokens = new UnusedTokenProvider();
        builder.Services.AddSingleton<ITokenProvider>(tokens);
        builder.Services.AddTenonAdminWorker(builder.Configuration);

        using var host = builder.Build();
        using var scope = host.Services.CreateScope();
        Assert.Same(tokens, host.Services.GetRequiredService<ITokenProvider>());
        // 空令牌沿用业务错误，说明会话服务已拿到消费方的签发器。
        var sessions = scope.ServiceProvider.GetRequiredService<ISessionService>();
        var error = await Assert.ThrowsAsync<AdminException>(() => sessions.RefreshAsync(""));
        Assert.Equal(ErrorCode.RefreshTokenInvalid, error.Code);
    }

    [Fact]
    public void Worker_without_explicit_worker_id_acquires_file_lock()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"tenon-worker-{Guid.NewGuid():N}.db");
        var lockDir = AdminAppFactory.WorkerIdLockDirFor(dbFile);
        var settings = Baseline(dbFile);
        settings.Remove("TenonAdmin:Id:WorkerId");
        settings["TenonAdmin:Id:WorkerIdLockDir"] = lockDir;

        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddTenonAdminWorker(builder.Configuration);
        using (var host = builder.Build())
        {
            var assignment = host.Services.GetRequiredService<WorkerIdAssignment>();
            Assert.Equal(0, assignment.WorkerId);
            Assert.NotNull(assignment.Lease);
            Assert.True(host.Services.GetRequiredService<IIdGenerator>().NextId() > 0);

            // 同机第二个未配 WorkerId 的进程领到 1 号槽时,调度器与执行器 NodeName 必须跟着变成 #1,
            // 不能因 AdminIdOptions.WorkerId 仍为 null 而退回 #0 与首进程撞名(会导致双主 + 误杀在跑长任务)。
            var builder2 = Host.CreateApplicationBuilder();
            builder2.Configuration.AddInMemoryCollection(settings);
            builder2.Services.AddTenonAdminWorker(builder2.Configuration);
            using var host2 = builder2.Build();
            var assignment2 = host2.Services.GetRequiredService<WorkerIdAssignment>();
            var scheduler1 = host.Services.GetRequiredService<JobSchedulerService>();
            var scheduler2 = host2.Services.GetRequiredService<JobSchedulerService>();
            var executor2 = host2.Services.GetRequiredService<JobExecutor>();

            Assert.Equal(1, assignment2.WorkerId);
            Assert.Equal($"{Environment.MachineName}#0", scheduler1.NodeName);
            Assert.Equal($"{Environment.MachineName}#1", scheduler2.NodeName);
            Assert.Equal($"{Environment.MachineName}#1", executor2.NodeName);
        }

        TestDb.Cleanup(dbFile, dbFile);
        AdminAppFactory.TryDeleteWorkerIdLockDir(dbFile);
    }

    [Fact]
    public void Worker_with_lease_not_covering_two_heartbeats_throws()
    {
        var settings = Baseline("ignored.db");
        settings["TenonAdmin:Jobs:HeartbeatSeconds"] = "10";
        settings["TenonAdmin:Jobs:LeaseSeconds"] = "20";   // 必须 > 2×心跳,否则一次 GC 停顿就丢主、主备震荡
        var services = new ServiceCollection();
        services.AddLogging();

        var ex = Assert.Throws<InvalidOperationException>(() => services.AddTenonAdminWorker(Config(settings)));
        Assert.Contains("LeaseSeconds", ex.Message);
    }

    [Fact]
    public void Worker_with_invalid_blocked_cidr_throws()
    {
        // Worker 与 API 共用校验:非法 CIDR 必须启动即拒,不能等到执行 HTTP 任务时静默失效
        var settings = Baseline("ignored.db");
        settings["TenonAdmin:Jobs:Http:BlockedCidrs:0"] = "not-a-cidr";
        var services = new ServiceCollection();
        services.AddLogging();

        var ex = Assert.Throws<InvalidOperationException>(() => services.AddTenonAdminWorker(Config(settings)));
        Assert.Contains("BlockedCidrs", ex.Message);
        Assert.Contains("not-a-cidr", ex.Message);
    }

    [Theory]
    [InlineData("HeartbeatSeconds", "0")]
    [InlineData("ReloadSeconds", "0")]
    [InlineData("MisfireThresholdSeconds", "0")]
    [InlineData("MaxConcurrentRuns", "0")]
    [InlineData("KillPollSeconds", "0")]
    public void Worker_with_non_positive_job_option_throws(string key, string value)
    {
        var settings = Baseline("ignored.db");
        settings[$"TenonAdmin:Jobs:{key}"] = value;
        var services = new ServiceCollection();
        services.AddLogging();

        var ex = Assert.Throws<InvalidOperationException>(() => services.AddTenonAdminWorker(Config(settings)));
        Assert.Contains(key, ex.Message);
    }

    [Fact]
    public void Worker_with_negative_max_response_log_bytes_throws()
    {
        var settings = Baseline("ignored.db");
        settings["TenonAdmin:Jobs:Http:MaxResponseLogBytes"] = "-1";
        var services = new ServiceCollection();
        services.AddLogging();

        var ex = Assert.Throws<InvalidOperationException>(() => services.AddTenonAdminWorker(Config(settings)));
        Assert.Contains("MaxResponseLogBytes", ex.Message);
    }

    [Fact]
    public void Shared_validation_rejects_invalid_cidr_for_api_and_worker_alike()
    {
        var jobs = new AdminJobsOptions { Http = { BlockedCidrs = ["169.254.0.0/16", "bogus"] } };
        var ex = Assert.Throws<InvalidOperationException>(() => AdminJobsOptionsValidation.Validate(jobs));
        Assert.Contains("BlockedCidrs", ex.Message);
    }

    /// <summary>
    /// Worker 实体扫描必须含 Services 程序集(与 HTTP 组合根对称)。默认关 CodeFirst 时不易暴露,
    /// 但登记表一旦漏挂,运维打开 EnableCodeFirst 只会建出 schema_version、任务表全无。
    /// </summary>
    [Fact]
    public void Worker_entity_scan_includes_services_assembly()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"tenon-worker-{Guid.NewGuid():N}.db");
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(Baseline(dbFile));
        builder.Services.AddTenonAdminWorker(builder.Configuration);

        using var host = builder.Build();
        var sources = host.Services.GetRequiredService<TenonEntitySources>();
        Assert.Contains(typeof(SysJob).Assembly, sources.Assemblies);

        TestDb.Cleanup(dbFile, dbFile);
    }

    private sealed class UnusedTokenProvider : ITokenProvider
    {
        public TokenPair Create(TokenSubject subject) =>
            throw new InvalidOperationException("空刷新令牌不会进入签发流程。");
    }
}
