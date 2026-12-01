namespace TenonAdmin.Core;

/// <summary>
/// 内置 SMTP 通道的传输加密模式(<see cref="AdminEmailOptions.SecurityMode"/>)。
/// <para>内置实现基于 BCL <c>System.Net.Mail</c>,只支持明文与 STARTTLS 升级;
/// 465 端口的隐式 TLS(<see cref="SslOnConnect"/>)请安装可选包 <c>TenonAdmin.Email.MailKit</c>
/// 并在 <c>AddTenonAdmin()</c> 之前调用 <c>AddTenonAdminMailKit()</c>。</para>
/// </summary>
public enum SmtpSecurityMode
{
    /// <summary>自动:沿用 <see cref="AdminEmailOptions.EnableSsl"/> 开关(旧配置零改动,默认值)</summary>
    Auto = 0,

    /// <summary>明文,不协商 TLS(内网 IP 白名单中继常用,如 25 端口)</summary>
    None = 1,

    /// <summary>强制 STARTTLS:服务器不支持升级则发送失败</summary>
    StartTls = 2,

    /// <summary>
    /// 连接即 TLS(465 端口隐式 TLS)。仅 <c>TenonAdmin.Email.MailKit</c> 等替换实现支持,
    /// 内置 BCL 实现遇到此值会抛 <see cref="NotSupportedException"/>。
    /// </summary>
    SslOnConnect = 3,
}
