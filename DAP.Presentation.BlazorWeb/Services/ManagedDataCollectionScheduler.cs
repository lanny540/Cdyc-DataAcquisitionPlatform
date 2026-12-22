using System.Collections.Concurrent;
using System.Diagnostics;
using DAP.Core.Domain.Services;
using DAP.Core.Shared.Catalog;
using DAP.Core.Shared.Contracts;
using Microsoft.Extensions.Options;

namespace DAP.Presentation.BlazorWeb.Services;

/// <summary>
/// 提供后台数据自动定时采集调度能力。
/// </summary>
public sealed class ManagedDataCollectionScheduler(
    IServiceScopeFactory serviceScopeFactory,
    PlatformAdvisoryLock advisoryLock,
    IOptions<ManagedDataSchedulerOptions> options,
    ILogger<ManagedDataCollectionScheduler> logger) : BackgroundService
{
    private readonly ManagedDataSchedulerOptions _options = options.Value;
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset DueAt, int Failures)> _schedule = new();

    private readonly AcquisitionCircuitBreaker _breaker = new(
        Math.Max(2, options.Value.BreakerFailureThreshold),
        Math.Max(60, options.Value.BreakerCooldownSeconds));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            logger.LogInformation("后台数据自动采集调度器已禁用。");
            return;
        }

        int startupDelaySeconds = Math.Max(0, _options.StartupDelaySeconds);
        int scanIntervalSeconds = Math.Max(1, _options.ScanIntervalSeconds);

        logger.LogInformation(
            "后台数据自动采集调度器已启动，启动延迟 {StartupDelaySeconds} 秒，扫描周期 {ScanIntervalSeconds} 秒，熔断阈值 {BreakerThreshold} 次、冷却 {BreakerCooldownSeconds} 秒。",
            startupDelaySeconds,
            scanIntervalSeconds,
            Math.Max(2, _options.BreakerFailureThreshold),
            Math.Max(60, _options.BreakerCooldownSeconds));

        if (startupDelaySeconds > 0)
        {
            await Task.Delay(TimeSpan.FromSeconds(startupDelaySeconds), stoppingToken);
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunDispatchCycleAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "后台数据自动采集调度周期执行失败。");
            }

            await Task.Delay(TimeSpan.FromSeconds(scanIntervalSeconds), stoppingToken);
        }
    }

    private async Task RunDispatchCycleAsync(CancellationToken cancellationToken)
    {
        // 避免多个实例同时向上游发出同一轮请求；数据库幂等索引保护最终写入。
        await using IAsyncDisposable? lockHandle =
            await advisoryLock.TryAcquireAsync("managed-data-collection", cancellationToken);

        if (lockHandle is null)
        {
            logger.LogDebug("后台数据自动采集：另一实例正在执行本轮，跳过。");
            return;
        }

        await using AsyncServiceScope scope = serviceScopeFactory.CreateAsyncScope();
        IDataAcquisitionPlatformService platformService =
            scope.ServiceProvider.GetRequiredService<IDataAcquisitionPlatformService>();
        IReadOnlyCollection<ManagedDataDefinitionDto> definitions =
            await platformService.GetManagedDataDefinitionsAsync(cancellationToken);

        HashSet<string> supportedTypes = scope.ServiceProvider.GetServices<IAcquisitionExecutor>()
            .Select(executor => executor.AcquisitionType).ToHashSet(StringComparer.OrdinalIgnoreCase);
        ManagedDataDefinitionDto[] scheduled = GetDefinitionsToDispatch(definitions, supportedTypes).ToArray();
        HashSet<Guid> scheduledIds = scheduled.Select(definition => definition.Id).ToHashSet();
        foreach (Guid id in _schedule.Keys.Where(id => !scheduledIds.Contains(id)))
        {
            _schedule.TryRemove(id, out _);
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        (ManagedDataDefinitionDto Definition, DateTimeOffset DueAt)[] due = scheduled
            .Select(definition => (Definition: definition, DueAt: GetDueAt(definition, now)))
            .Where(job => job.DueAt <= now).OrderBy(job => job.DueAt).ToArray();

        // 熔断隔离的节点不进入本轮执行：连续失败达到阈值后跳过请求（见 AcquisitionCircuitBreaker）。
        List<(ManagedDataDefinitionDto Definition, DateTimeOffset DueAt)> dispatchable = new(due.Length);
        int breakerSkipped = 0;
        foreach ((ManagedDataDefinitionDto Definition, DateTimeOffset DueAt) job in due)
        {
            if (_breaker.ShouldDispatch(job.Definition.Id, now))
            {
                dispatchable.Add(job);
            }
            else
            {
                breakerSkipped++;
            }
        }

        if (breakerSkipped > 0)
        {
            PlatformMetrics.RecordCollectionExecution("breaker-skipped");
            logger.LogDebug("本轮 {Count} 个采集节点处于熔断隔离，已跳过。", breakerSkipped);
        }

        // 按源分组：同源串行，不同源可以有限并发；每个点位使用独立数据库上下文。
        await Parallel.ForEachAsync(dispatchable.GroupBy(job => job.Definition.ServerConnectionId),
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Clamp(_options.MaxConcurrentSources, 1, 8),
                CancellationToken = cancellationToken
            }, async (group, token) =>
            {
                foreach ((ManagedDataDefinitionDto Definition, DateTimeOffset DueAt) job in group)
                {
                    PlatformMetrics.RecordCollectionDispatchDelay(Math.Max(0,
                        (DateTimeOffset.UtcNow - job.DueAt).TotalSeconds));
                    long started = Stopwatch.GetTimestamp();
                    using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    deadline.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.ExecutionTimeoutSeconds, 10, 600)));
                    try
                    {
                        ManagedDataExecutionResultDto result =
                            await CollectDefinitionAsync(job.Definition, deadline.Token);
                        SetNextAttempt(job.Definition, result.Success, result.HistoricalBacklogPending);
                        ReportOutcome(job.Definition, result.Success, false);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        SetNextAttempt(job.Definition, false);
                        ReportOutcome(job.Definition, false, true);
                        logger.LogWarning("后台数据 {Code} 执行超时，将退避后重试。", job.Definition.Code);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        SetNextAttempt(job.Definition, false);
                        ReportOutcome(job.Definition, false, false);
                        logger.LogError(ex, "后台数据 {Code} 调度失败。", job.Definition.Code);
                    }
                    finally
                    {
                        PlatformMetrics.RecordCollectionExecutionDuration(
                            Stopwatch.GetElapsedTime(started).TotalSeconds);
                    }
                }
            });

        PlatformMetrics.SetBreakerOpenNodes(_breaker.OpenCount);
    }

    /// <summary>
    /// 上报一次执行结果：熔断状态机推进 + 指标计数 + 状态转变时的一条日志。
    /// </summary>
    private void ReportOutcome(ManagedDataDefinitionDto definition, bool success, bool executionTimeout)
    {
        PlatformMetrics.RecordCollectionExecution(success
            ? "success"
            : executionTimeout
                ? "timeout"
                : "failure");

        string? transition = _breaker.OnResult(definition.Id, success, DateTimeOffset.UtcNow);
        if (transition is not null)
        {
            logger.LogWarning("后台数据 {Code}：{Transition}", definition.Code, transition);
        }
    }

    internal static IOrderedEnumerable<ManagedDataDefinitionDto> GetDefinitionsToDispatch(
        IReadOnlyCollection<ManagedDataDefinitionDto> definitions, IReadOnlySet<string> supportedTypes)
    {
        return definitions
            .Where(item => item.IsEnabled && supportedTypes.Contains(item.AcquisitionType.Trim()))
            .OrderBy(item => item.CollectionIntervalSeconds)
            .ThenBy(item => item.Code);
    }

    private async Task<ManagedDataExecutionResultDto> CollectDefinitionAsync(
        ManagedDataDefinitionDto definition,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using AsyncServiceScope scope = serviceScopeFactory.CreateAsyncScope();
        IManagedDataExecutionService executionService =
            scope.ServiceProvider.GetRequiredService<IManagedDataExecutionService>();

        logger.LogInformation(
            "开始按计划采集后台数据 {Code}，采集频次 {IntervalSeconds} 秒。",
            definition.Code,
            definition.CollectionIntervalSeconds);

        ManagedDataExecutionResultDto result =
            await executionService.CollectAsync(definition.Id, cancellationToken);

        if (!result.Success)
        {
            await scope.ServiceProvider.GetRequiredService<CollectionPointStateSynchronizer>()
                .RecordFailureAsync(definition.Id, result.ErrorMessage ?? result.StatusMessage,
                    result.ExecutedAt, cancellationToken);
        }

        LogCollectionResult(definition, result);
        return result;
    }

    private void LogCollectionResult(ManagedDataDefinitionDto definition, ManagedDataExecutionResultDto result)
    {
        if (result.Success)
        {
            logger.LogInformation(
                "后台数据 {Code} 自动采集成功：{StatusMessage}",
                definition.Code,
                result.StatusMessage);
            return;
        }

        logger.LogWarning(
            "后台数据 {Code} 自动采集失败：{ErrorMessage}",
            definition.Code,
            result.ErrorMessage ?? result.StatusMessage);
    }

    private DateTimeOffset GetDueAt(ManagedDataDefinitionDto definition, DateTimeOffset now)
    {
        // 数据源时间不参与调度：旧值和时钟偏差均不应改变轮询频率。
        return _schedule.TryGetValue(definition.Id, out (DateTimeOffset DueAt, int Failures) schedule)
            ? schedule.DueAt
            : now;
    }

    private void SetNextAttempt(ManagedDataDefinitionDto definition, bool success, bool backlog = false)
    {
        int failures = success ? 0 : Math.Min(_schedule.GetValueOrDefault(definition.Id).Failures + 1, 5);
        int interval = Math.Max(1, definition.CollectionIntervalSeconds);
        double delay = success
            ? backlog ? Math.Max(1, _options.ScanIntervalSeconds) : interval
            : Math.Min(900, Math.Min(interval, 300) * (1 << failures));
        _schedule[definition.Id] = (DateTimeOffset.UtcNow.AddSeconds(delay), failures);
    }
}

/// <summary>
/// 表示后台数据自动采集调度配置。
/// </summary>
public sealed class ManagedDataSchedulerOptions
{
    public const string SectionName = "ManagedDataScheduler";

    public bool Enabled { get; set; } = true;

    public int StartupDelaySeconds { get; set; } = 5;

    public int ScanIntervalSeconds { get; set; } = 5;

    public int MaxConcurrentSources { get; set; } = 1;

    public int ExecutionTimeoutSeconds { get; set; } = 120;

    public int RawWindowMinutes { get; set; } = 60;

    /// <summary>
    /// 熔断阈值：连续失败达到该次数即隔离该节点（见 <see cref="AcquisitionCircuitBreaker"/>）。
    /// </summary>
    public int BreakerFailureThreshold { get; set; } = 8;

    /// <summary>
    /// 熔断冷却秒数：隔离期满放行一次试探，成功恢复、失败重计。
    /// </summary>
    public int BreakerCooldownSeconds { get; set; } = 900;
}
