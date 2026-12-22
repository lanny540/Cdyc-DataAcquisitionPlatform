namespace DAP.Core.Shared.Contracts;

/// <summary>只读对账窗口，左闭右开，单次不超过一小时。</summary>
public sealed record CollectionReconciliationQuery(
    Guid DefinitionId, DateTimeOffset From, DateTimeOffset To, string? DomainCode = null);

/// <summary>一个源时间的差异；同源时间多值时不推断哪个值正确。</summary>
public sealed record CollectionReconciliationDifference(
    DateTimeOffset CollectedAt, string Kind, decimal? SourceValue, decimal? StoredValue, int SourceCount);

/// <summary>对账结果仅比较时间和数值，不代表质量码一致或源端历史完整。</summary>
public sealed record CollectionReconciliationResult(
    Guid DefinitionId, DateTimeOffset From, DateTimeOffset To, int SourceCount, int StoredCount,
    IReadOnlyList<CollectionReconciliationDifference> Differences);
