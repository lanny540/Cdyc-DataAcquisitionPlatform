using DAP.Infrastructure.DataAccess.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DAP.Presentation.BlazorWeb.Services;

/// <summary>
/// 写入定时采集的失败状态，不修改点位配置。
/// </summary>
public sealed class CollectionPointStateSynchronizer(DataAcquisitionPlatformDbContext db)
{
    public Task<int> RecordFailureAsync(
        Guid definitionId, string error, DateTimeOffset executedAt, CancellationToken cancellationToken = default)
    {
        return db.CollectionPoints
            .Where(point => point.IsEnabled && db.ManagedDataDefinitions.Any(definition =>
                definition.Id == definitionId && definition.IsEnabled && definition.CollectionPointId == point.Id))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(point => point.CommunicationStatus, "离线")
                .SetProperty(point => point.LastError, error)
                .SetProperty(point => point.UpdatedAt, executedAt.ToUniversalTime()), cancellationToken);
    }
}
