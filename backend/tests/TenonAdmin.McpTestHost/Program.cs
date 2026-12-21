using TenonAdmin.AspNetCore;
using TenonAdmin.Mcp;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddTenonAdminMcp(builder.Configuration, options => options.EnableDiagnostics = true);
builder.Services.AddTenonAdmin(builder.Configuration, options => options.UseMcp());

var app = builder.Build();
app.MapTenonAdmin();
app.Run();

/// <summary>通过测试项目的 <c>mcphost</c> 别名定位测试入口。</summary>
public partial class McpProgram { }
