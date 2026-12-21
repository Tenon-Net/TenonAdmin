using TenonAdmin.Core;

namespace TenonAdmin.Tests;

/// <summary>
/// 雪花 ID 布局(§2.2)。核心不变量:生成的 long 主键必须恒 &lt; 2^53(JS Number.MAX_SAFE_INTEGER),
/// 否则前端按数字解析 long 会丢精度——曾因低位用 22 bit(经典 Twitter 布局)使 ID 从纪元起 25 天就越界,
/// 角色授权保存等携带新建 ID 的请求静默失败。低位固定 12 bit(机器 6 + 序列 6)锁死此保证。
/// </summary>
public class SnowflakeIdGeneratorTests
{
    private const long JsMaxSafeInteger = 1L << 53; // 9,007,199,254,740,992

    /// <summary>固定时钟,只为把发号时间推到纪元寿命的两端做边界断言(避免引入 FakeTimeProvider 包)。</summary>
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public void Parallel_burst_ids_are_unique()
    {
        var gen = new SnowflakeIdGenerator(workerId: 0);
        var ids = new long[120_000];
        Parallel.For(0, ids.Length, new ParallelOptions { MaxDegreeOfParallelism = 32 }, i =>
        {
            ids[i] = gen.NextId();
        });

        Assert.Equal(ids.Length, ids.Distinct().Count());
        Assert.All(ids, id => Assert.True(id > 0 && id < JsMaxSafeInteger));
    }

    [Fact]
    public void Ids_today_are_js_safe_and_unique()
    {
        var gen = new SnowflakeIdGenerator(workerId: 63); // 最大机器号,低位取满
        var seen = new HashSet<long>();
        for (var i = 0; i < 20_000; i++)
        {
            var id = gen.NextId();
            Assert.True(id > 0 && id < JsMaxSafeInteger, $"ID {id} 越过 2^53");
            Assert.True(seen.Add(id), $"ID {id} 重复");
        }
    }

    [Fact]
    public void Ids_stay_js_safe_at_end_of_epoch_lifetime()
    {
        // 纪元 2020-02-20 + ~69 年,接近 41 位毫秒上限(约 2089-10 到顶);此处 ID 最接近 2^53,是最严苛的边界
        var nearEnd = new DateTimeOffset(2089, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var gen = new SnowflakeIdGenerator(workerId: 63, timeProvider: new FixedTime(nearEnd));
        var id = gen.NextId();
        Assert.True(id < JsMaxSafeInteger, $"纪元末 ID {id} 越过 2^53——低位被加宽了?");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(64)] // 6 bit 机器号上限为 63
    public void Worker_id_out_of_range_throws(long workerId)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SnowflakeIdGenerator(workerId));
    }

    /// <summary>可拨动时钟,用于测试运行时跨过 41 位上限或纪元边界。</summary>
    private sealed class MutableTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void Max_worker_id_is_six_bits()
    {
        Assert.Equal(63, SnowflakeIdGenerator.MaxWorkerId);
        _ = new SnowflakeIdGenerator(SnowflakeIdGenerator.MaxWorkerId);
    }

    [Fact]
    public void Default_epoch_matches_yitter_baseline()
    {
        var expected = new DateTimeOffset(2020, 2, 20, 2, 20, 2, TimeSpan.Zero);
        Assert.Equal(expected, SnowflakeIdGenerator.DefaultEpoch);
        Assert.Equal(expected, new SnowflakeIdGenerator(workerId: 0).Epoch);
    }

    [Fact]
    public void Custom_epoch_generates_expected_layout_and_normalizes_to_utc()
    {
        var epochUtc = new DateTimeOffset(2025, 3, 4, 0, 0, 0, TimeSpan.Zero);
        var epochPlus8 = new DateTimeOffset(2025, 3, 4, 8, 0, 0, TimeSpan.FromHours(8));
        var now = new DateTimeOffset(2026, 12, 21, 0, 0, 0, TimeSpan.Zero);
        var clock = new FixedTime(now);

        var genUtc = new SnowflakeIdGenerator(workerId: 1, epoch: epochUtc, timeProvider: clock);
        var genPlus8 = new SnowflakeIdGenerator(workerId: 1, epoch: epochPlus8, timeProvider: clock);

        Assert.Equal(epochUtc, genUtc.Epoch);
        Assert.Equal(epochUtc, genPlus8.Epoch);
        Assert.Equal(TimeSpan.Zero, genPlus8.Epoch.Offset);

        var elapsedMs = (long)(now - epochUtc).TotalMilliseconds;
        var expectedFloor = elapsedMs << 12;
        var expectedId = expectedFloor | (1L << 6);

        Assert.Equal(expectedFloor, SnowflakeIdGenerator.CurrentFloor(epochUtc, clock));
        Assert.Equal(expectedFloor, SnowflakeIdGenerator.CurrentFloor(epochPlus8, clock));
        Assert.Equal(expectedId, genUtc.NextId());
        Assert.Equal(expectedId, genPlus8.NextId());
    }

    [Fact]
    public void ForAssignment_preserves_custom_epoch_and_assignment()
    {
        var epoch = new DateTimeOffset(2025, 3, 4, 0, 0, 0, TimeSpan.Zero);
        var now = new DateTimeOffset(2026, 12, 21, 0, 0, 0, TimeSpan.Zero);
        using var assignment = WorkerIdAssignment.Resolve(new AdminIdOptions { WorkerId = 5 });

        var gen = SnowflakeIdGenerator.ForAssignment(assignment, epoch, new FixedTime(now));

        Assert.Same(assignment, gen.Assignment);
        Assert.Equal(epoch, gen.Epoch);
        var expectedId = (((long)(now - epoch).TotalMilliseconds) << 12) | (5L << 6);
        Assert.Equal(expectedId, gen.NextId());
    }

    [Fact]
    public void Epoch_exact_boundaries_are_accepted()
    {
        var epoch = new DateTimeOffset(2025, 3, 4, 0, 0, 0, TimeSpan.Zero);

        // 下界: 恰好晚于纪元 1ms, 产出的最小 ID 等于 MinId(4096)
        var atMin = new FixedTime(epoch.AddMilliseconds(1));
        Assert.Equal(SnowflakeIdGenerator.MinId, SnowflakeIdGenerator.CurrentFloor(epoch, atMin));
        Assert.Equal(SnowflakeIdGenerator.MinId, new SnowflakeIdGenerator(0, epoch, atMin).NextId());

        // 上界: 恰好等于 41 位毫秒上限 (2^41 - 1), 最大机器号下仍严格 < 2^53
        const long maxElapsedMs = (1L << 41) - 1;
        var atMax = new FixedTime(epoch.AddMilliseconds(maxElapsedMs));
        var idAtMax = new SnowflakeIdGenerator(63, epoch, atMax).NextId();
        Assert.True(idAtMax > 0 && idAtMax < JsMaxSafeInteger);
    }

    [Fact]
    public void Invalid_epoch_throws_on_next_id_and_current_floor()
    {
        var now = new DateTimeOffset(2026, 12, 21, 0, 0, 0, TimeSpan.Zero);
        var clock = new FixedTime(now);
        const long overflowMs = 1L << 41;

        DateTimeOffset[] invalidEpochs =
        [
            now.AddSeconds(1),                               // 未来纪元
            now.AddMilliseconds(1),                          // 未来恰好 1ms(验证不误判为 _lastTimestamp=-1 回拨)
            now,                                             // 等于当前时刻(elapsedMs == 0)
            now.AddTicks(-TimeSpan.TicksPerMillisecond / 2), // 早于当前不足 1ms
            now.AddMilliseconds(-overflowMs),                // 超过 41 位毫秒容量上限
        ];

        foreach (var badEpoch in invalidEpochs)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => SnowflakeIdGenerator.CurrentFloor(badEpoch, clock));
            var gen = new SnowflakeIdGenerator(0, badEpoch, clock);
            Assert.Throws<InvalidOperationException>(() => gen.NextId());
        }
    }

    [Fact]
    public void NextId_rejects_runtime_clock_crossing_41bit_limit()
    {
        var epoch = new DateTimeOffset(2025, 3, 4, 0, 0, 0, TimeSpan.Zero);
        const long maxElapsedMs = (1L << 41) - 1;
        var clock = new MutableTime(epoch.AddMilliseconds(maxElapsedMs));
        var gen = new SnowflakeIdGenerator(63, epoch, clock);

        Assert.True(gen.NextId() < JsMaxSafeInteger);

        clock.Now = epoch.AddMilliseconds(maxElapsedMs + 1);
        Assert.Throws<InvalidOperationException>(() => gen.NextId());
    }
}
