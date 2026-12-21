namespace TenonAdmin.Core;

/// <summary>
/// 雪花算法默认实现(设计 §2.2 替代表:替换 Yitter.IdGenerator,零第三方依赖,单文件)。
/// <para>64 位布局(高位 → 低位):</para>
/// <code>
/// ┌─1 bit─┬────────41 bit────────┬───6 bit───┬───6 bit───┐
/// │ 符号 0 │ 相对纪元的毫秒时间戳    │  机器号    │  毫秒内序列  │
/// └───────┴──────────────────────┴───────────┴───────────┘
/// </code>
/// <para>容量:41 位毫秒 ≈ 69.7 年(纪元 2020-02-20 起可用到约 2089-10);
/// 64 台机器;单机单毫秒 64 个 ID(≈ 6.4 万/秒),超出则自旋等待下一毫秒。</para>
/// <para><b>低位固定为 12 bit(机器 6 + 序列 6),这不是随手选的——41+12=53,ID 恒 &lt; 2^53,
/// 落在 JS <c>Number.MAX_SAFE_INTEGER</c> 内,前端按数字解析 long 主键不丢精度(对齐 Yitter 默认布局)。
/// 千万不要为了更多机器/更高吞吐把低位加宽:22 bit 布局(经典 Twitter)的 ID 从纪元起 25 天就越过 2^53,
/// 前端 JSON 解析即精度损坏。要加宽只能先让后端把 long 序列化成字符串。</b></para>
/// <para>唯一性靠三件事:进程内一把锁加毫秒内序列;<see cref="WorkerIdLease"/> 在启动时用文件锁
/// 抢机器号(同机进程不会同号);跨机器/跨容器必须显式配 <c>TenonAdmin:Id:WorkerId</c> 并靠库表租约拦住同号。
/// <b>一个进程只能有一个实例</b>:两个实例各算各的序列,同毫秒会撞号。</para>
/// <para>时钟安全:注入 <see cref="TimeProvider"/>(可测试,设计 §12);检测到时钟回拨时,
/// 小幅(≤5ms,NTP 微调级)自旋等待追平,大幅回拨直接抛异常拒绝发号——绝不发出可能重复的 ID。</para>
/// </summary>
public class SnowflakeIdGenerator : IIdGenerator
{
    // ── 位宽与派生常量(改位宽只需动这几行,其余全部派生) ──────────────
    private const int TIMESTAMP_BITS = 41;
    private const int WORKER_ID_BITS = 6;
    private const int SEQUENCE_BITS = 6;

    /// <summary>41 位相对毫秒时间戳上限(2^41 - 1 ≈ 69.73 年);超出则 ID 越过 2^53。</summary>
    private const long MAX_TIMESTAMP = (1L << TIMESTAMP_BITS) - 1;

    /// <summary>机器号上限 63。<see cref="WorkerIdLease"/> 抢槽循环用它做上界。</summary>
    public const long MaxWorkerId = (1L << WORKER_ID_BITS) - 1;
    private const long SEQUENCE_MASK = (1L << SEQUENCE_BITS) - 1;    // 63
    private const int WORKER_ID_SHIFT = SEQUENCE_BITS;               // 机器号左移 6
    private const int TIMESTAMP_SHIFT = SEQUENCE_BITS + WORKER_ID_BITS; // 时间戳左移 12

    /// <summary>
    /// 本布局能发出的<b>最小 ID</b> = 2^12 = 4096(纪元后第 1 毫秒、机器 0、序列 0)。
    /// <para>由低位宽度直接派生,故改位宽它自动跟着变——这是"任何时刻都不可能更小"的结构性下界,
    /// 与 <see cref="CurrentFloor(TimeProvider?)"/>(此刻起才成立的动态下界)是两个不同的保证。</para>
    /// </summary>
    public const long MinId = 1L << TIMESTAMP_SHIFT;

    /// <summary>
    /// 默认纪元:2020-02-20 02:20:02 UTC,对齐 Yitter.IdGenerator 的默认纪元(issue #13)。
    /// <para>对齐的意义:从 Yitter 迁过来的老数据与本实现新发的 ID 落在同一量级(当前均为 15 位),
    /// 混在一张表里按 Id 排序仍是时间序;若纪元晚于 Yitter,新 ID 会比老 ID 小一个数量级,排序即错乱。</para>
    /// <para><b>对已发号的生产库修改纪元(尤其是往后挪)有撞号与乱序风险</b>,仅在老平台迁移对齐且已确认号段不重叠时通过
    /// <see cref="AdminIdOptions.Epoch"/> 覆写。</para>
    /// </summary>
    public static readonly DateTimeOffset DefaultEpoch = new(2020, 2, 20, 2, 20, 2, TimeSpan.Zero);

    /// <summary>
    /// <b>此刻起</b>使用默认纪元时雪花号今后必然 &gt;= 的动态下界(= 当前相对纪元毫秒数 &lt;&lt; 12,机器 0、序列 0 时的最小值)。
    /// <para>用途:种子固定 Id 只要在启动时严格小于这个值,就必然小于本次启动往后(时钟单调前进)产生的
    /// 任何运行时 Id,不会被未来插入撞上——用于替代写死的 <see cref="TenonSeedIds.ConsumerMax"/> 式静态上限。
    /// 不保证历史上某个更早的部署是否恰好用过这个号,但那本就是静态上限方案同样承担的风险(见 <see cref="MinId"/>)。</para>
    /// <para>纯函数,不消耗序列号、不影响生成器实例状态,可独立于 <see cref="NextId"/> 调用。</para>
    /// </summary>
    public static long CurrentFloor(TimeProvider? time = null) =>
        CurrentFloor(DefaultEpoch, time);

    /// <summary>
    /// <b>此刻起</b>使用指定纪元时雪花号今后必然 &gt;= 的动态下界(= 当前相对纪元毫秒数 &lt;&lt; 12,机器 0、序列 0 时的最小值)。
    /// </summary>
    /// <param name="epoch">雪花纪元(自动归一化为 UTC;至少需早于当前时间 1 毫秒且未超出 41 位毫秒容量)</param>
    /// <param name="time">时间源,默认系统时钟</param>
    public static long CurrentFloor(DateTimeOffset epoch, TimeProvider? time = null) =>
        ValidateEpoch(epoch, time ?? TimeProvider.System) << TIMESTAMP_SHIFT;

    /// <summary>时钟回拨的可容忍上限(毫秒)。NTP 微调通常在几毫秒内,超过视为异常环境。</summary>
    private const long MAX_CLOCK_DRIFT_MS = 5;

    private readonly long _workerId;
    private readonly DateTimeOffset _epoch;
    private readonly TimeProvider _time;
    private readonly Lock _lock = new();      // .NET 9+ 专用锁类型,比 lock(object) 语义更明确

    private long _lastTimestamp = -1;         // 上次发号的毫秒时间戳
    private long _sequence;                   // 当前毫秒内已发序列

    /// <summary>本实例使用的雪花纪元(已归一化为 UTC)。</summary>
    public DateTimeOffset Epoch => _epoch;

    /// <summary>DI 默认路径持有的机器号分配；原有独立构造器不绑定租约，值为 null。</summary>
    public WorkerIdAssignment? Assignment { get; private init; }

    /// <summary>为已确认的机器号分配创建发号器(使用默认纪元)；数据库租约由组合根先行初始化。</summary>
    public static SnowflakeIdGenerator ForAssignment(WorkerIdAssignment assignment, TimeProvider? timeProvider = null) =>
        ForAssignment(assignment, DefaultEpoch, timeProvider);

    /// <summary>为已确认的机器号分配与指定纪元创建发号器；数据库租约由组合根先行初始化。</summary>
    public static SnowflakeIdGenerator ForAssignment(
        WorkerIdAssignment assignment,
        DateTimeOffset epoch,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        return new SnowflakeIdGenerator(assignment.WorkerId, epoch, timeProvider) { Assignment = assignment };
    }

    /// <param name="workerId">
    /// 机器号(0–63)。DI 路径由组合根传入:显式 <c>TenonAdmin:Id:WorkerId</c>,
    /// 或 <see cref="WorkerIdLease"/> 抢到的槽位。
    /// </param>
    /// <param name="timeProvider">时间源,默认系统时钟;测试时可注入 FakeTimeProvider</param>
    public SnowflakeIdGenerator(long workerId = 0, TimeProvider? timeProvider = null)
        : this(workerId, DefaultEpoch, timeProvider)
    {
    }

    /// <param name="workerId">
    /// 机器号(0–63)。DI 路径由组合根传入:显式 <c>TenonAdmin:Id:WorkerId</c>,
    /// 或 <see cref="WorkerIdLease"/> 抢到的槽位。
    /// </param>
    /// <param name="epoch">雪花纪元(自动归一化为 UTC;实际发号与 <see cref="CurrentFloor(DateTimeOffset, TimeProvider?)"/> 校验其至少早于当前时间 1 毫秒且未超出 41 位毫秒容量)</param>
    /// <param name="timeProvider">时间源,默认系统时钟;测试时可注入 FakeTimeProvider</param>
    public SnowflakeIdGenerator(long workerId, DateTimeOffset epoch, TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(workerId);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(workerId, MaxWorkerId);
        _workerId = workerId;
        _time = timeProvider ?? TimeProvider.System;
        _epoch = epoch.ToUniversalTime();
    }

    /// <inheritdoc />
    public long NextId()
    {
        lock (_lock)
        {
            Assignment?.EnsureActive();
            var now = CurrentMillis();

            // 时钟回拨处理:仅在已发过号(_lastTimestamp >= 0)时生效;小幅自旋追平,大幅直接拒绝(宁可不发号也不发重号)
            if (_lastTimestamp >= 0 && now < _lastTimestamp)
            {
                var drift = _lastTimestamp - now;
                if (drift > MAX_CLOCK_DRIFT_MS)
                    throw new InvalidOperationException(
                        $"检测到时钟回拨 {drift}ms(超过容忍上限 {MAX_CLOCK_DRIFT_MS}ms),拒绝生成 ID 以避免重复。请检查服务器时钟同步。");
                now = SpinUntil(_lastTimestamp);
            }

            if (_lastTimestamp >= 0 && now == _lastTimestamp)
            {
                // 同一毫秒内:序列自增;溢出(>63)则本毫秒已发满,自旋到下一毫秒重新计数
                _sequence = (_sequence + 1) & SEQUENCE_MASK;
                if (_sequence == 0)
                    now = SpinUntil(_lastTimestamp + 1);
            }
            else
            {
                _sequence = 0; // 新的毫秒,序列归零
            }

            if (now <= 0)
                throw new InvalidOperationException(
                    $"当前 UTC 时间相对雪花纪元 {_epoch:O} 不足 1 毫秒,拒绝生成可能落入种子保留区或为负数的 ID。请检查服务器时钟与 TenonAdmin:Id:Epoch 配置。");
            if (now > MAX_TIMESTAMP)
                throw new InvalidOperationException(
                    $"当前 UTC 时间相对雪花纪元 {_epoch:O} 已超出 41 位毫秒容量上限(约 69.7 年),拒绝生成越过 2^53 的 ID。");

            _lastTimestamp = now;
            var id = (now << TIMESTAMP_SHIFT) | (_workerId << WORKER_ID_SHIFT) | _sequence;
            // 等内部锁或时钟期间可能丢租约；丢弃已计算的 ID，不能把它返回给调用者。
            Assignment?.EnsureActive();
            return id;
        }
    }

    /// <summary>校验纪元位于合法窗口内(至少早于当前时间 1ms 且未超出 41 位毫秒上限),返回相对毫秒数。</summary>
    private static long ValidateEpoch(DateTimeOffset epoch, TimeProvider time)
    {
        var epochUtc = epoch.ToUniversalTime();
        var nowUtc = time.GetUtcNow();
        var deltaTicks = nowUtc.UtcTicks - epochUtc.UtcTicks;
        // 纪元至少需早于当前时间 1ms:elapsedMs=0 会产出 0 或落入 [1, 4095] 种子保留区,负值会产出负主键。
        if (deltaTicks < TimeSpan.TicksPerMillisecond)
            throw new ArgumentOutOfRangeException(
                nameof(epoch),
                epochUtc,
                $"雪花纪元 {epochUtc:O} 不能晚于或等于当前 UTC 时间 {nowUtc:O}(至少需早于当前时间 1 毫秒)。");

        var elapsedMs = deltaTicks / TimeSpan.TicksPerMillisecond;
        if (elapsedMs > MAX_TIMESTAMP)
            throw new ArgumentOutOfRangeException(
                nameof(epoch),
                epochUtc,
                $"雪花纪元 {epochUtc:O} 距离当前 UTC 时间 {nowUtc:O} 已超出 41 位毫秒容量上限(约 69.7 年),继续发号将越过 2^53 安全整数范围。");

        return elapsedMs;
    }

    /// <summary>当前相对纪元的毫秒数(向下取整,确保早于纪元但不足 1ms 的时钟回拨仍返回负数而非 0)。</summary>
    private long CurrentMillis()
    {
        var deltaTicks = _time.GetUtcNow().UtcTicks - _epoch.UtcTicks;
        return deltaTicks >= 0
            ? deltaTicks / TimeSpan.TicksPerMillisecond
            : -((-deltaTicks + TimeSpan.TicksPerMillisecond - 1) / TimeSpan.TicksPerMillisecond);
    }

    /// <summary>自旋直到时间源到达目标毫秒(仅在序列打满或微小回拨时进入,持续微秒级)</summary>
    private long SpinUntil(long target)
    {
        long now;
        do { now = CurrentMillis(); } while (now < target);
        return now;
    }
}
