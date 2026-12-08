using TenonAdmin.Core;

namespace TenonAdmin.Alerting.Webhook;

/// <summary>支持的群机器人平台类型。</summary>
public enum WebhookProvider
{
    /// <summary>企业微信群机器人（<c>qyapi.weixin.qq.com/cgi-bin/webhook/send</c>）。</summary>
    WeCom = 1,

    /// <summary>钉钉自定义群机器人（<c>oapi.dingtalk.com/robot/send</c>，支持加签）。</summary>
    DingTalk = 2,

    /// <summary>飞书自定义群机器人（<c>open.feishu.cn/open-apis/bot/v2/hook/...</c>，支持签名校验）。</summary>
    Feishu = 3,
}

/// <summary>单个群机器人接收通道配置。</summary>
public class WebhookChannelOptions
{
    /// <summary>可选通道名称（用于日志排查，不含敏感密钥）。</summary>
    public string? Name { get; set; }

    /// <summary>目标群机器人平台。</summary>
    public WebhookProvider Provider { get; set; } = WebhookProvider.WeCom;

    /// <summary>Webhook 完整地址（仅允许 <c>http</c>/<c>https</c> 绝对地址，不得含片段）。</summary>
    public string WebhookUrl { get; set; } = "";

    /// <summary>可选加签密钥（钉钉为 <c>SEC...</c>；飞书为机器人签名校验密钥；企业微信忽略）。</summary>
    public string? Secret { get; set; }

    /// <summary>是否启用此通道；默认 <c>true</c>。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>最低接收严重级别；低于该级别的消息跳过。默认 <see cref="AlertSeverity.Warning"/>。</summary>
    public AlertSeverity MinSeverity { get; set; } = AlertSeverity.Warning;

    /// <summary>可选分类过滤（支持精确匹配或以 <c>.*</c> 结尾的前缀通配，如 <c>job.*</c>）；为空表示接收全部。</summary>
    public List<string> Categories { get; set; } = [];

    /// <summary>可选自定义关键词前缀（便于命中钉钉/飞书机器人自定义关键词校验）。</summary>
    public string? KeywordPrefix { get; set; }

    /// <summary>是否 @所有人（企业微信/钉钉文本消息生效；飞书 text 暂不支持由机器人代 @all）。</summary>
    public bool AtAll { get; set; }

    /// <summary>可选 @指定手机号列表（企业微信/钉钉生效）。</summary>
    public List<string> MentionedMobiles { get; set; } = [];
}

/// <summary>
/// 群机器人 Webhook 告警总配置（对应 <c>TenonAdmin:Alerting:Webhook</c> 节）。
/// 默认 <see cref="Enabled"/> = <c>false</c>（未配置即保持空操作）。
/// </summary>
public class WebhookAlertOptions
{
    /// <summary>是否启用群机器人告警。</summary>
    public bool Enabled { get; set; }

    /// <summary>单次 HTTP 推送超时秒数（范围 <c>[1, 60]</c>，默认 10）。</summary>
    public int TimeoutSeconds { get; set; } = 10;

    /// <summary>发送正文最大字符数（范围 <c>[128, 4000]</c>，默认 1800；企业微信还会额外受 UTF-8 2048 字节上限约束）。</summary>
    public int MaxContentLength { get; set; } = 1800;

    /// <summary>群机器人通道列表。</summary>
    public List<WebhookChannelOptions> Channels { get; set; } = [];

    /// <summary>校验总体参数与所有已启用通道配置。</summary>
    public void Validate()
    {
        if (TimeoutSeconds is < 1 or > 60)
            throw new InvalidOperationException("TenonAdmin:Alerting:Webhook:TimeoutSeconds 必须在 1 到 60 之间。");

        if (MaxContentLength is < 128 or > 4000)
            throw new InvalidOperationException("TenonAdmin:Alerting:Webhook:MaxContentLength 必须在 128 到 4000 之间。");

        for (var i = 0; i < Channels.Count; i++)
        {
            var channel = Channels[i];
            if (channel is null)
                throw new InvalidOperationException($"TenonAdmin:Alerting:Webhook:Channels[{i}] 不能为空。");

            if (!channel.Enabled) continue;

            if (!Enum.IsDefined(channel.Provider))
                throw new InvalidOperationException($"TenonAdmin:Alerting:Webhook:Channels[{i}]:Provider 无效。");

            if (string.IsNullOrWhiteSpace(channel.WebhookUrl)
                || !Uri.TryCreate(channel.WebhookUrl.Trim(), UriKind.Absolute, out var uri)
                || (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                || !string.IsNullOrEmpty(uri.Fragment))
            {
                throw new InvalidOperationException(
                    $"TenonAdmin:Alerting:Webhook:Channels[{i}]:WebhookUrl 必须是合法的 http/https 绝对地址且不能含片段。");
            }
        }
    }
}
