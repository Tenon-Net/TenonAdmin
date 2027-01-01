using TenonAdmin.AspNetCore;
using TenonAdmin.Auth.DingTalk;
using TenonAdmin.Auth.Feishu;
using TenonAdmin.Auth.GitHub;
using TenonAdmin.Auth.WeChat;
using TenonAdmin.Auth.WeCom;
using TenonAdmin.Caching.Redis;
using TenonAdmin.Excel;
using TenonAdmin.Integration;
using TenonAdmin.Mcp;
using TenonAdmin.Workflow;

// 验收基准(设计 §3.1):去掉那行可选包,就是三行、零配置即跑。
var builder = WebApplication.CreateBuilder(args);

// 可选包 TenonAdmin.Caching.Redis。必须在 AddTenonAdmin **之前**调用才赢 TryAdd(设计 §5.2)。
// 不配 TenonAdmin:Cache:Provider=Redis 时它是**空操作** —— 零配置体验不变,仍走进程内缓存。
// 多副本下它不是可选优化而是**前置条件**:进程内缓存意味着副本 A 的强退/权限失效传不到副本 B,
// 而会话缓存的 TTL 是刷新令牌寿命(天级)——强制下线会在半数请求上失效好几天。
builder.Services.AddTenonAdminRedisCache(builder.Configuration);

// 可选卫星包:外部登录 / SSO。同 Redis,必须在 AddTenonAdmin **之前**调用;不配对应配置节时是**空操作**(不点亮按钮)。
// 内置 OIDC provider 由 AddTenonAdmin 按 TenonAdmin:ExternalAuth:Oidc 自动装配,无需在此显式调用。
builder.Services.AddTenonAdminWeComAuth(builder.Configuration);
builder.Services.AddTenonAdminDingTalkAuth(builder.Configuration);
builder.Services.AddTenonAdminGitHubAuth(builder.Configuration);
builder.Services.AddTenonAdminWeChatAuth(builder.Configuration);
builder.Services.AddTenonAdminFeishuAuth(builder.Configuration);

// 可选卫星包:xlsx 导入导出。必须在 AddTenonAdmin **之前**调用才赢 TryAdd(excel-ledger §2/§3);
// 不调则 codec 走 MissingExcelProvider,任意导入/导出端点抛 46001。
builder.Services.AddTenonAdminExcel();

// 可选卫星包:人工审批工作流。AddTenonAdminWorkflow 做 TryAdd;UseWorkflow 把本程序集挂进 CodeFirst/控制器。
builder.Services.AddTenonAdminWorkflow(builder.Configuration);

// 可选卫星包:第三方系统接入(接入应用与开放接口、出站调用、可靠投递)。AddTenonAdminIntegration 做 TryAdd;
// UseIntegration 把本程序集挂进 CodeFirst/控制器。不调这两行即无相关表、端点、菜单与后台任务。
builder.Services.AddTenonAdminIntegration(builder.Configuration);

// 示例宿主在开发环境演示 MCP。其它环境须显式启用，诊断工具另受开关控制。
var enableMcp = builder.Configuration.GetValue("TenonAdmin:Mcp:Enabled", builder.Environment.IsDevelopment());
if (enableMcp)
    builder.Services.AddTenonAdminMcp(builder.Configuration, o =>
        o.EnableDiagnostics ??= builder.Environment.IsDevelopment());

const string developmentPassword = "Tenon@123456";
var showDevelopmentLogin = false;
builder.Services.AddTenonAdmin(builder.Configuration, o =>
{
    // 仅供本地示例首次建号，沿用 Docker 示例的默认值，显式配置优先。
    if (builder.Environment.IsDevelopment() && o.Seed.AdminPassword is null)
    {
        o.Seed.AdminPassword = developmentPassword;
        showDevelopmentLogin = o.Seed.AdminAccount == "superAdmin";
    }

    o.UseWorkflow();
    o.UseIntegration();
    if (enableMcp) o.UseMcp();
});
var app = builder.Build();
app.MapTenonAdmin();
if (showDevelopmentLogin)
{
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        Console.WriteLine($"[MinimalHost DEV] API {string.Join(", ", app.Urls)} | Vue http://localhost:5175 | React http://localhost:5174");
        Console.WriteLine($"[MinimalHost DEV] 本地首次建号默认账号 superAdmin，默认密码 {developmentPassword}。已有账号请使用当前密码。");
    });
}
app.Run();
