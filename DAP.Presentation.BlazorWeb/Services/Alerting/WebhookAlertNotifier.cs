using System.Text;
using System.Text.Json;
using DAP.Core.Domain.Entities;
using DAP.Infrastructure.DataAccess.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DAP.Presentation.BlazorWeb.Services.Alerting;

/// <summary>
/// 告警通知管道抽象：评估器只依赖此接口，测试与未来的通知渠道（邮件、站内信）在此替换。
/// </summary>
public interface IAlertNotifier
{
    /// <summary>
    /// 发送一条告警通知。
    /// </summary>
    /// <param name="title">标题（如「采集点离线告警」）。</param>
    /// <param name="text">正文（多行纯文本）。</param>
    /// <param name="isRecovery">是否为恢复通知。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>表示异步操作的任务。</returns>
    Task SendAsync(string title, string text, bool isRecovery, CancellationToken cancellationToken = default);
}

/// <summary>
/// Webhook 通知实现：POST 一段 JSON 到配置地址。
///
/// 载荷格式是平台间通用最小集（title/text/severity/source），没有绑定任何具体 IM 平台：
/// 企业微信/钉钉/飞书机器人的字段名各不相同，在接收端做一次转发即可适配；
/// 绑死某一家的格式会让换平台变成代码改动。
///
/// 失败只记日志：通知管道属于旁路，任何故障都不能影响采集与 Web 服务本身。
/// </summary>
public sealed class WebhookAlertNotifier(
    IHttpClientFactory httpClientFactory,
    IOptions<PlatformAlertOptions> options,
    ILogger<WebhookAlertNotifier> logger) : IAlertNotifier
{
    /// <summary>通知用 HTTP 客户端名（注册见 DI 服务集合扩展，短超时：旁路管道不值得长等待）。</summary>
    public const string HttpClientName = "AlertWebhook";

    public async Task SendAsync(string title, string text, bool isRecovery, CancellationToken cancellationToken = default)
    {
        string webhookUrl = options.Value.WebhookUrl;

        if (string.IsNullOrWhiteSpace(webhookUrl))
        {
            logger.LogWarning("告警通知已评估但未配置 WebhookUrl，本次通知丢弃：{Title}", title);
            return;
        }

        try
        {
            HttpClient client = httpClientFactory.CreateClient(HttpClientName);

            using StringContent payload = new(
                JsonSerializer.Serialize(new
                {
                    title,
                    text,
                    severity = isRecovery ? "recovery" : "warning",
                    source = "dap-collect-platform"
                }),
                Encoding.UTF8,
                "application/json");

            using HttpResponseMessage response = await client.PostAsync(webhookUrl, payload, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("告警通知 webhook 返回 {StatusCode}，通知可能未送达：{Title}",
                    (int)response.StatusCode, title);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "告警通知发送失败（接收端不可达），不影响平台运行：{Title}", title);
        }
    }
}

/// <summary>
/// 告警评估后台服务：周期扫描启用点位的成功通信时间，离线/恢复事件经通知管道发出。
///
/// 与采集调度器的关系：调度器的熔断只管「不发无效请求」，这里是「有人需要知道链路断了」。
/// 两者口径不同（熔断看连续失败次数，告警看成功通信距今时长），互相独立。
/// </summary>
public sealed class AcquisitionAlertEvaluator(
    IServiceScopeFactory serviceScopeFactory,
    IOptions<PlatformAlertOptions> options,
    IAlertNotifier notifier,
    ILogger<AcquisitionAlertEvaluator> logger) : BackgroundService
{
    private readonly PlatformAlertOptions _options = options.Value;
    private readonly AlertCooldownTracker _cooldown = new();
    private readonly HashSet<Guid> _knownOffline = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            logger.LogInformation("平台告警评估已禁用（PlatformAlerts:Enabled=false）。");
            return;
        }

        int recheckSeconds = Math.Max(15, _options.RecheckSeconds);
        logger.LogInformation(
            "平台告警评估已启动：离线阈值 {OfflineMinutes} 分钟，评估周期 {RecheckSeconds} 秒，重复通知冷却 {CooldownMinutes} 分钟。",
            _options.OfflineMinutes,
            recheckSeconds,
            _options.CooldownMinutes);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await EvaluateOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "平台告警评估周期执行失败。");
            }

            await Task.Delay(TimeSpan.FromSeconds(recheckSeconds), stoppingToken);
        }
    }

    private async Task EvaluateOnceAsync(CancellationToken cancellationToken)
    {
        List<CollectionPointSnapshot> points = await LoadPointSnapshotsAsync(cancellationToken);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        int offlineMinutes = _options.OfflineMinutes;

        HashSet<Guid> offlineNow = points
            .Where(point => OfflinePointAlertRule.IsOffline(point.IsEnabled, point.LastSuccessfulCommunicationAt, now, offlineMinutes))
            .Select(point => point.Id)
            .ToHashSet();

        await NotifyNewOfflineAsync(points, offlineNow, now, cancellationToken);
        await NotifyRecoveredAsync(points, offlineNow, now, cancellationToken);

        _knownOffline.Clear();
        _knownOffline.UnionWith(offlineNow);
    }

    private async Task NotifyNewOfflineAsync(
        List<CollectionPointSnapshot> points,
        HashSet<Guid> offlineNow,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        foreach (CollectionPointSnapshot point in points.Where(point => offlineNow.Contains(point.Id)))
        {
            if (!_knownOffline.Contains(point.Id) &&
                _cooldown.ShouldNotify(point.Id, now, _options.CooldownMinutes))
            {
                await notifier.SendAsync(
                    "采集点离线告警",
                    $"点位 {point.Code}（{point.Name}）已超过 {_options.OfflineMinutes} 分钟无成功通信，最后成功于 {point.LastSuccessfulCommunicationAt:yyyy-MM-dd HH:mm:ss}。"
                    + (string.IsNullOrWhiteSpace(point.LastError) ? string.Empty : $"最近错误：{point.LastError}"),
                    isRecovery: false,
                    cancellationToken: cancellationToken);
            }
        }
    }

    private async Task NotifyRecoveredAsync(
        List<CollectionPointSnapshot> points,
        HashSet<Guid> offlineNow,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        foreach (CollectionPointSnapshot point in points.Where(point =>
                     _knownOffline.Contains(point.Id) && !offlineNow.Contains(point.Id)))
        {
            _cooldown.Clear(point.Id);

            await notifier.SendAsync(
                "采集点恢复通知",
                $"点位 {point.Code}（{point.Name}）通信已恢复，最近成功通信于 {point.LastSuccessfulCommunicationAt:yyyy-MM-dd HH:mm:ss}。",
                isRecovery: true,
                cancellationToken: cancellationToken);
        }
    }

    private async Task<List<CollectionPointSnapshot>> LoadPointSnapshotsAsync(CancellationToken cancellationToken)
    {
        // 评估器是 singleton，DbContext 是 scoped：必须自开 scope，不能注入。
        await using AsyncServiceScope scope = serviceScopeFactory.CreateAsyncScope();
        DataAcquisitionPlatformDbContext db =
            scope.ServiceProvider.GetRequiredService<DataAcquisitionPlatformDbContext>();

        return await db.CollectionPoints
            .AsNoTracking()
            .Select(point => new CollectionPointSnapshot(
                point.Id,
                point.Code,
                point.Name,
                point.IsEnabled,
                point.LastSuccessfulCommunicationAt,
                point.LastError))
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// 点位告警快照：只取评估所需列，避免跟踪整实体。
    /// </summary>
    private sealed record CollectionPointSnapshot(
        Guid Id,
        string Code,
        string Name,
        bool IsEnabled,
        DateTimeOffset? LastSuccessfulCommunicationAt,
        string? LastError);
}
