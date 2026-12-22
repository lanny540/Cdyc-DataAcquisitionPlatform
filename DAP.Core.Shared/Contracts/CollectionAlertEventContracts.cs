namespace DAP.Core.Shared.Contracts;

/// <summary>采集告警历史；关闭原因区分恢复与配置停用。</summary>
public sealed record CollectionAlertEventDto(
    Guid Id, Guid SubjectId, string Kind, string SubjectCode, string Title, DateTimeOffset RaisedAt,
    DateTimeOffset? AcknowledgedAt, string? AcknowledgedBy, DateTimeOffset? ClosedAt, string? CloseReason,
    DateTimeOffset? RaisedNotifiedAt, DateTimeOffset? RecoveryNotifiedAt);

/// <summary>按触发时间倒序的告警事件分页。</summary>
public sealed record CollectionAlertEventPage(IReadOnlyList<CollectionAlertEventDto> Events, int TotalCount);
