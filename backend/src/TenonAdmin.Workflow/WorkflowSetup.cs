using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using TenonAdmin.Core;
using TenonAdmin.SqlSugar;

namespace TenonAdmin.Workflow;

/// <summary>
/// 工作流卫星包装配入口。不装本包 / 不调本方法 → 无工作流表、无相关端点(可选性定义)。
/// <para>
/// 接线两步(与 Excel/Redis 同属卫星包,但本包有实体与控制器,须额外挂 <see cref="TenonAdminOptions.ApplicationAssemblies"/>):
/// </para>
/// <list type="number">
/// <item><see cref="AddTenonAdminWorkflow"/> — <c>TryAdd</c> 注册 Options / SPI(可先于或后于 <c>AddTenonAdmin</c>;内核无同名服务)</item>
/// <item><see cref="UseWorkflow"/> — 在 <c>AddTenonAdmin(..., o =&gt; o.UseWorkflow())</c> 里调用,把本程序集并入 CodeFirst 与控制器 <c>AddApplicationPart</c></item>
/// </list>
/// </summary>
public static class WorkflowSetup
{
    /// <summary>
    /// 把工作流程序集挂入内核:<c>wf_*</c> 实体参与 CodeFirst 建表、控制器挂路由。
    /// 须在 <c>AddTenonAdmin</c> 的 configure 回调里调用(实体扫描与 ApplicationPart 只在那时发生)。
    /// </summary>
    public static TenonAdminOptions UseWorkflow(this TenonAdminOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var asm = typeof(WorkflowSetup).Assembly;
        if (!options.ApplicationAssemblies.Contains(asm))
            options.ApplicationAssemblies.Add(asm);
        return options;
    }

    /// <summary>
    /// 启用工作流 DI:<c>TryAdd</c> 注册 <see cref="WorkflowOptions"/>、引擎、可靠 execution worker 与其他 SPI。
    /// 消费者若要整体替换某 SPI,在本方法<strong>之前</strong>注册同接口即可胜出。
    /// </summary>
    /// <example>
    /// <code>
    /// builder.Services.AddTenonAdminWorkflow(builder.Configuration);
    /// builder.Services.AddTenonAdmin(builder.Configuration, o => o.UseWorkflow());
    /// </code>
    /// </example>
    public static IServiceCollection AddTenonAdminWorkflow(
        this IServiceCollection services,
        IConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var workflowConfiguration = configuration?.GetSection("TenonAdmin:Workflow");
        var options = workflowConfiguration?.Get<WorkflowOptions>() ?? new WorkflowOptions();
        if (workflowConfiguration is not null)
        {
            var policyConfiguration = workflowConfiguration.GetSection("AiDecision:Policy");
            var policy = options.AiDecision?.Policy;
            if (policy is not null && policyConfiguration.Exists())
            {
                var highRiskFlags = policyConfiguration.GetSection(nameof(AiDecisionPolicyOptions.HighRiskFlags));
                if (highRiskFlags.Exists())
                    policy.HighRiskFlags = highRiskFlags.Get<string[]>() ?? [];

                var allowedReasonCodes = policyConfiguration.GetSection(nameof(AiDecisionPolicyOptions.AllowedReasonCodes));
                if (allowedReasonCodes.Exists())
                    policy.AllowedReasonCodes = allowedReasonCodes.Get<string[]>() ?? [];
            }
        }

        WorkflowOptionsValidation.Validate(options);
        services.TryAddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);

        // AI Decision 的 provider/parser/policy 全部是可替换的事务外 SPI。未启用真实 adapter 时每个
        // scope 新建 fail-closed provider；启用时只复用内核的 JobHttpClient，不引第二个 client/factory。
        services.TryAddSingleton<IAiDecisionProposalParser, AiDecisionProposalParser>();
        services.TryAddSingleton<IAiDecisionPolicyEvaluator>(sp =>
        {
            var resolvedOptions = sp.GetRequiredService<WorkflowOptions>();
            WorkflowOptionsValidation.Validate(resolvedOptions);
            return new AiDecisionPolicyEvaluator(resolvedOptions.AiDecision.Policy);
        });
        services.TryAddScoped<IAiDecisionProvider>(sp =>
        {
            var resolvedOptions = sp.GetRequiredService<WorkflowOptions>();
            WorkflowOptionsValidation.Validate(resolvedOptions);
            var openAiOptions = resolvedOptions.AiDecision.OpenAiCompatible;
            if (!openAiOptions.Enabled)
                return new FailClosedAiDecisionProvider();

            var jobs = sp.GetRequiredService<AdminJobsOptions>();
            try
            {
                TenonAdmin.Services.JobHttpFence.ValidateUrl(openAiOptions.Endpoint, jobs.Http);
            }
            catch (AdminException)
            {
                throw new InvalidOperationException(
                    "TenonAdmin:Workflow:AiDecision:OpenAiCompatible:Endpoint 不符合 Jobs HTTP 围栏。");
            }

            return new OpenAiCompatibleAiDecisionProvider(
                sp.GetRequiredService<TenonAdmin.Services.JobHttpClient>().Client,
                openAiOptions,
                sp.GetRequiredService<TimeProvider>());
        });
        services.TryAddScoped<AiDecisionNodeHandler>();

        // 审批人 SPI:多实现按 Key 分发(对齐 IAdminJob + IJobHandlerResolver)。
        // 消费者可前置注册同 Key 的 IApproverProvider 覆盖内置,或前置 IApproverResolver 整体替换分发。
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IApproverProvider, UserApproverProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IApproverProvider, LeaderApproverProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IApproverProvider, MultiLeaderApproverProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IApproverProvider, RoleApproverProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IApproverProvider, PositionApproverProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IApproverProvider, SelfSelectApproverProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IApproverProvider, InitiatorApproverProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IApproverProvider, OrgLeaderApproverProvider>());
        services.TryAddScoped<IApproverResolver, DefaultApproverResolver>();

        // 节点执行 SPI 的第一条注册线(M3a-1 Task 8)。HttpClient 取自内核的 JobHttpClient(单例,
        // 带 SSRF 围栏),故本包不引 Microsoft.Extensions.Http、不建第二个客户端;围栏配置复用
        // TenonAdmin:Jobs:Http。消费者可前置注册同 NodeType 的 IWorkflowNodeHandler 实现覆盖内置,
        // 或继承 WebhookNodeHandler 覆写单步(类不 sealed)后前置注册子类；这些实现是受信任的进程内代码，
        // 必须遵守 handler 不旁路写状态/事务的契约。
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IWorkflowNodeHandler, WebhookNodeHandler>(
            sp => new WebhookNodeHandler(
                sp.GetRequiredService<TenonAdmin.Services.JobHttpClient>().Client,
                sp.GetRequiredService<AdminJobsOptions>(),
                sp.GetRequiredService<TimeProvider>())));
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IWorkflowNodeHandler, AiDecisionNodeHandler>());

        // 引擎 + 表单挂载点(空操作默认);消费者前置同接口即可整体替换。替换引擎属于完全接管，
        // 消费者同时承担事务、fence、审计与 AI shadow-only 不变量。
        // 发起校验 / 完结回写在引擎内调用;详情 API 透出 Model.FormComponent 供前端动态挂载。
        services.TryAddScoped<IWorkflowFormBinder, NoOpWorkflowFormBinder>();
        // 保留引擎原构造签名和单项解析行为，只有内置引擎按注册顺序组合所有挂载点。
        services.TryAddScoped<IWorkflowEngine>(sp => ActivatorUtilities.CreateInstance<WorkflowEngine>(
            sp, new WorkflowFormBinders(sp.GetServices<IWorkflowFormBinder>())));
        services.TryAddScoped<WfNodeExecutionDispatcher>();
        services.TryAddScoped<IWfOutboxTransport, NoOpWfOutboxTransport>();
        services.TryAddScoped<WfOutboxDispatcher>();
        services.TryAddScoped<IWfOutboxService, WfOutboxService>();

        // 写操作幂等回执(M2c §14.2):引擎在事务内占位 / 命中 / 回填;消费者可前置注册同接口整体替换。
        services.TryAddScoped<IWfOperationReceiptService, WfOperationReceiptService>();
        services.TryAddScoped<IWfDelegationService, WfDelegationService>();
        services.TryAddScoped<IWfDelegationNotifier, WfDelegationNotifier>();

        // 分支条件求值(结构化 JSON,非脚本);消费者可前置注册同接口整体替换。
        services.TryAddScoped<IWfConditionEvaluator, WfConditionEvaluator>();

        // 通知 SPI(待办到达 / 完结);默认接内核 IRealtimePublisher,消费者可前置注册同接口整体替换。
        services.TryAddScoped<IWorkflowNotifier, WfDefaultNotifier>();

        // 移动端免登分享审批(默认关闭):投递 / 摘要投影 / 服务 / 自动派发均为 TryAdd 可替换 SPI。
        services.TryAddScoped<IWfMobileShareDelivery, EmailWfMobileShareDelivery>();
        services.TryAddScoped<IWfMobileSummaryProvider, DefaultWfMobileSummaryProvider>();
        services.TryAddScoped<IWfMobileApprovalService, WfMobileApprovalService>();
        services.TryAddScoped<IWfMobileAutoDispatcher, WfMobileAutoDispatcher>();

        // 待办/已办 + 审批动词(同意/拒绝/转办)。
        services.TryAddScoped<IWfTaskService, WfTaskService>();
        // 高级签核动作独立授权/替换；默认复用同一个任务服务实例。
        services.TryAddScoped<IWfTaskSignService, WfTaskSignService>();

        // 定义 CRUD + 发布/版本；面向业务发起方的只读解析独立注册，避免破坏既有 IWfDefinitionService 替换实现。
        services.TryAddScoped<IWfDefinitionService, WfDefinitionService>();
        services.TryAddScoped<IWfPublishedDefinitionReader, WfDefinitionService>();

        // 发起 / 我发起的 / 详情(含 FormBinder 挂载点) / 事件流。
        services.TryAddScoped<IWfInstanceService, WfInstanceService>();
        services.TryAddScoped<IWfRuntimePauseReader, WfRuntimePauseReader>();
        services.TryAddScoped<IWfAiDecisionAuditReader, WfInstanceService>();
        // 监控页的强制转办 / 终止 / 跳过。独立接口,替换实例服务不会卸掉干预。
        services.TryAddScoped<IWfAdminInterventionService, WfAdminInterventionService>();
        // 办理人选人。独立于系统用户分页,普通审批人没有用户管理权限也能选。
        services.TryAddScoped<IWfParticipantLookupService, WfParticipantLookupService>();

        // 抄送列表(抄送≠待办);消费者前置同接口即可整体替换。
        services.TryAddScoped<IWfCcService, WfCcService>();

        // 超时扫描:处理器 + 预置的 sys_job 行。**两行都必须有**——注册只让处理器可被解析器选到,
        // 调度器只派发 sys_job 表里 Status=Ready 的行,少了种子就是「装了包但超时永不触发」。
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAdminJob, WfTimeoutJob>());
        services.TryAddEnumerable(ServiceDescriptor.Transient<ISeedData, WfTimeoutJobSeed>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAdminJob, WfNodeExecutionJob>());
        services.TryAddEnumerable(ServiceDescriptor.Transient<ISeedData, WfNodeExecutionJobSeed>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAdminJob, WfOutboxJob>());
        services.TryAddEnumerable(ServiceDescriptor.Transient<ISeedData, WfOutboxJobSeed>());

        services.TryAddEnumerable(ServiceDescriptor.Transient<ISeedData, WorkflowMenuSeed>());

        // 升级回填:给加列前就已终态的旧实例补 CompletedTime。带存在性守卫,全新库/列还没加时静默跳过
        // (为什么不是文档里的手工步骤、守卫怎么兜住注册顺序,见 WfCompletedTimeBackfill 的类注释)。
        // 不能做成 ISeedData —— 那套机制只插不改(HasData() 是声明式同步签名),做不了 UPDATE。
        services.TryAddSingleton<IWfCompletedTimeBackfill, WfCompletedTimeBackfill>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, WfCompletedTimeBackfillHostedService>());

        return services;
    }
}
