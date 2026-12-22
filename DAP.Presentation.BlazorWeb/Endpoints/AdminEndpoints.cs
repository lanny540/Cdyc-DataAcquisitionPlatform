using DAP.Core.Shared.Catalog;
using DAP.Core.Shared.Contracts;
using DAP.Presentation.BlazorWeb.Security;
using DAP.Presentation.BlazorWeb.Security.Auditing;
using DAP.Presentation.BlazorWeb.Security.Directory;

namespace DAP.Presentation.BlazorWeb.Endpoints;

/// <summary>
/// 提供域与页面配置、部门与授权矩阵的管理端点（api/admin/*）。
///
/// 策略按操作对象拆分：域与页面归 action.domain.manage，部门与授权矩阵归
/// action.department.manage——两者都是超管职责，拆开是为了将来把部门管理
/// 单独下放时不必改端点。
/// </summary>
public static class AdminEndpoints
{
    /// <summary>
    /// 映射管理端点。
    /// </summary>
    /// <param name="endpoints">端点路由构建器。</param>
    /// <returns>当前端点路由构建器。</returns>
    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder endpoints)
    {
        MapDomainEndpoints(endpoints);
        MapDepartmentEndpoints(endpoints);
        MapUserEndpoints(endpoints);
        MapAuditLogEndpoints(endpoints);
        MapDirectorySyncEndpoints(endpoints);
        return endpoints;
    }

    /// <summary>
    /// 域与页面配置端点（action.domain.manage）。
    /// </summary>
    private static void MapDomainEndpoints(IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints.MapGroup("/api/admin/domains")
            .WithTags("AdminDomains")
            .RequirePermission(Authorization_DomainManage);

        group.MapGet(
                "/",
                async (AdminDomainService service, CancellationToken cancellationToken) =>
                    Results.Ok(await service.GetDomainsAsync(cancellationToken)))
            .WithName("GetAdminDomains");

        group.MapPost(
                "/",
                async (AdminDomainUpsertRequest request, AdminDomainService service,
                        CancellationToken cancellationToken) =>
                    EndpointResults.FromOperation(await service.CreateDomainAsync(request, cancellationToken)))
            .WithName("CreateAdminDomain");

        group.MapPut(
                "/{domainId:guid}",
                async (Guid domainId, AdminDomainUpsertRequest request, AdminDomainService service,
                        CancellationToken cancellationToken) =>
                    EndpointResults.FromOperation(
                        await service.UpdateDomainAsync(domainId, request, cancellationToken)))
            .WithName("UpdateAdminDomain");

        group.MapDelete(
                "/{domainId:guid}",
                async (Guid domainId, AdminDomainService service, CancellationToken cancellationToken) =>
                    EndpointResults.FromOperation(await service.DeleteDomainAsync(domainId, cancellationToken)))
            .WithName("DeleteAdminDomain");

        group.MapPut(
                "/pages/{pageId:guid}",
                async (Guid pageId, AdminDomainPageUpdateRequest request, AdminDomainService service,
                        CancellationToken cancellationToken) =>
                    EndpointResults.FromOperation(
                        await service.UpdateDomainPageAsync(pageId, request, cancellationToken)))
            .WithName("UpdateAdminDomainPage");

        group.MapPost(
                "/pages/{pageId:guid}/reset",
                async (Guid pageId, AdminDomainService service, CancellationToken cancellationToken) =>
                    EndpointResults.FromOperation(
                        await service.ResetDomainPageAsync(pageId, cancellationToken)))
            .WithName("ResetAdminDomainPage");

        // 只允许删除「代码里已下线」的页面记录；仍存在的页面删了会在下次启动被对账重建。
        group.MapDelete(
                "/pages/{pageId:guid}",
                async (Guid pageId, AdminDomainService service, CancellationToken cancellationToken) =>
                    EndpointResults.FromOperation(
                        await service.DeleteDomainPageAsync(pageId, cancellationToken)))
            .WithName("DeleteAdminDomainPage");
    }

    /// <summary>
    /// 部门与授权矩阵端点（action.department.manage）。
    /// </summary>
    private static void MapDepartmentEndpoints(IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints.MapGroup("/api/admin/departments")
            .WithTags("AdminDepartments")
            .RequirePermission(Authorization_DepartmentManage);

        group.MapGet(
                "/",
                async (AdminDomainService service, CancellationToken cancellationToken) =>
                    Results.Ok(await service.GetDepartmentsAsync(cancellationToken)))
            .WithName("GetAdminDepartments");

        group.MapPost(
                "/",
                async (AdminDepartmentUpsertRequest request, AdminDomainService service,
                        CancellationToken cancellationToken) =>
                    EndpointResults.FromOperation(await service.CreateDepartmentAsync(request, cancellationToken)))
            .WithName("CreateAdminDepartment");

        group.MapPut(
                "/{departmentId:guid}",
                async (Guid departmentId, AdminDepartmentUpsertRequest request, AdminDomainService service,
                        CancellationToken cancellationToken) =>
                    EndpointResults.FromOperation(
                        await service.UpdateDepartmentAsync(departmentId, request, cancellationToken)))
            .WithName("UpdateAdminDepartment");

        group.MapPut(
                "/{departmentId:guid}/grants",
                async (Guid departmentId, AdminDepartmentGrantsRequest request, AdminDomainService service,
                        CancellationToken cancellationToken) =>
                    EndpointResults.FromOperation(
                        await service.UpdateDepartmentGrantsAsync(departmentId, request, cancellationToken)))
            .WithName("UpdateAdminDepartmentGrants");
    }

    /// <summary>
    /// 用户与角色端点（action.user.manage）。超级管理员在策略提供程序里短路，
    /// 部门管理员靠该权限点进入，服务内再按部门收窄。
    /// </summary>
    private static void MapUserEndpoints(IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints.MapGroup("/api/admin/users")
            .WithTags("AdminUsers")
            .RequirePermission(Authorization_UserManage);

        group.MapGet(
                "/",
                async (string? keyword, AdminUserService service, CancellationToken cancellationToken) =>
                    Results.Ok(await service.GetUsersAsync(keyword, cancellationToken)))
            .WithName("GetAdminUsers");

        group.MapGet(
                "/roles",
                async (AdminUserService service, CancellationToken cancellationToken) =>
                    Results.Ok(await service.GetAssignableRolesAsync(cancellationToken)))
            .WithName("GetAdminAssignableRoles");

        group.MapPost(
                "/",
                async (AdminUserCreateRequest request, AdminUserService service,
                        CancellationToken cancellationToken) =>
                    EndpointResults.FromOperation(await service.CreateUserAsync(request, cancellationToken)))
            .WithName("CreateAdminUser");

        group.MapPut(
                "/{userId:guid}",
                async (Guid userId, AdminUserUpdateRequest request, AdminUserService service,
                        CancellationToken cancellationToken) =>
                    EndpointResults.FromOperation(
                        await service.UpdateUserAsync(userId, request, cancellationToken)))
            .WithName("UpdateAdminUser");

        group.MapPut(
                "/{userId:guid}/department",
                async (Guid userId, AdminUserDepartmentRequest request, AdminUserService service,
                        CancellationToken cancellationToken) =>
                    EndpointResults.FromOperation(
                        await service.UpdateUserDepartmentAsync(userId, request, cancellationToken)))
            .WithName("UpdateAdminUserDepartment");

        group.MapPut(
                "/{userId:guid}/roles",
                async (Guid userId, AdminUserRolesRequest request, AdminUserService service,
                        CancellationToken cancellationToken) =>
                    EndpointResults.FromOperation(
                        await service.UpdateUserRolesAsync(userId, request, cancellationToken)))
            .WithName("UpdateAdminUserRoles");

        group.MapPost(
                "/{userId:guid}/reset-password",
                async (Guid userId, AdminUserResetPasswordRequest request, AdminUserService service,
                        CancellationToken cancellationToken) =>
                    EndpointResults.FromOperation(
                        await service.ResetPasswordAsync(userId, request, cancellationToken)))
            .WithName("ResetAdminUserPassword");

        group.MapPost(
                "/batch-status",
                async (AdminUserBatchStatusRequest request, AdminUserService service,
                        CancellationToken cancellationToken) =>
                    EndpointResults.FromOperation(
                        await service.SetUsersEnabledAsync(request, cancellationToken)))
            .WithName("SetAdminUsersEnabled");

        group.MapPost(
                "/handover",
                async (SuperAdminHandoverRequest request, AdminUserService service,
                        CancellationToken cancellationToken) =>
                    EndpointResults.FromOperation(
                        await service.HandoverSuperAdminAsync(request, cancellationToken)))
            .WithName("HandoverSuperAdmin");
    }

    /// <summary>
    /// 审计查询端点（action.system.manage）：只读端点，没有写端点。
    /// </summary>
    private static void MapAuditLogEndpoints(IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints.MapGroup("/api/audit-logs")
            .WithTags("AuditLogs")
            .RequirePermission(Authorization_SystemManage);

        group.MapGet(
                "/",
                async (DateTimeOffset? from, DateTimeOffset? to, string? userName, string? targetType,
                    string? result, int? page, int? pageSize, AdminAuditService service,
                    CancellationToken cancellationToken) =>
                {
                    AuditLogFilter filter = new(
                        from, to, userName, targetType, result, page ?? 1, pageSize ?? 50);

                    return Results.Ok(await service.QueryAsync(filter, cancellationToken));
                })
            .WithName("GetAuditLogs");

        group.MapGet(
                "/export",
                async (DateTimeOffset? from, DateTimeOffset? to, string? userName, string? targetType,
                    string? result, AdminAuditService service, CancellationToken cancellationToken) =>
                {
                    AuditLogFilter filter = new(from, to, userName, targetType, result);

                    string csv = await service.ExportCsvAsync(filter, cancellationToken);
                    string fileName = $"audit-{DateTimeOffset.Now:yyyyMMddHHmmss}.csv";

                    return Results.File(
                        System.Text.Encoding.UTF8.GetBytes(csv),
                        "text/csv; charset=utf-8",
                        fileName);
                })
            .WithName("ExportAuditLogs");
    }

    /// <summary>
    /// 目录同步端点（action.system.manage）：状态查询与手工触发。
    ///
    /// 策略用 action.system.manage 而不是 action.user.manage——部门管理员也持有
    /// action.user.manage，但一次同步会跨部门建号、停用与改归属，远超「只管本部门
    /// 账号」的范围。界面本来也只在超管时显示这一块。
    /// </summary>
    private static void MapDirectorySyncEndpoints(IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints.MapGroup("/api/admin/directory")
            .WithTags("AdminDirectory")
            .RequirePermission(Authorization_SystemManage);

        group.MapGet(
                "/",
                async (DirectorySyncService service, CancellationToken cancellationToken) =>
                    Results.Ok(await service.GetStatusAsync(cancellationToken)))
            .WithName("GetDirectorySyncStatus");

        group.MapPost(
                "/sync",
                async (DirectorySyncService service, ICurrentUserContext currentUser,
                    CancellationToken cancellationToken) =>
                {
                    CurrentUser? actor = await currentUser.GetUserAsync(cancellationToken);
                    DirectorySyncRunDto result = await service.RunAsync(actor, "manual", cancellationToken);

                    return result.Succeeded
                        ? Results.Ok(result)
                        : Results.BadRequest(new { message = result.Message });
                })
            .WithName("RunDirectorySync");

        group.MapPost(
                "/issues/{issueId:guid}/resolve",
                async (Guid issueId, DirectorySyncService service, ICurrentUserContext currentUser,
                    CancellationToken cancellationToken) =>
                {
                    CurrentUser? actor = await currentUser.GetUserAsync(cancellationToken);
                    return EndpointResults.FromOperation(
                        await service.ResolveIssueAsync(issueId, actor, cancellationToken));
                })
            .WithName("ResolveDirectorySyncIssue");
    }

    private const string Authorization_DomainManage = AuthorizationCatalog.DomainManagePermission;
    private const string Authorization_DepartmentManage = AuthorizationCatalog.DepartmentManagePermission;
    private const string Authorization_UserManage = AuthorizationCatalog.UserManagePermission;
    private const string Authorization_SystemManage = AuthorizationCatalog.SystemManagePermission;
}
