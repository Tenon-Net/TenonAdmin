namespace TenonAdmin.Services;

/// <summary>对文件读取的单个守卫判断。显式拒绝优先于显式允许。</summary>
public enum FileAccessDecision
{
    /// <summary>本守卫不处理此文件或读取场景。</summary>
    Abstain,

    /// <summary>允许读取。</summary>
    Allow,

    /// <summary>禁止读取。</summary>
    Deny,
}
