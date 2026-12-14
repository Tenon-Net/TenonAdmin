namespace TenonAdmin.Workflow;

/// <summary>
/// 为非参与者补充实例详情与历史的读取授权。默认参与者和监控权限优先检查，
/// 多个策略中任一允许即放行。实现负责校验业务资源与机构数据范围。
/// </summary>
public interface IWorkflowInstanceReadPolicy
{
    /// <summary>判断用户是否拥有当前实例对应业务资源的读取权限。</summary>
    Task<bool> CanReadAsync(WfInstance instance, long userId, CancellationToken cancellationToken = default);
}
