namespace TenonAdmin.Core;

/// <summary>
/// 邮件通道配置(对应 <c>TenonAdmin:Email</c> 节,设计 §14 投递通道)。
/// <para><see cref="Host"/> 为空(默认)时用日志实现(<c>LoggingEmailSender</c>,开发期把邮件写日志);
/// 配了 <see cref="Host"/> 则内核用 <c>SmtpEmailSender</c>(BCL SMTP)。需要 465 隐式 TLS 时安装可选包
/// <c>TenonAdmin.Email.MailKit</c>(<c>AddTenonAdminMailKit()</c>,沿用本配置);需要 OAuth2 SMTP、云厂商 API 时
/// 前置注册自有 <see cref="IEmailSender"/> 即接管,本配置随之不生效。</para>
/// <para>企业内网匿名中继(IP 白名单免认证):<see cref="User"/> 留空即可,内核不会发起 SMTP AUTH。</para>
/// </summary>
public class AdminEmailOptions
{
    /// <summary>SMTP 主机名;<b>为空则用日志实现</b>(不真正发信,开发期够用)</summary>
    public string? Host { get; set; }

    /// <summary>SMTP 端口(默认 587,STARTTLS 提交端口;内网中继常用 25)</summary>
    public int Port { get; set; } = 587;

    /// <summary>
    /// 是否启用 STARTTLS(默认启用)。仅在 <see cref="SecurityMode"/> 为 <see cref="SmtpSecurityMode.Auto"/> 时生效;
    /// 显式配置 <see cref="SecurityMode"/> 后以其为准。
    /// </summary>
    public bool EnableSsl { get; set; } = true;

    /// <summary>传输加密模式(默认 <see cref="SmtpSecurityMode.Auto"/>:沿用 <see cref="EnableSsl"/>,兼容旧配置)</summary>
    public SmtpSecurityMode SecurityMode { get; set; } = SmtpSecurityMode.Auto;

    /// <summary>发件人地址(SMTP 的 MAIL FROM;多数服务商要求与认证账号一致)</summary>
    public string From { get; set; } = "";

    /// <summary>发件人显示名(如「预防计划管理系统」);为空则回退为纯邮箱地址</summary>
    public string? FromName { get; set; }

    /// <summary>SMTP 认证用户名;为空/空白则跳过 SMTP AUTH,不带任何凭据(内网匿名中继)</summary>
    public string? User { get; set; }

    /// <summary>SMTP 认证密码 / 授权码(<see cref="User"/> 为空时忽略)</summary>
    public string? Password { get; set; }

    /// <summary>单次发信超时(毫秒,默认 15000),防止内网 SMTP 挂起拖死请求或调度线程;≤0 表示不限时</summary>
    public int TimeoutMs { get; set; } = 15000;
}
