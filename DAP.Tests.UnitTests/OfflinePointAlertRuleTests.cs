using DAP.Presentation.BlazorWeb.Services.Alerting;

namespace DAP.Tests.UnitTests;

/// <summary>
/// 离线判定规则与告警冷却跟踪测试。
/// </summary>
public class OfflinePointAlertRuleTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void 启用且超阈值无成功通信判为离线()
    {
        Assert.True(OfflinePointAlertRule.IsOffline(
            isEnabled: true,
            lastSuccessfulCommunicationAt: Now.AddMinutes(-16),
            now: Now,
            offlineMinutes: 15));
    }

    [Fact]
    public void 恰好达到阈值不算离线()
    {
        // 「超过 15 分钟」才是离线：等于 15 分钟不算——边界不重叠，避免临界抖动。
        Assert.False(OfflinePointAlertRule.IsOffline(
            isEnabled: true,
            lastSuccessfulCommunicationAt: Now.AddMinutes(-15),
            now: Now,
            offlineMinutes: 15));
    }

    [Fact]
    public void 阈值内成功通信不告警()
    {
        Assert.False(OfflinePointAlertRule.IsOffline(
            isEnabled: true,
            lastSuccessfulCommunicationAt: Now.AddMinutes(-10),
            now: Now,
            offlineMinutes: 15));
    }

    [Fact]
    public void 停用点位不告警()
    {
        Assert.False(OfflinePointAlertRule.IsOffline(
            isEnabled: false,
            lastSuccessfulCommunicationAt: Now.AddHours(-3),
            now: Now,
            offlineMinutes: 15));
    }

    [Fact]
    public void 从未成功通信的点位不告警()
    {
        // 新建点位还没跑第一轮采集：立即告警只会制造噪音。
        Assert.False(OfflinePointAlertRule.IsOffline(
            isEnabled: true,
            lastSuccessfulCommunicationAt: null,
            now: Now,
            offlineMinutes: 15));
    }

    [Fact]
    public void 阈值至少为一分钟()
    {
        // 传 0/负数按 1 分钟计：防止配置失误让所有点位永远离线。
        Assert.True(OfflinePointAlertRule.IsOffline(
            isEnabled: true,
            lastSuccessfulCommunicationAt: Now.AddMinutes(-2),
            now: Now,
            offlineMinutes: 0));
    }
}

/// <summary>
/// 告警冷却跟踪测试。
/// </summary>
public class AlertCooldownTrackerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void 首次告警放行冷却期内拦截()
    {
        AlertCooldownTracker tracker = new();
        Guid pointId = Guid.NewGuid();

        Assert.True(tracker.ShouldNotify(pointId, Now, 30));
        Assert.False(tracker.ShouldNotify(pointId, Now.AddMinutes(29), 30));
        // 冷却期满：持续离线再提醒一次。
        Assert.True(tracker.ShouldNotify(pointId, Now.AddMinutes(31), 30));
    }

    [Fact]
    public void 多点位冷却互不影响()
    {
        AlertCooldownTracker tracker = new();
        Guid first = Guid.NewGuid();
        Guid second = Guid.NewGuid();

        Assert.True(tracker.ShouldNotify(first, Now, 30));
        Assert.True(tracker.ShouldNotify(second, Now.AddMinutes(1), 30));
        Assert.False(tracker.ShouldNotify(first, Now.AddMinutes(2), 30));
        Assert.False(tracker.ShouldNotify(second, Now.AddMinutes(2), 30));
    }

    [Fact]
    public void 恢复后清除冷却使再次离线立即通知()
    {
        AlertCooldownTracker tracker = new();
        Guid pointId = Guid.NewGuid();

        Assert.True(tracker.ShouldNotify(pointId, Now, 30));

        // 恢复：冷却清零。
        tracker.Clear(pointId);

        // 再次离线：新故障周期立即通知，不吃上一轮冷却。
        Assert.True(tracker.ShouldNotify(pointId, Now.AddMinutes(5), 30));
    }

    [Fact]
    public void 冷却分钟数至少为一分钟()
    {
        AlertCooldownTracker tracker = new();
        Guid pointId = Guid.NewGuid();

        Assert.True(tracker.ShouldNotify(pointId, Now, 0));
        // 传 0 按 1 分钟计：30 秒后仍在冷却内。
        Assert.False(tracker.ShouldNotify(pointId, Now.AddSeconds(30), 0));
    }
}
