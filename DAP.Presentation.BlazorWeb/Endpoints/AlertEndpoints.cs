using DAP.Core.Shared.Catalog;
using DAP.Infrastructure.DataAccess.Persistence;
using DAP.Presentation.BlazorWeb.Security;
using DAP.Presentation.BlazorWeb.Services.Alerting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DAP.Presentation.BlazorWeb.Endpoints;

/// <summary>
/// 告警查询端点：按当前时刻实时判定离线点位（与后台评估器共用同一条
/// <see cref="OfflinePointAlertRule"/> 规则，保证页面看到的口径与通知口径一致）。
///
/// 挂平台运维权限（action.system.manage）：与审计查询同组受众。
/// </summary>
public static class AlertEndpoints
{
    public static IEndpointRouteBuilder MapAlertEndpoints(this IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints.MapGroup("/api/alerts")
            .WithTags("Alerts")
            .RequirePermission(AuthorizationCatalog.SystemManagePermission);

        group.MapGet(
                "/offline",
                async (
                    DataAcquisitionPlatformDbContext db,
                    IOptions<PlatformAlertOptions> options,
                    CancellationToken cancellationToken) =>
                {
                    int offlineMinutes = Math.Max(1, options.Value.OfflineMinutes);
                    DateTimeOffset now = DateTimeOffset.UtcNow;

                    // 判定规则是 C# 纯函数（EF 无法翻译）：查询只做启用过滤与列裁剪，
                    // 离线判定在内存中执行。启用点位量级为百级，全量装内存无压力。
                    List<OfflinePointDto> offline = (await db.CollectionPoints.AsNoTracking()
                            .Where(point => point.IsEnabled)
                            .OrderByDescending(point => point.LastSuccessfulCommunicationAt)
                            .Select(point => new
                            {
                                point.Id,
                                point.Code,
                                point.Name,
                                point.LastSuccessfulCommunicationAt,
                                point.LastError
                            })
                            .ToListAsync(cancellationToken))
                        .Where(point => OfflinePointAlertRule.IsOffline(
                            true,
                            point.LastSuccessfulCommunicationAt,
                            now,
                            offlineMinutes))
                        .Select(point => new OfflinePointDto(
                            point.Id,
                            point.Code,
                            point.Name,
                            point.LastSuccessfulCommunicationAt,
                            point.LastError))
                        .ToList();

                    return Results.Ok(new { offlineMinutes, checkedAt = now, offline });
                })
            .WithName("GetOfflinePointAlerts");

        group.MapGet("/events", async (int? page, bool? active, CollectionAlertEventService events,
                CancellationToken cancellationToken) =>
            Results.Ok(await events.ReadAsync(page ?? 1, active == true, cancellationToken)))
            .WithName("GetCollectionAlertEvents");

        group.MapPost("/events/{id:guid}/acknowledge",
                async (Guid id, CollectionAlertEventService events, CancellationToken cancellationToken) =>
                {
                    try
                    {
                        return Results.Ok(await events.AcknowledgeAsync(id, cancellationToken));
                    }
                    catch (DAP.Core.Domain.Services.CollectionDataRejectedException ex)
                    {
                        return Results.ValidationProblem(new Dictionary<string, string[]>
                        {
                            ["Alert"] = [ex.UserMessage]
                        });
                    }
                })
            .WithName("AcknowledgeCollectionAlert");

        return endpoints;
    }

    /// <summary>离线点位条目：点位标识与最后成功通信时刻。</summary>
    private sealed record OfflinePointDto(
        Guid Id,
        string Code,
        string Name,
        DateTimeOffset? LastSuccessfulCommunicationAt,
        string? LastError);
}
