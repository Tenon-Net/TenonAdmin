namespace TenonAdmin.AspNetCore;

/// <summary>
/// 标记端点使用 <see cref="ActiveSessionAttribute"/> 与自定义资源级/多权限码授权逻辑，
/// 使该路由继续出现在 <c>MenuController.Routes</c> 可授权路由清单中。
/// <para>本特性本身不执行认证、会话活性或数据范围绑定，必须与 <see cref="ActiveSessionAttribute"/> 成对使用。</para>
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RolePermissionFallbackAttribute : Attribute;
