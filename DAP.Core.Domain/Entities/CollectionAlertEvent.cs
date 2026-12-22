namespace DAP.Core.Domain.Entities;

/// <summary>采集告警事件；通知发送状态随事件持久化。</summary>
public sealed class CollectionAlertEvent
{
    public Guid Id { get; set; }
    public Guid SubjectId { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string SubjectCode { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public DateTimeOffset RaisedAt { get; set; }
    public DateTimeOffset? AcknowledgedAt { get; set; }
    public string? AcknowledgedBy { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public string? CloseReason { get; set; }
    public DateTimeOffset? LastAttemptAt { get; set; }
    public DateTimeOffset? RaisedNotifiedAt { get; set; }
    public DateTimeOffset? RecoveryNotifiedAt { get; set; }
}
