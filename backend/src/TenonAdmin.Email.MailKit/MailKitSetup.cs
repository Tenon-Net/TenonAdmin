using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TenonAdmin.Core;

namespace TenonAdmin.Email.MailKit;

/// <summary>
/// MailKit 邮件通道装配(可选卫星包入口)。在 <c>AddTenonAdmin()</c> <b>之前</b>调用即前置注册
/// <see cref="IEmailSender"/> 的 MailKit 实现,压过内核默认的日志 / BCL SMTP 发信器(内核用 <c>TryAdd</c> 注册,
/// 先到者胜,设计 §5.2)。配置沿用 <c>TenonAdmin:Email</c>(<see cref="AdminEmailOptions"/>),无需新增配置节。
/// </summary>
public static class MailKitSetup
{
    /// <summary>
    /// 启用 MailKit 发信器(支持 465 隐式 TLS:<c>SecurityMode=SslOnConnect</c>)。
    /// </summary>
    /// <example>
    /// <code>
    /// builder.Services.AddTenonAdminMailKit(); // 先注册,赢 TryAdd
    /// builder.Services.AddTenonAdmin(builder.Configuration);
    /// </code>
    /// </example>
    public static IServiceCollection AddTenonAdminMailKit(this IServiceCollection services)
    {
        // TryAdd:与内核可替换性模型一致——本方法须在 AddTenonAdmin() 之前调用方能胜出;消费方自己先注册的 IEmailSender 仍优先。
        services.TryAddSingleton<IEmailSender, MailKitEmailSender>();
        return services;
    }
}
