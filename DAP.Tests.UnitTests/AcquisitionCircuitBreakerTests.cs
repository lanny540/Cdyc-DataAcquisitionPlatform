using DAP.Presentation.BlazorWeb.Services;

namespace DAP.Tests.UnitTests;

/// <summary>
/// 采集熔断器状态机测试：Closed → Open（跳过）→ 冷却期满半开试探 → 成功恢复 / 失败重开。
/// </summary>
public class AcquisitionCircuitBreakerTests
{
    private static readonly Guid NodeA = Guid.Parse("10000000-0000-0000-0000-000000000001");

    private static readonly Guid NodeB = Guid.Parse("20000000-0000-0000-0000-000000000002");

    [Fact]
    public void Closed_期间失败未达阈值时不拦截()
    {
        AcquisitionCircuitBreaker breaker = new(failureThreshold: 3, cooldownSeconds: 60);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        Assert.True(breaker.ShouldDispatch(NodeA, now));

        breaker.OnResult(NodeA, success: false, now);
        breaker.OnResult(NodeA, success: false, now);

        // 只失败 2 次（阈值 3）：仍放行。
        Assert.True(breaker.ShouldDispatch(NodeA, now));
        Assert.Equal(0, breaker.OpenCount);
    }

    [Fact]
    public void 连续失败达到阈值后熔断并跳过执行()
    {
        AcquisitionCircuitBreaker breaker = new(failureThreshold: 2, cooldownSeconds: 60);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        breaker.OnResult(NodeA, success: false, now);
        string? transition = breaker.OnResult(NodeA, success: false, now);

        Assert.NotNull(transition);
        Assert.Contains("熔断", transition);
        Assert.False(breaker.ShouldDispatch(NodeA, now.AddSeconds(1)));
        Assert.Equal(1, breaker.OpenCount);
    }

    [Fact]
    public void 熔断冷却期内持续跳过且不重复记状态转变日志()
    {
        AcquisitionCircuitBreaker breaker = new(failureThreshold: 2, cooldownSeconds: 60);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        breaker.OnResult(NodeA, success: false, now);
        Assert.NotNull(breaker.OnResult(NodeA, success: false, now));

        // 冷却期内的跳过不应产出新的状态转变说明（避免每轮刷日志）。
        for (int tick = 1; tick <= 5; tick++)
        {
            Assert.False(breaker.ShouldDispatch(NodeA, now.AddSeconds(tick)));
        }

        // Open 状态下迟到的失败回报：冷却重计但不再次触发转变日志。
        Assert.Null(breaker.OnResult(NodeA, success: false, now.AddSeconds(3)));
        Assert.False(breaker.ShouldDispatch(NodeA, now.AddSeconds(62)));
    }

    [Fact]
    public void 冷却期满放行一次半开试探且试探未返回前不放行第二次()
    {
        AcquisitionCircuitBreaker breaker = new(failureThreshold: 2, cooldownSeconds: 60);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        breaker.OnResult(NodeA, success: false, now);
        breaker.OnResult(NodeA, success: false, now);

        // 冷却结束（60 秒）：第一次询问放行试探。
        Assert.True(breaker.ShouldDispatch(NodeA, now.AddSeconds(61)));

        // 试探尚未回报结果：后续周期不放行（不打第二枪）。
        Assert.False(breaker.ShouldDispatch(NodeA, now.AddSeconds(62)));
        Assert.False(breaker.ShouldDispatch(NodeA, now.AddSeconds(70)));
    }

    [Fact]
    public void 半开试探成功后恢复为正常调度并清零失败计数()
    {
        AcquisitionCircuitBreaker breaker = new(failureThreshold: 2, cooldownSeconds: 60);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        breaker.OnResult(NodeA, success: false, now);
        breaker.OnResult(NodeA, success: false, now);
        Assert.Equal(1, breaker.OpenCount);

        // 冷却期满 → 放行试探 → 成功。
        Assert.True(breaker.ShouldDispatch(NodeA, now.AddSeconds(61)));
        string? transition = breaker.OnResult(NodeA, success: true, now.AddSeconds(62));

        Assert.NotNull(transition);
        Assert.Contains("恢复", transition);
        Assert.Equal(0, breaker.OpenCount);

        // 恢复后立即可调度；失败计数清零（再失败 1 次不会立刻熔断）。
        Assert.True(breaker.ShouldDispatch(NodeA, now.AddSeconds(63)));
        Assert.Null(breaker.OnResult(NodeA, success: false, now.AddSeconds(64)));
        Assert.True(breaker.ShouldDispatch(NodeA, now.AddSeconds(65)));
    }

    [Fact]
    public void 半开试探失败后重新熔断并重新计时冷却()
    {
        AcquisitionCircuitBreaker breaker = new(failureThreshold: 2, cooldownSeconds: 60);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        breaker.OnResult(NodeA, success: false, now);
        breaker.OnResult(NodeA, success: false, now);

        // 冷却期满放行试探，试探失败。
        Assert.True(breaker.ShouldDispatch(NodeA, now.AddSeconds(61)));
        breaker.OnResult(NodeA, success: false, now.AddSeconds(62));

        // 重新熔断：距试探失败 59 秒内仍跳过，60 秒后才再次试探。
        Assert.False(breaker.ShouldDispatch(NodeA, now.AddSeconds(120)));
        Assert.True(breaker.ShouldDispatch(NodeA, now.AddSeconds(122)));
    }

    [Fact]
    public void 成功会清零未熔断节点的失败计数()
    {
        AcquisitionCircuitBreaker breaker = new(failureThreshold: 3, cooldownSeconds: 60);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        breaker.OnResult(NodeA, success: false, now);
        breaker.OnResult(NodeA, success: false, now);
        breaker.OnResult(NodeA, success: true, now);
        breaker.OnResult(NodeA, success: false, now);

        // 成功清零后只累计了 1 次失败，不应熔断。
        Assert.True(breaker.ShouldDispatch(NodeA, now.AddSeconds(1)));
        Assert.Equal(0, breaker.OpenCount);
    }

    [Fact]
    public void 多节点状态互不影响()
    {
        AcquisitionCircuitBreaker breaker = new(failureThreshold: 2, cooldownSeconds: 60);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        breaker.OnResult(NodeA, success: false, now);
        breaker.OnResult(NodeA, success: false, now);

        Assert.Equal(1, breaker.OpenCount);
        Assert.False(breaker.ShouldDispatch(NodeA, now.AddSeconds(1)));
        Assert.True(breaker.ShouldDispatch(NodeB, now.AddSeconds(1)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void 阈值与冷却时间有下限保护(int degenerateValue)
    {
        AcquisitionCircuitBreaker breaker = new(degenerateValue, degenerateValue);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        // 下限保护后（阈值≥2、冷却≥60s）：单次失败不应熔断。
        breaker.OnResult(NodeA, success: false, now);
        Assert.True(breaker.ShouldDispatch(NodeA, now.AddSeconds(1)));
    }
}
