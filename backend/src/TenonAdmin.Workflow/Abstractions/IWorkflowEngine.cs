namespace TenonAdmin.Workflow;

/// <summary>
/// 工作流引擎入口(SPI)。一次 <see cref="ExecuteAsync"/> = 一条 Cmd = 一个 DB 事务 + Agenda 循环。
/// 消费者可前置注册同接口整体替换内置引擎。整体替换属于受信任的完全接管：消费者同时负责事务、
/// 幂等、fence、审计和 AI shadow-only 等内置安全不变量。
/// </summary>
public interface IWorkflowEngine
{
    /// <summary>
    /// 执行一条命令(启动 / 完成待办等)。自建事务时提交后派发通知。
    /// 若同一数据库连接已有事务，调用方负责提交或在异常时回滚，引擎跳过即时通知。
    /// </summary>
    Task<WfEngineResult> ExecuteAsync(IWfCommand command, CancellationToken cancellationToken = default);
}
