using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: InternalsVisibleTo("TenonAdmin.Tests")]

namespace TenonAdmin.Mcp;

/// <summary>只在宿主启用开发诊断时注册。</summary>
internal static class DiagnosticTools
{
    public static void Register(IServiceCollection services)
    {
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IMcpTool, CurrentUserTool>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IMcpTool, InspectUserPermissionsTool>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IMcpTool, InspectRolePermissionsTool>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IMcpTool, TraceMenuPermissionsTool>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IMcpTool, QueryExceptionLogsTool>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IMcpTool, QueryOperationLogsTool>());
    }
}
