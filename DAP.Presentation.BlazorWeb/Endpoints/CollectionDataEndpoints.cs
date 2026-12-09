using DAP.Core.Domain.Services;
using DAP.Core.Shared.Catalog;
using DAP.Core.Shared.Contracts;
using DAP.Presentation.BlazorWeb.Security;
using DAP.Presentation.BlazorWeb.Services;

namespace DAP.Presentation.BlazorWeb.Endpoints;

/// <summary>
/// 提供采集数据相关 API 端点映射。
/// </summary>
public static class CollectionDataEndpoints
{
    /// <summary>
    /// 映射采集数据相关 API 端点。
    /// </summary>
    /// <param name="endpoints">端点路由构建器。</param>
    /// <returns>当前端点路由构建器。</returns>
    public static IEndpointRouteBuilder MapCollectionDataEndpoints(this IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder dataGroup = endpoints.MapGroup("/api/collection-data").WithTags("CollectionData")
            .RequireAuthorization();
        dataGroup.MapGet(
                "/",
                async (int? limit, string? domain, bool? recent, CollectionDataAccessService dataAccess,
                    CancellationToken cancellationToken) =>
                {
                    IReadOnlyList<CollectionDataRecordDto> records =
                        await dataAccess.ReadAsync(limit ?? 20, domain, cancellationToken, recent == true);
                    return Results.Ok(records);
                })
            .WithName("GetCollectionData");

        dataGroup.MapGet("/history", async (Guid pointId, DateTimeOffset from, DateTimeOffset to,
            int? page, string? domain, CollectionDataAccessService dataAccess, CancellationToken cancellationToken) =>
        {
            CollectionHistoryQuery query = new(pointId, from, to, page ?? 1, domain);
            if (!query.IsValid)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["History"] = ["请选择采集点及有效日期范围，单次最多查询 31 天。"]
                });
            }

            return Results.Ok(await dataAccess.ReadHistoryAsync(query, cancellationToken));
        }).WithName("GetCollectionHistory");

        dataGroup.MapPost(
                "/ingest",
                async (IngestCollectionDataRequest request, IDataAcquisitionPlatformService platformService,
                    CancellationToken cancellationToken) =>
                {
                    try
                    {
                        CollectionDataRecordDto savedRecord =
                            await platformService.IngestCollectionDataAsync(request, cancellationToken);
                        return Results.Ok(savedRecord);
                    }
                    catch (CollectionDataRejectedException ex)
                    {
                        return Results.ValidationProblem(new Dictionary<string, string[]>
                        {
                            ["CollectionData"] = [ex.UserMessage]
                        });
                    }
                })
            // 上报属于写操作：只要求钞纸域时，任何普通查看者（含车间只读终端）
            // 都能伪造测量值，这些值会直接进报表与能耗计算。
            // 采集端接入需要独立凭据（API Key）后再放开，不能复用人员权限。
            .RequireBanknotePaperDomain()
            .RequirePermission(AuthorizationCatalog.SystemManagePermission)
            .WithName("IngestCollectionData");

        return endpoints;
    }

}
