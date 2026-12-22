using DAP.Core.Domain.Entities;
using DAP.Infrastructure.DataAccess.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DAP.Presentation.BlazorWeb.Services.Alerting;

internal sealed record CollectionAlertSignal(Guid SubjectId, string Kind, string Code, string Title, bool Active);

/// <summary>持久化状态转换，通知失败按冷却周期重试；崩溃时可能重复投递。</summary>
internal sealed class CollectionAlertLedger(DataAcquisitionPlatformDbContext db, IAlertNotifier notifier)
{
    public async Task EvaluateAsync(IReadOnlyList<CollectionAlertSignal> signals, DateTimeOffset now,
        int cooldownMinutes, CancellationToken token)
    {
        List<CollectionAlertEvent> active = await db.CollectionAlertEvents
            .Where(item => item.ClosedAt == null).ToListAsync(token);
        Dictionary<(Guid, string), CollectionAlertEvent> existing = active
            .ToDictionary(item => (item.SubjectId, item.Kind));
        Dictionary<(Guid, string), CollectionAlertSignal> observed = signals
            .ToDictionary(item => (item.SubjectId, item.Kind));

        foreach (CollectionAlertSignal signal in signals.Where(item => item.Active))
        {
            if (!existing.ContainsKey((signal.SubjectId, signal.Kind)))
            {
                db.CollectionAlertEvents.Add(new CollectionAlertEvent
                {
                    Id = Guid.NewGuid(), SubjectId = signal.SubjectId, Kind = signal.Kind,
                    SubjectCode = signal.Code, Title = signal.Title, RaisedAt = now
                });
            }
        }

        foreach (CollectionAlertEvent item in active)
        {
            if (!observed.TryGetValue((item.SubjectId, item.Kind), out CollectionAlertSignal? signal) || !signal.Active)
            {
                item.ClosedAt = now;
                item.CloseReason = signal is null ? "Disabled" : "Recovered";
                item.LastAttemptAt = null;
            }
        }

        await db.SaveChangesAsync(token);
        DateTimeOffset retryBefore = now.AddMinutes(-Math.Max(1, cooldownMinutes));
        List<CollectionAlertEvent> pending = await db.CollectionAlertEvents
            .Where(item => item.ClosedAt == null || item.CloseReason == "Recovered")
            .Where(item => item.RaisedNotifiedAt == null ||
                           (item.ClosedAt != null && item.RecoveryNotifiedAt == null) ||
                           (item.ClosedAt == null && item.AcknowledgedAt == null &&
                            item.RaisedNotifiedAt <= retryBefore))
            .Where(item => item.LastAttemptAt == null || item.LastAttemptAt <= retryBefore)
            .OrderBy(item => item.RaisedAt).Take(100).ToListAsync(token);
        foreach (CollectionAlertEvent item in pending)
        {
            bool recovery = item.ClosedAt is not null && item.RaisedNotifiedAt is not null;
            item.LastAttemptAt = now;
            await db.SaveChangesAsync(token);
            bool sent = await notifier.SendAsync(recovery ? $"{item.Title}恢复" : $"{item.Title}告警",
                $"采集对象 {item.SubjectCode}：{item.Title}。", recovery, token);
            if (!sent)
            {
                continue;
            }

            if (recovery)
            {
                item.RecoveryNotifiedAt = now;
            }
            else
            {
                item.RaisedNotifiedAt = now;
                // 已恢复的事件下一轮立即发送恢复通知，保持告警和恢复的顺序。
                item.LastAttemptAt = item.ClosedAt is null ? now : null;
            }

            await db.SaveChangesAsync(token);
        }
    }
}
