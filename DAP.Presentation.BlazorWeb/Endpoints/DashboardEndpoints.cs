using DAP.Core.Domain.Services;
using DAP.Core.Shared.Contracts;
using DAP.Presentation.BlazorWeb.Security;
using DAP.Presentation.BlazorWeb.Services;

namespace DAP.Presentation.BlazorWeb.Endpoints;

/// <summary>
/// 提供看板相关 API 端点映射。
/// </summary>
public static class DashboardEndpoints
{
    /// <summary>
    /// 映射看板相关 API 端点。
    /// </summary>
    /// <param name="endpoints">端点路由构建器。</param>
    /// <returns>当前端点路由构建器。</returns>
    public static IEndpointRouteBuilder MapDashboardEndpoints(this IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder dashboardGroup = endpoints.MapGroup("/api/dashboard").WithTags("Dashboard")
            .RequirePlatformAdmin();
        dashboardGroup.MapGet(
                "/overview",
                async (IDataAcquisitionPlatformService platformService, CollectionDataAccessService dataAccess,
                    CancellationToken cancellationToken) =>
                {
                    await dataAccess.EnsurePlatformAdminAsync(cancellationToken);
                    DashboardOverviewDto overview = await platformService.GetDashboardOverviewAsync(cancellationToken);
                    return Results.Ok(overview);
                })
            .WithName("GetDashboardOverview");

        return endpoints;
    }
}
