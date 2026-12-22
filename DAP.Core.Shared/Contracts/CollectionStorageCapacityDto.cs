namespace DAP.Core.Shared.Contracts;

/// <summary>PostgreSQL 采集明细容量快照；行数来自统计信息，仅为估算。</summary>
public sealed record CollectionStorageCapacityDto(
    DateTimeOffset CheckedAt, long TableBytes, long IndexBytes, long TotalBytes,
    long EstimatedLiveRows, long EstimatedDeadRows, DateTimeOffset? LastAnalyzedAt);
