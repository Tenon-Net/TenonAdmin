namespace TenonAdmin.Services;

/// <summary>业务模块可注册多个文件访问守卫，用于保护引用和授权下载。</summary>
public interface IFileAccessGuard
{
    /// <summary>文件仍被业务引用时返回 true。后台物理回收时操作人为空。</summary>
    Task<bool> IsProtectedFromDeleteAsync(SysFile file, long? actorUserId, CancellationToken ct);

    /// <summary>判断读取权限。匿名签名预览的当前用户为空，无关文件应返回 Abstain。</summary>
    Task<FileAccessDecision> EvaluateReadAsync(SysFile file, long? currentUserId, CancellationToken ct);
}
