using System.Text.Json;
using DAP.Core.Domain.Entities;
using DAP.Core.Domain.Services;
using DAP.Core.Shared.Catalog;
using DAP.Core.Shared.Contracts;
using DAP.Infrastructure.DataAccess.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DAP.Presentation.BlazorWeb.Services;

/// <summary>按明确的点位与时间窗口只读比对 Historian 和已入库样本。</summary>
public sealed class HistorianReconciliationService(
    DataAcquisitionPlatformDbContext db,
    CollectionDataAccessService access,
    IAcquisitionServerConnectionResolver resolver,
    IHistoryApiProxyService historian)
{
    private const int PageSize = 100;
    private const int MaxPages = 32;
    private const int MaxStoredSamples = 5000;
    private static readonly SemaphoreSlim SourceQueryGate = new(1, 1);

    public async Task<CollectionReconciliationResult> CompareAsync(CollectionReconciliationQuery query,
        CancellationToken cancellationToken = default)
    {
        DateTimeOffset from = query.From.ToUniversalTime();
        DateTimeOffset to = query.To.ToUniversalTime();
        if (query.DefinitionId == Guid.Empty || query.From == default || to <= from || to - from > TimeSpan.FromHours(1))
        {
            throw new CollectionDataRejectedException("请选择采集节点和有效时间窗口，单次最多对账一小时。");
        }

        await access.EnsurePlatformAdminAsync(cancellationToken);
        ManagedDataDefinition? node = await db.ManagedDataDefinitions.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == query.DefinitionId, cancellationToken);
        if (node is null || node.CollectionPointId is null || node.ServerConnectionId is null ||
            node.AcquisitionType != AcquisitionServerCatalog.Historian)
        {
            throw new CollectionDataRejectedException("指定节点不是已绑定点位和服务器的 Historian 节点。");
        }

        // 即便是平台管理员，显式域筛选仍须按历史查询口径验证。
        await access.ReadHistoryAsync(new CollectionHistoryQuery(node.CollectionPointId.Value, from, to, 1,
            query.DomainCode), cancellationToken);
        ServerConnectionSettings? settings = await resolver.ResolveAsync(node.ServerConnectionId,
            AcquisitionServerCatalog.Historian, cancellationToken);
        if (settings is null)
        {
            throw new CollectionDataRejectedException("Historian 服务器未启用或不存在。");
        }

        List<CollectionDataRecord> stored = await db.CollectionDataRecords.AsNoTracking()
            .Where(item => item.CollectionPointId == node.CollectionPointId && item.MetricName == node.Name &&
                           item.CollectedAt >= from && item.CollectedAt < to)
            .OrderBy(item => item.CollectedAt).Take(MaxStoredSamples + 1).ToListAsync(cancellationToken);
        if (stored.Count > MaxStoredSamples)
        {
            throw new CollectionDataRejectedException("数据库样本超过对账上限，请缩短时间窗口。");
        }

        if (!await SourceQueryGate.WaitAsync(0, cancellationToken))
        {
            throw new CollectionDataRejectedException("已有采集对账正在执行，请稍后重试。");
        }

        try
        {
            List<(DateTimeOffset At, decimal Value)> source = await ReadSourceAsync(node, settings, from, to,
                cancellationToken);
            return Compare(query.DefinitionId, from, to, source,
                stored.Select(item => (item.CollectedAt, item.Value)).ToArray());
        }
        finally
        {
            SourceQueryGate.Release();
        }
    }

    private async Task<List<(DateTimeOffset At, decimal Value)>> ReadSourceAsync(
        ManagedDataDefinition node, ServerConnectionSettings settings, DateTimeOffset from, DateTimeOffset to,
        CancellationToken token)
    {
        List<(DateTimeOffset At, decimal Value)> source = [];
        int offset = 0;
        for (int page = 0; page < MaxPages; page++)
        {
            HistoryApiQueryResponse response = await historian.GetRawDataAsync(
                new HistoryRawDataQueryRequest(node.Identifier, from, to, offset, PageSize),
                settings.ToHistorianOptions(), token);
            if (!response.Success)
            {
                throw new CollectionDataRejectedException("Historian 原始数据查询失败，本次未生成对账结果。");
            }

            try
            {
                IReadOnlyList<HistorianAcquisitionExecutor.ParsedHistorianValue> samples =
                    HistorianAcquisitionExecutor.ExtractSamples(response.PayloadJson, node.Identifier, true);
                if (samples.Count == 0)
                {
                    if (!HistorianAcquisitionExecutor.IsEmptyRawPage(response.PayloadJson, node.Identifier))
                    {
                        throw new CollectionDataRejectedException("Historian 返回内容无法识别，本次未生成对账结果。");
                    }

                    return source;
                }

                if (samples.Count > PageSize || samples.Any(item => item.SampledAt is null ||
                        item.SampledAt < from || item.SampledAt > to))
                {
                    throw new CollectionDataRejectedException("Historian 返回样本超出查询范围或缺少有效源时间。");
                }

                source.AddRange(samples.Where(item => item.SampledAt < to)
                    .Select(item => (Normalize(item.SampledAt!.Value), item.Value)));
                offset += samples.Count;
            }
            catch (JsonException)
            {
                throw new CollectionDataRejectedException("Historian 返回内容无法识别，本次未生成对账结果。");
            }
        }

        throw new CollectionDataRejectedException("Historian 查询达到分页上限，请缩短对账时间窗口。");
    }

    internal static CollectionReconciliationResult Compare(Guid definitionId, DateTimeOffset from, DateTimeOffset to,
        IReadOnlyCollection<(DateTimeOffset At, decimal Value)> source,
        IReadOnlyCollection<(DateTimeOffset At, decimal Value)> stored)
    {
        Dictionary<DateTimeOffset, List<decimal>> sourceByTime = source.GroupBy(item => Normalize(item.At))
            .ToDictionary(group => group.Key, group => group.Select(item => item.Value).ToList());
        Dictionary<DateTimeOffset, decimal> storedByTime = stored.ToDictionary(item => Normalize(item.At),
            item => item.Value);
        List<CollectionReconciliationDifference> differences = [];
        foreach (DateTimeOffset at in sourceByTime.Keys.Union(storedByTime.Keys).OrderBy(time => time))
        {
            bool hasSource = sourceByTime.TryGetValue(at, out List<decimal>? values);
            bool hasStored = storedByTime.TryGetValue(at, out decimal storedValue);
            if (hasSource && values!.Count > 1)
            {
                differences.Add(new(at, "DuplicateSourceTime", null, hasStored ? storedValue : null, values.Count));
            }
            else if (!hasSource)
            {
                differences.Add(new(at, "ExtraStored", null, storedValue, 0));
            }
            else if (!hasStored)
            {
                differences.Add(new(at, "MissingStored", values![0], null, 1));
            }
            else if (values![0] != storedValue)
            {
                differences.Add(new(at, "ValueMismatch", values[0], storedValue, 1));
            }
        }

        return new CollectionReconciliationResult(definitionId, from, to, source.Count, stored.Count, differences);
    }

    private static DateTimeOffset Normalize(DateTimeOffset time)
    {
        long ticks = time.UtcTicks;
        return new DateTimeOffset(ticks - ticks % TimeSpan.TicksPerMicrosecond, TimeSpan.Zero);
    }
}
