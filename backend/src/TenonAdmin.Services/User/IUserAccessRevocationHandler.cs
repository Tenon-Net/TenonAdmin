namespace TenonAdmin.Services;

/// <summary>
/// 用户停用、删除或管理员重置密码时，撤销扩展模块签发给该用户的授权。
/// 实现在用户事务内通过共享数据库写入，不应立即触发外部副作用。
/// </summary>
public interface IUserAccessRevocationHandler
{
    /// <summary>撤销指定用户的有效授权，重复调用保持同样的结果。</summary>
    Task RevokeAsync(long userId);
}
