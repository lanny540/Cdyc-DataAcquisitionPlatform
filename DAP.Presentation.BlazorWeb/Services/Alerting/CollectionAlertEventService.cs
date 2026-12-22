using DAP.Core.Domain.Entities;
using DAP.Core.Domain.Services;
using DAP.Core.Shared.Contracts;
using DAP.Infrastructure.DataAccess.Persistence;
using DAP.Presentation.BlazorWeb.Security;
using DAP.Presentation.BlazorWeb.Security.Auditing;
using Microsoft.EntityFrameworkCore;

namespace DAP.Presentation.BlazorWeb.Services.Alerting;

/// <summary>平台管理员查询与确认采集告警。</summary>
public sealed class CollectionAlertEventService(
    DataAcquisitionPlatformDbContext db,
    CollectionDataAccessService access,
    ICurrentUserContext currentUser,
    AuditLogWriter audit)
{
    private const int PageSize = 50;

    public async Task<CollectionAlertEventPage> ReadAsync(int page, bool activeOnly,
        CancellationToken cancellationToken = default)
    {
        await access.EnsurePlatformAdminAsync(cancellationToken);
        page = Math.Clamp(page, 1, 100000);
        IQueryable<CollectionAlertEvent> query = db.CollectionAlertEvents.AsNoTracking();
        if (activeOnly)
        {
            query = query.Where(item => item.ClosedAt == null);
        }

        int total = await query.CountAsync(cancellationToken);
        List<CollectionAlertEventDto> items = await query.OrderByDescending(item => item.RaisedAt)
            .ThenByDescending(item => item.Id).Skip((page - 1) * PageSize).Take(PageSize)
            .Select(item => ToDto(item)).ToListAsync(cancellationToken);
        return new CollectionAlertEventPage(items, total);
    }

    public async Task<CollectionAlertEventDto> AcknowledgeAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await access.EnsurePlatformAdminAsync(cancellationToken);
        CurrentUser actor = await currentUser.GetUserAsync(cancellationToken)
                            ?? throw new ForbiddenAccessException("当前账号无权确认告警。");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        int updated = await db.CollectionAlertEvents
            .Where(item => item.Id == id && item.ClosedAt == null && item.AcknowledgedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.AcknowledgedAt, now)
                .SetProperty(item => item.AcknowledgedBy, actor.UserName), cancellationToken);
        CollectionAlertEvent? item = await db.CollectionAlertEvents.AsNoTracking()
            .SingleOrDefaultAsync(eventItem => eventItem.Id == id, cancellationToken);
        if (item is null || (updated == 0 && item.ClosedAt is not null))
        {
            throw new CollectionDataRejectedException("告警不存在或已关闭，无法确认。");
        }

        if (updated == 1)
        {
            await audit.RecordAsync(actor, "collection-alert.acknowledge", "collection-alert", id.ToString(),
                item.SubjectCode, true, new { item.Kind }, cancellationToken);
        }

        return ToDto(item);
    }

    private static CollectionAlertEventDto ToDto(CollectionAlertEvent item) => new(
        item.Id, item.SubjectId, item.Kind, item.SubjectCode, item.Title, item.RaisedAt, item.AcknowledgedAt,
        item.AcknowledgedBy, item.ClosedAt, item.CloseReason, item.RaisedNotifiedAt, item.RecoveryNotifiedAt);
}
