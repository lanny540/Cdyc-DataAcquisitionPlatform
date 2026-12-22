using System.Globalization;
using System.Text.Json;
using DAP.Core.Domain.Entities;
using DAP.Core.Domain.Services;
using DAP.Core.Shared.Catalog;
using DAP.Core.Shared.Contracts;
using DAP.Infrastructure.DataAccess.Persistence;
using DAP.Infrastructure.DataAccess.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;

namespace DAP.Presentation.BlazorWeb.Services;

/// <summary>
/// 定义后台数据定义执行能力。
/// </summary>
public interface IManagedDataExecutionService
{
    /// <summary>
    /// 对指定数据定义执行调试读取。
    /// </summary>
    Task<ManagedDataExecutionResultDto> DebugReadAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// 对指定数据定义执行采集并入库。
    /// </summary>
    Task<ManagedDataExecutionResultDto> CollectAsync(Guid id, CancellationToken cancellationToken = default);
}

/// <summary>
/// 提供后台数据定义执行实现。
/// </summary>
public sealed class ManagedDataExecutionService(
    IManagedDataDefinitionRepository managedDataDefinitionRepository,
    IHistoryApiProxyService historyApiProxyService,
    IDataAcquisitionPlatformService platformService,
    IAcquisitionServerConnectionResolver serverConnectionResolver,
    ILogger<ManagedDataExecutionService> logger,
    DataAcquisitionPlatformDbContext db,
    TimeProvider? timeProvider = null,
    IOptions<ManagedDataSchedulerOptions>? schedulerOptions = null) : IManagedDataExecutionService
{
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private const int RawPageSize = 100;
    private const int MaxRawPages = 32;

    public async Task<ManagedDataExecutionResultDto> DebugReadAsync(Guid id,
        CancellationToken cancellationToken = default)
    {
        ManagedDataDefinition definition = await GetDefinitionAsync(id, cancellationToken);
        return await ExecuteReadAsync(definition, "DebugRead", false, cancellationToken);
    }

    public async Task<ManagedDataExecutionResultDto> CollectAsync(Guid id,
        CancellationToken cancellationToken = default)
    {
        ManagedDataDefinition definition = await GetDefinitionAsync(id, cancellationToken);
        if (!definition.IsEnabled || definition.CollectionPointId is null)
        {
            return CreateFailureResult(
                definition,
                "Collect",
                definition.AcquisitionType,
                definition.ConnectionAddress,
                "{}",
                definition.IsEnabled ? "采集节点尚未绑定点位，无法执行采集入库。" : "当前数据定义已停用，无法执行采集入库。");
        }

        return await ExecuteReadAsync(definition, "Collect", true, cancellationToken);
    }

    private async Task<ManagedDataExecutionResultDto> ExecuteReadAsync(
        ManagedDataDefinition definition,
        string executionMode,
        bool persistRecord,
        CancellationToken cancellationToken)
    {
        try
        {
            return NormalizeAcquisitionType(definition.AcquisitionType) switch
            {
                "Historian API" => await ExecuteHistorianAsync(definition, executionMode, persistRecord,
                    cancellationToken),
                _ => CreateFailureResult(
                    definition,
                    executionMode,
                    definition.AcquisitionType,
                    definition.ConnectionAddress,
                    "{}",
                    $"采集方式 {definition.AcquisitionType} 的执行器暂未实现。")
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // 上游 HttpClient 超时会以 TaskCanceledException 抛出，
            // 直接透传会把 "A task was canceled" 这类框架文案暴露到界面。
            logger.LogWarning("执行后台数据定义 {Code} 超时。", definition.Code);
            return CreateFailureResult(
                definition,
                executionMode,
                definition.AcquisitionType,
                definition.ConnectionAddress,
                "{}",
                "采集服务器响应超时，请检查网络连通性或调大超时配置。");
        }
        catch (CollectionDataRejectedException ex)
        {
            return CreateFailureResult(
                definition, executionMode, definition.AcquisitionType, definition.ConnectionAddress, "{}",
                ex.UserMessage);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 兜底分支绝不透传 ex.Message：网络类异常的原始文案是英文框架消息，
            // 还可能顺带泄漏内网地址。中文结论给界面，细节只进日志。
            logger.LogWarning(ex, "执行后台数据定义 {Code} 失败。", definition.Code);
            return CreateFailureResult(
                definition,
                executionMode,
                definition.AcquisitionType,
                definition.ConnectionAddress,
                "{}",
                ex is HttpRequestException
                    ? "无法连接采集服务器，请检查网络连通性与服务器地址配置。"
                    : "采集执行失败，请查看服务端日志。");
        }
    }

    private async Task<ManagedDataExecutionResultDto> ExecuteHistorianAsync(
        ManagedDataDefinition definition,
        string executionMode,
        bool persistRecord,
        CancellationToken cancellationToken)
    {
        Dictionary<string, string> configuration = ParseConfiguration(definition.ConfigurationJson);
        string queryMode = GetValueOrDefault(configuration, "queryMode", "CurrentValue");
        ServerConnectionSettings? settings = definition.ServerConnectionId is { } serverId
            ? await serverConnectionResolver.ResolveAsync(serverId, AcquisitionServerCatalog.Historian,
                cancellationToken)
            : null;

        if (settings is null)
        {
            return CreateFailureResult(definition, executionMode, definition.AcquisitionType,
                definition.ConnectionAddress, "{}", "节点未绑定可用的 GE Historian 服务器，请检查绑定与启用状态。");
        }

        HistoryApiConnectionOptions connectionOptions = settings.ToHistorianOptions();
        if (persistRecord && queryMode == "Raw")
        {
            return await CollectRawWindowAsync(definition, settings, cancellationToken);
        }

        HistoryApiQueryResponse response = queryMode switch
        {
            "Raw" => await historyApiProxyService.GetRawDataAsync(
                new HistoryRawDataQueryRequest(
                    definition.Identifier,
                    DateTimeOffset.UtcNow.AddHours(-1),
                    DateTimeOffset.UtcNow,
                    0,
                    100),
                connectionOptions,
                cancellationToken),
            "CurrentValueAndRaw" => await ExecuteHistorianCurrentOrRawFallbackAsync(
                definition,
                connectionOptions,
                cancellationToken),
            _ => await historyApiProxyService.GetCurrentValueAsync(
                new HistoryCurrentValueQueryRequest(definition.Identifier),
                connectionOptions,
                cancellationToken)
        };

        if (!response.Success)
        {
            return CreateFailureResult(
                definition,
                executionMode,
                response.QueryType,
                response.RequestUrl,
                response.PayloadJson,
                response.ErrorMessage ?? "上游接口调用失败。");
        }

        ParsedHistorianValue? sample = ExtractSamples(response.PayloadJson, definition.Identifier)
            .OrderByDescending(sample => sample.SampledAt).FirstOrDefault();
        if (sample is null)
        {
            return CreateFailureResult(
                definition,
                executionMode,
                response.QueryType,
                response.RequestUrl,
                response.PayloadJson,
                "已成功调用上游接口，但未能从返回结果中解析出数值样本。");
        }

        CollectionDataRecordDto? savedRecord = null;
        string statusMessage = $"调试读取成功，解析出数值 {sample.Value.ToString(CultureInfo.InvariantCulture)}。";

        if (persistRecord)
        {
            if (sample.SampledAt is not { } sampledAt)
            {
                return CreateFailureResult(definition, executionMode, response.QueryType, response.RequestUrl,
                    response.PayloadJson, "上游样本缺少有效的源时间，未入库。");
            }

            savedRecord = await SaveAsync(definition, sample.Value, sampledAt, cancellationToken);

            statusMessage = $"采集成功，库中样本值为 {savedRecord.Value.ToString(CultureInfo.InvariantCulture)}。";
        }

        return new ManagedDataExecutionResultDto(
            definition.Id,
            definition.Code,
            definition.Name,
            definition.AcquisitionType,
            executionMode,
            true,
            response.QueryType,
            response.RequestUrl,
            definition.Identifier,
            sample.Value,
            definition.Unit,
            sample.SampledAt,
            response.PayloadJson,
            statusMessage,
            DateTimeOffset.UtcNow,
            savedRecord);
    }

    private async Task<ManagedDataExecutionResultDto> CollectRawWindowAsync(
        ManagedDataDefinition definition, ServerConnectionSettings settings, CancellationToken cancellationToken)
    {
        HistoryApiConnectionOptions options = settings.ToHistorianOptions();
        DateTimeOffset now = _clock.GetUtcNow().AddSeconds(-5);
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMillisecond));
        DateTimeOffset start = definition.HistorianReadThrough ?? now.AddHours(-1);
        int windowMinutes = Math.Clamp(schedulerOptions?.Value.RawWindowMinutes ?? 60, 1, 60);
        DateTimeOffset windowEnd = start.AddMinutes(windowMinutes);
        DateTimeOffset end = windowEnd < now ? windowEnd : now;
        HistoryApiQueryResponse? response = null;
        CollectionDataRecordDto? latest = null;
        int count = 0;
        int insertedCount = 0;
        HashSet<DateTimeOffset> seenTimes = new();

        if (end <= start)
        {
            return Completed("没有新的原始数据窗口。");
        }

        if (definition.HistorianReadThrough is null)
        {
            int initialized = await ActiveDefinition().Where(item => item.HistorianReadThrough == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.HistorianReadThrough, start),
                    cancellationToken);
            if (initialized != 1)
            {
                return Failed("采集节点配置或进度已变更，本次未启动窗口。");
            }
        }

        // 包含窗口终点，下一轮重读边界；样本唯一键负责去重。
        // 不以短页判断结束，因为上游可能限制单页数量。
        for (int page = 0; page < MaxRawPages; page++)
        {
            response = await historyApiProxyService.GetRawDataAsync(
                new HistoryRawDataQueryRequest(definition.Identifier, start, end, count, RawPageSize),
                options, cancellationToken);
            if (!response.Success)
            {
                return Failed(response.ErrorMessage ?? "上游原始数据查询失败。");
            }

            IReadOnlyList<ParsedHistorianValue> samples = ExtractSamples(response.PayloadJson, definition.Identifier,
                true);
            if (samples.Count == 0)
            {
                if (!IsEmptyRawPage(response.PayloadJson, definition.Identifier))
                {
                    return Failed("原始数据响应无法识别，采集进度未推进。");
                }

                await using IDbContextTransaction transaction =
                    await db.Database.BeginTransactionAsync(cancellationToken);
                int updated = await ActiveDefinition().Where(item => item.HistorianReadThrough == start)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.HistorianReadThrough, end),
                        cancellationToken);
                if (updated != 1)
                {
                    return Failed("采集节点配置或进度已变更，本次未推进进度。");
                }

                DateTimeOffset communicatedAt = _clock.GetUtcNow();
                await db.CollectionPoints.Where(point => point.Id == definition.CollectionPointId && point.IsEnabled)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(point => point.CommunicationStatus, "在线")
                        .SetProperty(point => point.LastError, (string?)null)
                        .SetProperty(point => point.LastSuccessfulCommunicationAt, communicatedAt)
                        .SetProperty(point => point.UpdatedAt, communicatedAt), cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                PlatformMetrics.RecordRawSamplesInserted(insertedCount);
                PlatformMetrics.RecordCollectionExecutionDuration(
                    Math.Max(0, (_clock.GetUtcNow() - end).TotalSeconds));
                return Completed($"原始数据窗口已同步，读取 {count} 条，新增 {insertedCount} 条。");
            }

            if (samples.Any(sample => sample.SampledAt is null || sample.SampledAt < start || sample.SampledAt > end))
            {
                return Failed("原始数据样本缺少有效源时间或超出查询窗口，采集进度未推进。");
            }

            if (!await ActiveDefinition().AnyAsync(cancellationToken))
            {
                return Failed("采集节点配置已变更，本次未推进进度。");
            }

            int seenCount = seenTimes.Count;
            seenTimes.UnionWith(samples.Select(sample => sample.SampledAt!.Value));
            if (seenTimes.Count == seenCount)
            {
                return Failed("原始数据分页没有取得新时间点，采集进度未推进。");
            }

            (CollectionDataRecordDto saved, int inserted) = await platformService.IngestManagedSamplesAsync(
                definition.Id, samples.Select(sample => new IngestCollectionDataRequest(definition.Code,
                    definition.Name, sample.Value, definition.Unit, sample.SampledAt!.Value)).ToArray(),
                cancellationToken);
            if (latest is null || saved.CollectedAt > latest.CollectedAt)
            {
                latest = saved;
            }

            count += samples.Count;
            insertedCount += inserted;
        }

        return Failed("原始数据窗口超过分页上限，采集进度未推进，请缩短原始数据查询窗口。");

        IQueryable<ManagedDataDefinition> ActiveDefinition()
        {
            return db.ManagedDataDefinitions.Where(item =>
                item.Id == definition.Id && item.IsEnabled && item.CollectionPointId == definition.CollectionPointId &&
                item.CollectionPoint!.IsEnabled &&
                item.ServerConnectionId == definition.ServerConnectionId && item.ServerConnection!.IsEnabled &&
                (settings.UpdatedAt == null || item.ServerConnection.UpdatedAt == settings.UpdatedAt) &&
                item.AcquisitionType == definition.AcquisitionType && item.Identifier == definition.Identifier &&
                item.UpdatedAt == definition.UpdatedAt);
        }

        ManagedDataExecutionResultDto Completed(string message)
        {
            return new ManagedDataExecutionResultDto(
                definition.Id, definition.Code, definition.Name, definition.AcquisitionType, "Collect", true,
                response?.QueryType ?? "Raw", response?.RequestUrl ?? string.Empty, definition.Identifier,
                latest?.Value, definition.Unit, latest?.CollectedAt, "{}", message, _clock.GetUtcNow(), latest,
                HistoricalBacklogPending: end < now && end > start);
        }

        ManagedDataExecutionResultDto Failed(string message)
        {
            return CreateFailureResult(
                definition, "Collect", response?.QueryType ?? "Raw", response?.RequestUrl ?? string.Empty, "{}",
                message);
        }
    }

    private Task<CollectionDataRecordDto> SaveAsync(ManagedDataDefinition definition, decimal value,
        DateTimeOffset sampledAt, CancellationToken cancellationToken)
    {
        return platformService.IngestCollectionDataAsync(
            new IngestCollectionDataRequest(definition.Code, definition.Name, value, definition.Unit, sampledAt),
            cancellationToken, definition.Id);
    }

    private async Task<HistoryApiQueryResponse> ExecuteHistorianCurrentOrRawFallbackAsync(
        ManagedDataDefinition definition,
        HistoryApiConnectionOptions connectionOptions,
        CancellationToken cancellationToken)
    {
        HistoryApiQueryResponse currentResponse = await historyApiProxyService.GetCurrentValueAsync(
            new HistoryCurrentValueQueryRequest(definition.Identifier),
            connectionOptions,
            cancellationToken);

        if (currentResponse.Success)
        {
            return currentResponse;
        }

        return await historyApiProxyService.GetRawDataAsync(
            new HistoryRawDataQueryRequest(
                definition.Identifier,
                DateTimeOffset.UtcNow.AddHours(-1),
                DateTimeOffset.UtcNow,
                0,
                100),
            connectionOptions,
            cancellationToken);
    }

    private async Task<ManagedDataDefinition> GetDefinitionAsync(Guid id, CancellationToken cancellationToken)
    {
        ManagedDataDefinition? definition = await managedDataDefinitionRepository.GetByIdAsync(id, cancellationToken);
        return definition ?? throw new InvalidOperationException("指定的后台数据定义不存在。");
    }

    private static string NormalizeAcquisitionType(string acquisitionType)
    {
        return string.IsNullOrWhiteSpace(acquisitionType) ? string.Empty : acquisitionType.Trim();
    }

    private static Dictionary<string, string> ParseConfiguration(string configurationJson)
    {
        if (string.IsNullOrWhiteSpace(configurationJson))
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            Dictionary<string, JsonElement>? rawDictionary =
                JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(configurationJson);

            return rawDictionary?.ToDictionary(
                item => item.Key,
                item => item.Value.ValueKind == JsonValueKind.String
                    ? item.Value.GetString() ?? string.Empty
                    : item.Value.ToString(),
                StringComparer.OrdinalIgnoreCase) ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static IReadOnlyList<ParsedHistorianValue> ExtractSamples(string payloadJson, string expectedIdentifier,
        bool strict = false)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            return [];
        }

        using JsonDocument document = JsonDocument.Parse(payloadJson);
        return ExtractSamples(document.RootElement, expectedIdentifier, strict).ToArray();
    }

    private static IEnumerable<ParsedHistorianValue> ExtractSamples(JsonElement element, string expectedIdentifier,
        bool strict)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (!IdentifierMatches(element, expectedIdentifier))
            {
                if (strict)
                {
                    throw new CollectionDataRejectedException("原始数据响应中存在不匹配的点位，采集进度未推进。");
                }

                return [];
            }

            if (TryCreateSampleFromObject(element, out ParsedHistorianValue? sample) && sample is not null)
            {
                return [sample];
            }

            if (strict && element.EnumerateObject().Any(property =>
                    property.Name.Equals("value", StringComparison.OrdinalIgnoreCase) ||
                    property.Name.Equals("currentValue", StringComparison.OrdinalIgnoreCase)))
            {
                throw new CollectionDataRejectedException("原始数据响应中存在无法解析的样本，采集进度未推进。");
            }

            return element.EnumerateObject()
                .SelectMany(property => ExtractSamples(property.Value, expectedIdentifier, strict));
        }

        return element.ValueKind == JsonValueKind.Array
            ? element.EnumerateArray().SelectMany(child => ExtractSamples(child, expectedIdentifier, strict))
            : [];
    }

    private static bool IsEmptyRawPage(string payload, string expectedIdentifier)
    {
        using JsonDocument document = JsonDocument.Parse(payload);
        return IsEmptyRawPage(document.RootElement, expectedIdentifier);
    }

    private static bool IsEmptyRawPage(JsonElement element, string expectedIdentifier)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Array => element.EnumerateArray().All(child => IsEmptyRawPage(child, expectedIdentifier)),
            JsonValueKind.Object when IdentifierMatches(element, expectedIdentifier) =>
                element.EnumerateObject().Any(property =>
                    (property.Name.Equals("data", StringComparison.OrdinalIgnoreCase) ||
                     property.Name.Equals("samples", StringComparison.OrdinalIgnoreCase)) &&
                    IsEmptyRawPage(property.Value, expectedIdentifier)),
            _ => false
        };
    }

    private static bool TryCreateSampleFromObject(
        JsonElement element,
        out ParsedHistorianValue? sample)
    {
        sample = null;

        decimal? value = TryGetDecimalProperty(element, "value")
                         ?? TryGetDecimalProperty(element, "currentValue")
                         ?? TryGetDecimalProperty(element, "Value")
                         ?? TryGetDecimalProperty(element, "CurrentValue");

        if (value is null)
        {
            return false;
        }

        DateTimeOffset? sampledAt =
            TryGetDateTimeOffsetProperty(element, "timestamp")
            ?? TryGetDateTimeOffsetProperty(element, "time")
            ?? TryGetDateTimeOffsetProperty(element, "datetime")
            ?? TryGetDateTimeOffsetProperty(element, "collectedAt")
            ?? TryGetDateTimeOffsetProperty(element, "Timestamp")
            ?? TryGetDateTimeOffsetProperty(element, "TimeStamp")
            ?? TryGetDateTimeOffsetProperty(element, "Time");

        sample = new ParsedHistorianValue(value.Value, sampledAt);
        return true;
    }

    private static bool IdentifierMatches(JsonElement element, string expectedIdentifier)
    {
        string[] candidateKeys = ["tagName", "tagname", "name", "Name", "TagName"];

        foreach (string key in candidateKeys)
        {
            if (TryGetStringProperty(element, key, out string? value) &&
                !string.IsNullOrWhiteSpace(value) &&
                !string.IsNullOrWhiteSpace(expectedIdentifier) &&
                !value.Equals(expectedIdentifier, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static decimal? TryGetDecimalProperty(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement property))
        {
            return null;
        }

        if (property.ValueKind == JsonValueKind.Number && property.TryGetDecimal(out decimal number))
        {
            return number;
        }

        if (property.ValueKind == JsonValueKind.String &&
            decimal.TryParse(property.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture,
                out decimal stringValue))
        {
            return stringValue;
        }

        return null;
    }

    private static DateTimeOffset? TryGetDateTimeOffsetProperty(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement property))
        {
            return null;
        }

        if (property.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(property.GetString(), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset parsed))
        {
            return parsed;
        }

        return null;
    }

    private static bool TryGetStringProperty(JsonElement element, string propertyName, out string? value)
    {
        value = null;
        if (!element.TryGetProperty(propertyName, out JsonElement property) ||
            property.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = property.GetString();
        return true;
    }

    private static string GetValueOrDefault(IReadOnlyDictionary<string, string> dictionary, string key, string fallback)
    {
        return dictionary.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : fallback;
    }

    private static ManagedDataExecutionResultDto CreateFailureResult(
        ManagedDataDefinition definition,
        string executionMode,
        string sourceQueryType,
        string requestTarget,
        string payloadJson,
        string errorMessage)
    {
        return new ManagedDataExecutionResultDto(
            definition.Id,
            definition.Code,
            definition.Name,
            definition.AcquisitionType,
            executionMode,
            false,
            sourceQueryType,
            requestTarget,
            definition.Identifier,
            null,
            definition.Unit,
            null,
            string.IsNullOrWhiteSpace(payloadJson) ? "{}" : payloadJson,
            errorMessage,
            DateTimeOffset.UtcNow,
            null,
            errorMessage);
    }

    private sealed record ParsedHistorianValue(decimal Value, DateTimeOffset? SampledAt);
}
