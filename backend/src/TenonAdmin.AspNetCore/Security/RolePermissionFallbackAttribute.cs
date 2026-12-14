namespace TenonAdmin.AspNetCore;

/// <summary>路由可授予角色权限，资源级授权由端点先行处理。</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class RolePermissionFallbackAttribute : Attribute;
