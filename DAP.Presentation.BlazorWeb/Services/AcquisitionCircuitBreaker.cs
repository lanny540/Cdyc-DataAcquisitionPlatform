using System.Collections.Concurrent;

namespace DAP.Presentation.BlazorWeb.Services;

/// <summary>
/// 采集节点熔断器：在调度器既有「失败指数退避」之上，增加「熔断隔离 + 冷却后单次试探」。
///
/// 三个状态的含义：
/// <list type="bullet">
/// <item><b>Closed（正常）</b>：按退避策略正常调度；连续失败计数累加。</item>
/// <item><b>Open（熔断）</b>：连续失败达到阈值后进入。调度器对本节点<b>跳过执行</b>——
/// 不发请求、不刷失败日志，挡的是「上游已经不可达却仍按退避节奏无限重试」的无效负载。</item>
/// <item><b>HalfOpen（试探）</b>：冷却期满后放行一次真实请求。成功即回 Closed 并清零；
/// 失败则重新 Open，冷却重新计时。</item>
/// </list>
///
/// 两条边界决策：
/// <list type="bullet">
/// <item><b>熔断不停用节点</b>：自动把 IsEnabled 置 false 会把「链路抖动」升级成
/// 「数据缺口 + 人工恢复」，代价远大于收益。隔离只作用于调度层，链路恢复即自动回归。</item>
/// <item><b>状态只在内存</b>：重启清零，先试后熔。误隔离成本 = 一次失败请求，
/// 不值得为熔断状态加一张表。</item>
/// </list>
///
/// 线程模型：调度器对同一节点的执行在同源分组内串行，但不同实例的调度循环互斥
/// 依赖数据库咨询锁——进程内并发上限为分组并行度，<see cref="ConcurrentDictionary{TKey,TValue}"/>
/// 之上的简单状态操作足够。
/// </summary>
public sealed class AcquisitionCircuitBreaker(int failureThreshold = 8, int cooldownSeconds = 900)
{
    private readonly ConcurrentDictionary<Guid, BreakerState> _states = new();

    private int FailureThreshold { get; } = Math.Max(2, failureThreshold);

    private TimeSpan Cooldown { get; } = TimeSpan.FromSeconds(Math.Max(60, cooldownSeconds));

    /// <summary>
    /// 当前处于熔断隔离（含冷却中）的节点数，供指标上报。
    /// </summary>
    public int OpenCount => _states.Values.Count(state => state.OpenedAt is not null);

    /// <summary>
    /// 判定本调度周期是否应放行该节点。冷却结束后返回 true 的那次调用即半开试探。
    /// </summary>
    /// <param name="definitionId">采集节点标识。</param>
    /// <param name="now">当前时刻（调度器统一时钟）。</param>
    /// <returns>true 表示应执行；false 表示熔断跳过。</returns>
    public bool ShouldDispatch(Guid definitionId, DateTimeOffset now)
    {
        if (!_states.TryGetValue(definitionId, out BreakerState? state) || state.OpenedAt is null)
        {
            return true;
        }

        if (state.ProbeInFlight)
        {
            // 已放行的半开试探尚未返回：其余周期一律跳过，试探结果回来前不打第二枪。
            return false;
        }

        if (now - state.OpenedAt < Cooldown)
        {
            return false;
        }

        state.ProbeInFlight = true;
        return true;
    }

    /// <summary>
    /// 回报一次执行结果，推进状态机。
    /// </summary>
    /// <param name="definitionId">采集节点标识。</param>
    /// <param name="success">是否成功。</param>
    /// <param name="now">当前时刻。</param>
    /// <returns>状态迁移说明（null = 无迁移）；调用方据此打「一条」状态转变日志，而不是每次失败都刷。</returns>
    public string? OnResult(Guid definitionId, bool success, DateTimeOffset now)
    {
        if (success)
        {
            if (_states.TryRemove(definitionId, out BreakerState? removed) && removed.OpenedAt is not null)
            {
                return "采集节点熔断恢复，恢复自动调度。";
            }

            return null;
        }

        BreakerState state = _states.GetOrAdd(definitionId, _ => new BreakerState());
        state.ConsecutiveFailures++;
        state.ProbeInFlight = false;

        if (state.OpenedAt is not null)
        {
            // 半开试探失败或 Open 期间迟到的失败：冷却重新计时。
            state.OpenedAt = now;
            return null;
        }

        if (state.ConsecutiveFailures < FailureThreshold)
        {
            return null;
        }

        state.OpenedAt = now;
        return $"采集节点连续失败 {state.ConsecutiveFailures} 次，熔断隔离 {Cooldown.TotalMinutes:0} 分钟后自动试探。";
    }

    private sealed class BreakerState
    {
        public int ConsecutiveFailures;
        public DateTimeOffset? OpenedAt;
        public bool ProbeInFlight;
    }
}
