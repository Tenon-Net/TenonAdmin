using TenonAdmin.Core;

namespace TenonAdmin.Services;

/// <summary>定时任务模块的时间与节点名纪律(scheduling-ledger §4.3/§13-9)。</summary>
internal static class JobTime
{
    /// <summary>
    /// 整秒截断——<b>所有</b>写库的调度时刻(NextRunTime/ScheduledTime/LeaseUntil/心跳)必须先过这里。
    /// 不是洁癖:MySQL <c>datetime(0)</c> 对毫秒四舍五入,内存 <c>.500</c> 入库进位到下一秒,
    /// 领取 CAS 的 <c>@expected</c> 从此永不命中,任务无声停摆(§13-9,变异测试锁死)。
    /// </summary>
    internal static DateTime Truncate(DateTime t) => new(t.Year, t.Month, t.Day, t.Hour, t.Minute, t.Second, t.Kind);

    /// <summary>
    /// 解析当前进程的真实机器号:优先取默认雪花发号器已领取的槽位(<see cref="WorkerIdAssignment.WorkerId"/>),
    /// 回退显式配置 <see cref="AdminIdOptions.WorkerId"/>,再回退 0。
    /// <para>未显式配置 <c>TenonAdmin:Id:WorkerId</c> 时,同机多进程靠文件锁/库表租约自动错开槽位,
    /// 但 <c>AdminIdOptions.WorkerId</c> 仍为 null——必须从发号器读取实际槽号,否则同机双进程会算出相同 NodeName。</para>
    /// </summary>
    internal static int ResolveWorkerId(AdminIdOptions id, IIdGenerator? idGenerator = null) =>
        (idGenerator as SnowflakeIdGenerator)?.Assignment is { } assignment
            ? checked((int)assignment.WorkerId)
            : id.WorkerId ?? 0;

    /// <summary>节点名:显式配置优先,空则 <c>{MachineName}#{WorkerId}</c>(§3.4)。</summary>
    internal static string ResolveNodeName(AdminJobsOptions jobs, AdminIdOptions id, IIdGenerator? idGenerator = null) =>
        string.IsNullOrWhiteSpace(jobs.NodeName)
            ? $"{Environment.MachineName}#{ResolveWorkerId(id, idGenerator)}"
            : jobs.NodeName!;
}
