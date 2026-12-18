using DAP.Core.Domain.Entities;

namespace DAP.Presentation.BlazorWeb.Services.Alerting;

/// <summary>
/// 离线判定规则：纯函数，不持有状态，口径变更在这里逐条断言。
///
/// 口径说明：
/// <list type="bullet">
/// <item>只评估启用点位——已停用的点位「不在线」是配置使然，不是故障。</item>
/// <item>「离线」= 最近一次成功通信早于阈值。不看 CommunicationStatus 文本：
/// 该文本由采集链路回写，断链期间可能停留在「在线」；LastSuccessfulCommunicationAt
/// 才是唯一可审计的事实。</item>
/// <item>从未成功通信过的启用点位（lastSuccessfulCommunicationAt 为 null）不告警：
/// 常见于刚登记还没跑第一轮采集的点位，立即告警只会制造噪音。</item>
/// </list>
/// </summary>
public static class OfflinePointAlertRule
{
    /// <summary>
    /// 判定点位当前是否离线。
    /// </summary>
    /// <param name="isEnabled">点位是否启用。</param>
    /// <param name="lastSuccessfulCommunicationAt">最近一次成功通信时刻；从未成功为 null。</param>
    /// <param name="now">当前时刻。</param>
    /// <param name="offlineMinutes">离线阈值（分钟）。</param>
    /// <returns>true 表示需要告警。</returns>
    public static bool IsOffline(
        bool isEnabled,
        DateTimeOffset? lastSuccessfulCommunicationAt,
        DateTimeOffset now,
        int offlineMinutes)
    {
        if (!isEnabled || lastSuccessfulCommunicationAt is not { } lastSuccess)
        {
            return false;
        }

        return now - lastSuccess > TimeSpan.FromMinutes(Math.Max(1, offlineMinutes));
    }
}

/// <summary>
/// 告警冷却跟踪：同一点位在冷却期内不重复通知，持续离线冷却期满再提醒一次。
/// 进程内存实现——重启后冷却清零，最多多收一条提醒，不值得为此建表。
/// </summary>
public sealed class AlertCooldownTracker
{
    private readonly Dictionary<Guid, DateTimeOffset> _lastNotified = new();
    private readonly object _gate = new();

    /// <summary>
    /// 判定该点位本次告警是否应发送（并占用冷却窗口）。
    /// </summary>
    /// <param name="pointId">点位标识。</param>
    /// <param name="now">当前时刻。</param>
    /// <param name="cooldownMinutes">冷却分钟数。</param>
    /// <returns>true 表示应发送。</returns>
    public bool ShouldNotify(Guid pointId, DateTimeOffset now, int cooldownMinutes)
    {
        lock (_gate)
        {
            if (_lastNotified.TryGetValue(pointId, out DateTimeOffset lastNotified)
                && now - lastNotified < TimeSpan.FromMinutes(Math.Max(1, cooldownMinutes)))
            {
                return false;
            }

            _lastNotified[pointId] = now;
            return true;
        }
    }

    /// <summary>
    /// 恢复后清除冷却记录：再次离线时立即通知（新故障周期，不该吃上一轮的冷却）。
    /// </summary>
    /// <param name="pointId">点位标识。</param>
    public void Clear(Guid pointId)
    {
        lock (_gate)
        {
            _lastNotified.Remove(pointId);
        }
    }
}

