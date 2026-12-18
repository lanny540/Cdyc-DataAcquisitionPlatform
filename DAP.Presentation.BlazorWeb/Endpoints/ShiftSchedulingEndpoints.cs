using DAP.Core.Domain.Services;
using DAP.Core.Shared.Catalog;
using DAP.Core.Shared.Contracts;
using DAP.Presentation.BlazorWeb.Security;
using DAP.Presentation.BlazorWeb.Services;

namespace DAP.Presentation.BlazorWeb.Endpoints;

/// <summary>
/// 提供班组排班相关 API 端点映射。
/// </summary>
public static class ShiftSchedulingEndpoints
{
    /// <summary>
    /// 上传体积限制，与 Excel 解析器保持一致，超出直接拒绝而不进入解析流程。
    /// </summary>
    private const long MaxUploadBytes = ShiftScheduleExcelParser.MaxFileSizeBytes;

    /// <summary>
    /// 允许上传的扩展名白名单。
    /// </summary>
    private static readonly string[] AllowedExtensions = [".xlsx", ".xlsm", ".xls"];

    /// <summary>
    /// 映射班组排班相关 API 端点。
    ///
    /// 配置组要求「钞纸域 + 配置等级」，写操作另需排班配置权限点；
    /// 独立只读组只要求钞纸域，供查看级日历与车间终端使用，不包含导入元数据或写能力。
    /// </summary>
    /// <param name="endpoints">端点路由构建器。</param>
    /// <returns>当前端点路由构建器。</returns>
    public static IEndpointRouteBuilder MapShiftSchedulingEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // 配置组：钞纸域 + 配置等级；写操作（导入/清空）另加排班配置权限点。
        RouteGroupBuilder group = endpoints.MapGroup("/api/shift-schedules")
            .WithTags("ShiftSchedules")
            .RequireBanknotePaperDomain()
            .RequireConfigureAccess();

        MapConfiguredShiftScheduleEndpoints(group);

        // 独立只读组：只要求钞纸域，供查看级日历与车间终端使用，
        // 不包含导入元数据或写能力。
        RouteGroupBuilder readOnlyGroup = endpoints.MapGroup("/api/shift-schedule-view")
            .WithTags("ShiftScheduleView")
            .RequireBanknotePaperDomain();

        MapReadOnlyShiftScheduleViewEndpoints(readOnlyGroup);

        return endpoints;
    }

    /// <summary>
    /// 配置级端点：排班状态、Excel 导入与清空。
    /// </summary>
    private static void MapConfiguredShiftScheduleEndpoints(RouteGroupBuilder group)
    {
        group.MapGet(
                "/status",
                async (IShiftSchedulingService service, CancellationToken cancellationToken) =>
                {
                    ShiftScheduleStatusDto status = await service.GetStatusAsync(cancellationToken);
                    return Results.Ok(status);
                })
            .WithName("GetShiftScheduleStatus");

        group.MapPost(
                "/import",
                async (HttpRequest request, IShiftSchedulingService service, CancellationToken cancellationToken) =>
                {
                    if (!request.HasFormContentType)
                    {
                        return Results.BadRequest(new { message = "请以 multipart/form-data 方式上传 Excel 文件。" });
                    }

                    IFormCollection form = await request.ReadFormAsync(cancellationToken);
                    if (form.Files.Count == 0)
                    {
                        return Results.BadRequest(new { message = "未选择要上传的 Excel 文件。" });
                    }

                    IFormFile file = form.Files[0];

                    if (file.Length > MaxUploadBytes)
                    {
                        return Results.BadRequest(new
                        {
                            message = $"文件体积 {file.Length / 1024} KB 超过 {MaxUploadBytes / 1024} KB 上限。"
                        });
                    }

                    string extension = Path.GetExtension(file.FileName);
                    if (!AllowedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
                    {
                        return Results.BadRequest(new { message = $"不支持的文件类型 {extension}，请上传 .xlsx 或 .xls 文件。" });
                    }

                    await using Stream stream = file.OpenReadStream();
                    ShiftScheduleImportResultDto result =
                        await service.ImportAsync(file.FileName, stream, cancellationToken);

                    return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
                })
            .WithName("ImportShiftSchedule")
            .RequirePermission(AuthorizationCatalog.ShiftManagePermission)
            .DisableAntiforgery();

        group.MapDelete(
                "/",
                async (IShiftSchedulingService service, CancellationToken cancellationToken) =>
                {
                    await service.ClearAsync();
                    return Results.NoContent();
                })
            .WithName("ClearShiftSchedules")
            .RequirePermission(AuthorizationCatalog.ShiftManagePermission);
    }

    /// <summary>
    /// 查看级只读端点：班组清单、日历区间查询与单班组明细。
    /// </summary>
    private static void MapReadOnlyShiftScheduleViewEndpoints(RouteGroupBuilder readOnlyGroup)
    {
        readOnlyGroup.MapGet(
                "/teams",
                async (IShiftSchedulingService service, CancellationToken cancellationToken) =>
                {
                    ShiftScheduleStatusDto status = await service.GetStatusAsync(cancellationToken);
                    return Results.Ok(status.Teams);
                })
            .WithName("GetShiftScheduleTeams");

        readOnlyGroup.MapGet(
                "/calendar",
                async (
                    DateOnly? from,
                    DateOnly? to,
                    string? teamCode,
                    IShiftSchedulingService service,
                    CancellationToken cancellationToken) =>
                {
                    DateOnly today = DateOnly.FromDateTime(DateTime.Now);
                    DateOnly rangeStart = from ?? today.AddDays(-30);
                    DateOnly rangeEnd = to ?? today.AddDays(30);

                    // 日历跨度限制为一年，避免传入异常区间导致返回体过大。
                    if (rangeEnd.DayNumber - rangeStart.DayNumber > 366)
                    {
                        return Results.BadRequest(new { message = "查询跨度不能超过 366 天。" });
                    }

                    IReadOnlyCollection<DailyShiftScheduleDto> calendar = await service.GetCalendarAsync(
                        rangeStart, rangeEnd, teamCode, cancellationToken);

                    return Results.Ok(calendar);
                })
            .WithName("GetShiftScheduleCalendar");

        readOnlyGroup.MapGet(
                "/teams/{teamCode}",
                async (
                    string teamCode,
                    DateOnly? from,
                    DateOnly? to,
                    IShiftSchedulingService service,
                    CancellationToken cancellationToken) =>
                {
                    DateOnly today = DateOnly.FromDateTime(DateTime.Now);
                    IReadOnlyCollection<DailyShiftScheduleDto> calendar = await service.GetCalendarAsync(
                        from ?? today.AddDays(-30), to ?? today.AddDays(30), teamCode, cancellationToken);

                    ShiftScheduleRowDto[] rows = calendar
                        .SelectMany(item => item.Rows)
                        .ToArray();

                    if (rows.Length == 0)
                    {
                        return Results.NotFound(new { message = "该班组在所选区间内没有排班记录。" });
                    }

                    int dutyShifts = rows.Count(item => !item.IsRestDay);

                    return Results.Ok(new TeamShiftScheduleDto(
                        rows[0].TeamCode,
                        rows[0].TeamName,
                        rows.OrderBy(item => item.WorkDate).ThenBy(item => item.StartTime).ToArray(),
                        dutyShifts,
                        Math.Round(rows.Sum(item => item.DurationHours), 2),
                        rows.Count(item => item.IsRestDay)));
                })
            .WithName("GetTeamShiftSchedule");
    }
}
