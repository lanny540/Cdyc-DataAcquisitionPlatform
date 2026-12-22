using System.Text;
using System.Text.Json;
using DAP.Core.Domain.Entities;
using DAP.Core.Shared.Catalog;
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
    /// <returns>通知是否成功发送。</returns>
    Task<bool> SendAsync(string title, string text, bool isRecovery, CancellationToken cancellationToken = default);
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

    public async Task<bool> SendAsync(string title, string text, bool isRecovery,
        CancellationToken cancellationToken = default)
    {
        string webhookUrl = options.Value.WebhookUrl;

        if (string.IsNullOrWhiteSpace(webhookUrl))
        {
            logger.LogWarning("告警通知已评估但未配置 WebhookUrl，稍后将重试：{Title}", title);
            return false;
        }

        try
        {
            HttpClient client = httpClientFactory.CreateClient(HttpClientName);

            using StringContent payload = new(
                JsonSerializer.Serialize(new
                {
                    title, text, severity = isRecovery ? "recovery" : "warning", source = "dap-collect-platform"
                }),
                Encoding.UTF8,
                "application/json");

            using HttpResponseMessage response = await client.PostAsync(webhookUrl, payload, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("告警通知 webhook 返回 {StatusCode}，通知可能未送达：{Title}",
                    (int)response.StatusCode, title);
            }

            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "告警通知发送失败（接收端不可达），不影响平台运行：{Title}", title);
            return false;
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
    ILogger<AcquisitionAlertEvaluator> logger,
    PlatformAdvisoryLock? advisoryLock = null) : BackgroundService
{
    private readonly PlatformAlertOptions _options = options.Value;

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

    internal async Task EvaluateOnceAsync(CancellationToken cancellationToken)
    {
        await using IAsyncDisposable? lockHandle = advisoryLock is null
            ? null : await advisoryLock.TryAcquireAsync("collection-alert-evaluation", cancellationToken);
        if (advisoryLock is not null && lockHandle is null)
        {
            return;
        }

        List<CollectionPointSnapshot> points = await LoadPointSnapshotsAsync(cancellationToken);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        List<CollectionAlertSignal> signals = points.Where(point => point.IsEnabled)
            .Select(point => new CollectionAlertSignal(point.Id, "offline", point.Code, "采集点离线",
                OfflinePointAlertRule.IsOffline(true, point.LastSuccessfulCommunicationAt, now, _options.OfflineMinutes)))
            .ToList();
        List<CollectionHealthSnapshot> nodes = await LoadCollectionHealthAsync(cancellationToken);
        foreach (CollectionHealthSnapshot node in nodes)
        {
            signals.Add(new(node.Id, "never", node.Code, "采集节点尚未成功通信",
                CollectionHealthAlertRule.IsNeverCommunicated(node.LastCommunication, node.ConfiguredAt, now,
                    node.IntervalSeconds)));
            signals.Add(new(node.Id, "stale", node.Code, "采集数据陈旧",
                CollectionHealthAlertRule.IsStale(node.LatestSourceTime, node.ConfiguredAt, now, node.IntervalSeconds)));
            signals.Add(new(node.Id, "backlog", node.Code, "Historian 原始窗口积压",
                CollectionHealthAlertRule.HasRawBacklog(node.ReadThrough, now, _options.RawBacklogMinutes)));
        }

        await using AsyncServiceScope scope = serviceScopeFactory.CreateAsyncScope();
        DataAcquisitionPlatformDbContext db =
            scope.ServiceProvider.GetRequiredService<DataAcquisitionPlatformDbContext>();
        await new CollectionAlertLedger(db, notifier).EvaluateAsync(signals, now, _options.CooldownMinutes,
            cancellationToken);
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

    private async Task<List<CollectionHealthSnapshot>> LoadCollectionHealthAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = serviceScopeFactory.CreateAsyncScope();
        DataAcquisitionPlatformDbContext db =
            scope.ServiceProvider.GetRequiredService<DataAcquisitionPlatformDbContext>();
        return await db.ManagedDataDefinitions.AsNoTracking()
            .Where(node => node.IsEnabled &&
                           (node.AcquisitionType == AcquisitionServerCatalog.Historian ||
                            node.AcquisitionType == AcquisitionServerCatalog.HttpApi) &&
                           node.CollectionPointId != null && node.CollectionPoint!.IsEnabled &&
                           node.ServerConnectionId != null && node.ServerConnection!.IsEnabled)
            .Select(node => new CollectionHealthSnapshot(
                node.Id, node.Code, node.UpdatedAt, node.CollectionIntervalSeconds,
                node.CollectionPoint!.LastSuccessfulCommunicationAt, node.HistorianReadThrough,
                db.CollectionDataRecords.Where(record => record.CollectionPointId == node.CollectionPointId &&
                                                         record.MetricName == node.Name)
                    .Max(record => (DateTimeOffset?)record.CollectedAt)))
            .ToListAsync(cancellationToken);
    }

    private sealed record CollectionHealthSnapshot(Guid Id, string Code, DateTimeOffset ConfiguredAt,
        int IntervalSeconds, DateTimeOffset? LastCommunication, DateTimeOffset? ReadThrough,
        DateTimeOffset? LatestSourceTime);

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
