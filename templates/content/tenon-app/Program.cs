using Microsoft.Extensions.DependencyInjection.Extensions;
#if (alerting)
using TenonAdmin.Alerting.Webhook;
#endif
using TenonAdmin.AspNetCore;
#if (redis)
using TenonAdmin.Caching.Redis;
#endif
#if (mailkit)
using TenonAdmin.Email.MailKit;
#endif
#if (excel)
using TenonAdmin.Excel;
#endif
#if (integration)
using TenonAdmin.Integration;
#endif
#if (otel)
using TenonAdmin.Observability.OpenTelemetry;
#endif
#if (sms)
using TenonAdmin.Sms;
#endif
#if (s3)
using TenonAdmin.Storage.S3;
#endif
#if (workflow)
using TenonAdmin.Workflow;
#endif
#if (integration)
using TenonApp.Integrations;
#endif
using TenonApp.Modules;

// TenonAdmin 消费方 host。首次启动控制台会打印随机超管密码,用它登录。
// 加业务模块:复制 Modules/SampleDoc* 四件套改名,并在下方追加一行 TryAddScoped。
var builder = WebApplication.CreateBuilder(args);

#if (redis)
// 可选卫星包 Redis 缓存(须在 AddTenonAdmin 之前调用才赢 TryAdd;Provider != Redis 时保持内存缓存默认)。
builder.Services.AddTenonAdminRedisCache(builder.Configuration);

#endif
#if (s3)
// 可选卫星包 S3 兼容对象存储(须在 AddTenonAdmin 之前调用;Provider != S3 时保留本地磁盘存储)。
builder.Services.AddTenonAdminS3Storage(builder.Configuration);

#endif
#if (excel)
// 可选卫星包 Excel 导入导出(须在 AddTenonAdmin 之前调用才赢 TryAdd)。
builder.Services.AddTenonAdminExcel();

#endif
#if (mailkit)
// 可选卫星包 MailKit SMTP 通道(须在 AddTenonAdmin 之前调用;Host 留空时仅写开发日志)。
builder.Services.AddTenonAdminMailKit();

#endif
#if (sms)
// 可选卫星包真实短信通道(须在 AddTenonAdmin 之前调用才赢 TryAdd;Provider=None 时沿用内核日志通道)。
builder.Services.AddTenonAdminSms(builder.Configuration);

#endif
#if (alerting)
// 可选卫星包群机器人 Webhook 告警(企微 / 钉钉 / 飞书;Enabled=false 时为空操作)。
builder.Services.AddTenonAdminWebhookAlerting(builder.Configuration);

#endif
#if (otel)
// 可选卫星包 OpenTelemetry 可观测性(Enabled=false 时为空操作)。
builder.Services.AddTenonAdminOpenTelemetry(builder.Configuration);

#endif
#if (workflow)
// 可选卫星包审批工作流(还须在下方 AddTenonAdmin 回调中调用 UseWorkflow 挂载实体与控制器)。
builder.Services.AddTenonAdminWorkflow(builder.Configuration);

#endif
#if (integration)
// 第三方接入模块(TryAdd 注册;要替换其中任一内置服务,在这一行之前注册同一接口)。
builder.Services.AddTenonAdminIntegration(builder.Configuration);

#endif
// 注册内核,并把本程序集登记为业务程序集:其中的 [SugarTable] 实体自动建表、[ApiController] 控制器自动挂路由。
builder.Services.AddTenonAdmin(builder.Configuration, o =>
{
    o.ApplicationAssemblies.Add(typeof(Program).Assembly);
#if (workflow)
    o.UseWorkflow();      // 工作流 wf_* 表、管理/审批端点、内置审批人与后台调度
#endif
#if (integration)
    o.UseIntegration();   // 第三方接入的表、管理与开放端点、菜单和后台任务
#endif
});

// 业务服务:内核内置服务用 TryAdd 可被覆盖;你自己的服务在此显式登记(每个模块一行)。
builder.Services.TryAddScoped<ISampleDocService, SampleDocService>();
#if (integration)

// 第三方接入示例(见 Integrations/README.md):普通调用客户端、事务内入队的业务服务、投递适配器。
builder.Services.TryAddScoped<PartnerClient>();
builder.Services.TryAddScoped<ISampleDocSyncService, SampleDocSyncService>();
builder.Services.TryAddEnumerable(ServiceDescriptor.Scoped<IDeliveryAdapter, SampleDocSyncAdapter>());
#endif

var app = builder.Build();
app.MapTenonAdmin();
app.Run();
