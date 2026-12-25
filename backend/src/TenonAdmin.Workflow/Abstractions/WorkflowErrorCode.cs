using TenonAdmin.Core;

namespace TenonAdmin.Workflow;

/// <summary>
/// 工作流业务错误码(48xxx)。卫星包自管常量,强转 <see cref="ErrorCode"/> 抛 <see cref="AdminException"/>;
/// 前端按 <c>error.code.&lt;数字&gt;</c> 兜底键翻译(后续 API 轮次再补语义 MsgKey 与语言包)。
/// </summary>
public static class WorkflowErrorCode
{
    /// <summary>定义版本不存在或 ModelJson 无效</summary>
    public const int DefinitionVersionNotFound = 48001;

    /// <summary>流程模型非法(根非 start / 缺节点等)</summary>
    public const int ModelInvalid = 48002;

    /// <summary>实例不存在或已完结</summary>
    public const int InstanceNotFound = 48003;

    /// <summary>实例状态不允许本操作</summary>
    public const int InstanceStatusConflict = 48004;

    /// <summary>活跃 token 不存在</summary>
    public const int TokenNotFound = 48005;

    /// <summary>待办不存在(可能已被他人办完)</summary>
    public const int TaskNotFound = 48006;

    /// <summary>待办并发冲突(CAS 失败 / 非办理人)</summary>
    public const int TaskConflict = 48007;

    /// <summary>M1 不支持的节点类型</summary>
    public const int NodeTypeUnsupported = 48008;

    /// <summary>空审批人且策略为 block</summary>
    public const int NobodyBlocked = 48009;

    /// <summary>转办目标非法(≤0 / 转给自己 / 目标已在办理人中)</summary>
    public const int TransferTargetInvalid = 48010;

    /// <summary>流程定义不存在</summary>
    public const int DefinitionNotFound = 48011;

    /// <summary>定义状态不允许本操作(如已停用后再停用)</summary>
    public const int DefinitionStatusConflict = 48012;

    /// <summary>流程名称非法(空)</summary>
    public const int DefinitionNameInvalid = 48013;

    /// <summary>发起人非法(未登录 / userId≤0)</summary>
    public const int StarterInvalid = 48014;

    /// <summary>当前用户不是实例参与者</summary>
    public const int InstanceAccessDenied = 48015;

    /// <summary>当前用户不在定义的可发起范围内</summary>
    public const int InitiatorNotAllowed = 48016;

    /// <summary>流程模型字段超过持久化长度限制</summary>
    public const int ModelFieldTooLong = 48017;

    /// <summary>流程模型引用了未注册的审批人 Provider</summary>
    public const int ProviderNotRegistered = 48018;

    /// <summary>工作流事务或命令执行失败</summary>
    public const int OperationFailed = 48019;

    /// <summary>定义下仍有在途实例,不能删除</summary>
    public const int DefinitionHasRunningInstances = 48020;

    /// <summary>非发起人尝试催办</summary>
    public const int UrgeNotAllowed = 48021;

    /// <summary>非发起人撤销 / 已有人批准后撤销</summary>
    public const int CancelNotAllowed = 48023;

    /// <summary>退回策略未配置 / 目标节点非法</summary>
    public const int ReturnNotAllowed = 48024;

    /// <summary>非发起人重提 / 无待重提状态</summary>
    public const int ResubmitNotAllowed = 48025;

    /// <summary>委托目标非法(≤0 / 委托给自己 / 目标已在办理人中)</summary>
    public const int DelegateTargetInvalid = 48026;

    /// <summary>抄送行不存在或不属于当前用户</summary>
    public const int CcNotFound = 48027;

    /// <summary>
    /// 写命令的 <c>requestId</c> 非法:去空白后超过 64 字符(与 <c>wf_operation_receipt.RequestKey</c> 列宽对齐),
    /// 或含换行符(<c>WfIdentityHash</c> 用换行符做分隔符,值里出现即歧义)。
    /// <para>不复用 48017 <see cref="ModelFieldTooLong"/>:那条的语义写死在「流程<b>模型</b>字段」,
    /// 借它排障会被带向错误的方向。48022 是历史空号,不填回。</para>
    /// </summary>
    public const int RequestIdInvalid = 48028;

    /// <summary>Webhook 远端返回非成功状态码(M3a-1 Task 8);args 可带 <c>status</c></summary>
    public const int WebhookRequestFailed = 48029;

    /// <summary>Webhook 配置缺陷(URL/method/header 非法或被围栏拒绝);socket 未开(M3a-1 Task 8)</summary>
    public const int WebhookConfigInvalid = 48030;

    /// <summary>Webhook 传输层故障(超时/DNS/连接/TLS 等,M3a-1 Task 8)</summary>
    public const int WebhookTransportFailed = 48031;

    /// <summary>节点 handler 未分类异常(受控重试,摘要不含异常正文,Task 8b)</summary>
    public const int NodeHandlerUnhandled = 48032;

    /// <summary>内置表单提交值不符合已发布 schema 或引用了不存在的文件。</summary>
    public const int FormValueInvalid = 48033;

    /// <summary>消费者替换的任务服务未实现内置表单变量扩展,不能安全接收表单提交。</summary>
    public const int FormRuntimeUnavailable = 48034;

    /// <summary>当前用户、实例或任务状态不允许加签/减签。</summary>
    public const int SignNotAllowed = 48035;

    /// <summary>加签/减签目标用户非法或会移除最后一名办理人。</summary>
    public const int SignTargetInvalid = 48036;

    /// <summary>加签/减签请求的参数与已存在回执不一致。</summary>
    public const int RequestPayloadConflict = 48042;

    /// <summary>当前用户没有可拿回的最近审批，或拿回窗口已经关闭。</summary>
    public const int TakeBackNotAllowed = 48037;

    /// <summary>长期委托规则不存在。</summary>
    public const int DelegationRuleNotFound = 48038;

    /// <summary>长期委托规则参数非法或已有规则槽。</summary>
    public const int DelegationRuleInvalid = 48039;

    /// <summary>长期委托规则会形成自委托或环路。</summary>
    public const int DelegationCycle = 48040;

    /// <summary>长期委托规则超出当前用户的机构或所有者范围。</summary>
    public const int DelegationScopeDenied = 48041;

    /// <summary>长期委托规则版本或槽位竞争。</summary>
    public const int DelegationRuleConflict = 48043;

    /// <summary>outbox 行不存在,或不在当前调用方的机构范围内。</summary>
    public const int OutboxNotFound = 48044;

    /// <summary>outbox 不是 Failed 死信,或领取 fence 已变化,不能重放。</summary>
    public const int OutboxReplayNotAllowed = 48045;

    /// <summary>outbox transport 未分类异常(受控重试,摘要不含异常正文,Task 8c)。</summary>
    public const int OutboxTransportUnhandled = 48046;

    /// <summary>未配置真实 outbox transport；默认实现不会伪造外部投递成功。</summary>
    public const int OutboxTransportNotConfigured = 48047;

    /// <summary>
    /// 管理员干预不允许。args.reason:
    /// reasonRequired / reasonTooLong / targetRequired / userUnavailable / alreadyActor /
    /// ambiguousNode / nodeNotActive / notApprovalNode / taskStillOpen。
    /// </summary>
    public const int AdminInterventionNotAllowed = 48048;

    /// <summary>拒绝或退回没有填写意见。</summary>
    public const int CommentRequired = 48049;

    /// <summary>人工填写的审批意见超过 <see cref="WfCommentRules.MaxLength"/>。</summary>
    public const int CommentTooLong = 48050;

    /// <summary>同一数据范围内已有未删除的同名流程定义。</summary>
    public const int DefinitionNameExists = 48051;

    /// <summary>草稿与当前已发布版本一致，再次发布不会生成新版本。</summary>
    public const int DefinitionUnchanged = 48052;

    /// <summary>流程模型禁止通过通用入口发起。</summary>
    public const int StandaloneStartNotAllowed = 48053;

    /// <summary>流程模型禁止办理人转办待办。</summary>
    public const int TransferNotAllowed = 48054;

    /// <summary>流程模型禁止办理人委托当前待办。</summary>
    public const int DelegateNotAllowed = 48055;

    /// <summary>存在多条同名已发布流程定义且无法按当前机构或全局共享定义唯一消歧。</summary>
    public const int DefinitionNameAmbiguous = 48056;

    /// <summary>宿主未开启移动端免登分享审批。</summary>
    public const int MobileApprovalDisabled = 48057;

    /// <summary>当前节点或办理人未开启手机免登审批（args.reason: nodeDisabled / userDisabled / notParticipant）。</summary>
    public const int MobileApprovalNotAllowed = 48058;

    /// <summary>分享链接无效、已过期、已被新链接替换或已作废（args.reason: invalid / expired / revoked / superseded / userUnavailable）。</summary>
    public const int MobileShareInvalidOrExpired = 48059;

    /// <summary>提取码连续输错超限，链接已锁定作废。</summary>
    public const int MobileShareLocked = 48060;

    /// <summary>提取码错误（args.attemptsLeft）。</summary>
    public const int MobileShareCodeInvalid = 48061;

    /// <summary>尚未解锁或解锁会话已过期，请重新输入提取码。</summary>
    public const int MobileShareUnlockRequired = 48062;

    /// <summary>发送过于频繁（args.retryAfterSeconds）。</summary>
    public const int MobileShareSendTooSoon = 48063;

    /// <summary>办理人缺少可用通知接收地址（如未配置邮箱）。</summary>
    public const int MobileShareRecipientUnreachable = 48064;

    /// <summary>当前节点需补充必填表单字段，请前往桌面端办理。</summary>
    public const int MobileFormInputRequired = 48065;

    internal static AdminException ModelActionDisabled(int code) =>
        Exception(code, new Dictionary<string, object?> { ["reason"] = "modelDisabled" });

    public static AdminException Exception(int code, IReadOnlyDictionary<string, object?>? args = null) =>
        new((ErrorCode)code, args);
}
