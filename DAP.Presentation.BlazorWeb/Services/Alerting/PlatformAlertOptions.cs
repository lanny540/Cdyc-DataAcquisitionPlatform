namespace DAP.Presentation.BlazorWeb.Services.Alerting;

/// <summary>
/// 平台告警配置。
///
/// 默认关闭：通知依赖外部 webhook 地址，没有配置时启动告警服务只会空转；
/// 部署时在 appsettings 配置 <c>PlatformAlerts:WebhookUrl</c> 并把 <c>Enabled</c> 置 true。
/// </summary>
public sealed class PlatformAlertOptions
{
    public const string SectionName = "PlatformAlerts";

    /// <summary>是否启用告警评估。默认 false：先配置 webhook 再打开。</summary>
    public bool Enabled { get; set; }

    /// <summary>通知接收地址（webhook）。企业微信/钉钉/飞书群机器人或自建接收端。</summary>
    public string WebhookUrl { get; set; } = string.Empty;

    /// <summary>离线判定分钟数：启用点位超过该时长无成功通信即判离线。</summary>
    public int OfflineMinutes { get; set; } = 15;

    /// <summary>评估周期秒数。</summary>
    public int RecheckSeconds { get; set; } = 60;

    /// <summary>同一点位重复通知的冷却分钟数：持续离线只提醒一次，冷却期满仍未恢复再提醒。</summary>
    public int CooldownMinutes { get; set; } = 30;

    /// <summary>Raw 窗口积压超过该时长时通知；不改变数据陈旧的周期口径。</summary>
    public int RawBacklogMinutes { get; set; } = 30;
}
