using DAP.Core.Domain.Entities;
using DAP.Core.Shared.Catalog;
using DAP.Core.Shared.Contracts;
using DAP.Infrastructure.DataAccess.Persistence;
using DAP.Presentation.BlazorWeb.Security;
using DAP.Presentation.BlazorWeb.Security.Auditing;
using Microsoft.EntityFrameworkCore;

namespace DAP.Presentation.BlazorWeb.Services;

/// <summary>统一约束 HTTP 与服务端组件的采集数据读取范围。</summary>
public sealed class CollectionDataAccessService(
    DataAcquisitionPlatformDbContext db,
    ICurrentUserContext currentUser,
    TimeProvider? timeProvider = null)
{
    public async Task<IReadOnlyList<CollectionDataRecordDto>> ReadAsync(
        int limit, string? domainCode, CancellationToken cancellationToken = default, bool recent = false)
    {
        IQueryable<CollectionPoint> points = await GetScopedPointsAsync(domainCode, cancellationToken);
        IQueryable<CollectionDataRecord> records = RecordsFor(points);
        if (recent)
        {
            return await Project(records).Take(Math.Clamp(limit, 1, 500)).ToListAsync(cancellationToken);
        }

        var latest = records.GroupBy(record => new { record.CollectionPointId, record.MetricName })
            .Select(group => new
            {
                group.Key.CollectionPointId, group.Key.MetricName, At = group.Max(record => record.CollectedAt)
            });
        IQueryable<CollectionDataRecord> snapshot = from record in records
            join item in latest
                on new { record.CollectionPointId, record.MetricName, At = record.CollectedAt }
                equals new { item.CollectionPointId, item.MetricName, item.At }
            select record;
        List<CollectionDataRecordDto> rows = await Project(snapshot).Take(Math.Clamp(limit, 1, 500))
            .ToListAsync(cancellationToken);
        Guid[] ids = rows.Select(row => row.CollectionPointId).Distinct().ToArray();
        if (ids.Length == 0)
        {
            return rows;
        }

        Dictionary<Guid, int> intervals = await db.ManagedDataDefinitions.AsNoTracking()
            .Where(node => node.CollectionPointId.HasValue && ids.Contains(node.CollectionPointId.Value))
            .ToDictionaryAsync(node => node.CollectionPointId!.Value, node => node.CollectionIntervalSeconds,
                cancellationToken);
        DateTimeOffset now = (timeProvider ?? TimeProvider.System).GetUtcNow();
        return rows.Select(row => row with
        {
            IsStale = now - row.CollectedAt > TimeSpan.FromSeconds(
                intervals.TryGetValue(row.CollectionPointId, out int seconds) ? Math.Max(60, seconds * 3d) : 900)
        }).ToArray();
    }

    public async Task<CollectionHistoryPage> ReadHistoryAsync(
        CollectionHistoryQuery query, CancellationToken cancellationToken = default)
    {
        if (!query.IsValid)
        {
            throw new InvalidOperationException("请选择采集点及有效日期范围，单次最多查询 31 天。");
        }

        IQueryable<CollectionPoint> points = (await GetScopedPointsAsync(query.DomainCode, cancellationToken))
            .Where(point => point.Id == query.PointId);
        if (!await points.AnyAsync(cancellationToken))
        {
            throw Denied();
        }

        DateTimeOffset from = query.From.ToUniversalTime();
        DateTimeOffset to = query.To.ToUniversalTime();
        IQueryable<CollectionDataRecord> records = RecordsFor(points)
            .Where(record => record.CollectedAt >= from && record.CollectedAt < to);
        int total = await records.CountAsync(cancellationToken);
        List<CollectionDataRecordDto> page = await Project(records)
            .Skip((query.Page - 1) * CollectionHistoryQuery.PageSize).Take(CollectionHistoryQuery.PageSize)
            .ToListAsync(cancellationToken);
        return new CollectionHistoryPage(page, total);
    }

    /// <summary>单次导出的行数上限：31 天窗口内正常点位读数远低于此，
    /// 上限只挡「误查整年」与恶意拉取，防止内存被单请求打爆。</summary>
    public const int MaxExportRows = 100_000;

    /// <summary>
    /// 按历史查询口径导出 CSV：权限、点位范围与时间窗校验与
    /// <see cref="ReadHistoryAsync"/> 完全一致（同一入口读数据，杜绝「查询能看、导出能多拿」的口径分叉）。
    /// </summary>
    /// <param name="query">历史查询条件。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>CSV 文本（UTF-8，含 BOM 头由响应层写入）。</returns>
    public async Task<string> ExportHistoryCsvAsync(
        CollectionHistoryQuery query, CancellationToken cancellationToken = default)
    {
        if (!query.IsValid)
        {
            throw new InvalidOperationException("请选择采集点及有效日期范围，单次最多查询 31 天。");
        }

        IQueryable<CollectionPoint> points = (await GetScopedPointsAsync(query.DomainCode, cancellationToken))
            .Where(point => point.Id == query.PointId);
        if (!await points.AnyAsync(cancellationToken))
        {
            throw Denied();
        }

        DateTimeOffset from = query.From.ToUniversalTime();
        DateTimeOffset to = query.To.ToUniversalTime();
        List<CollectionDataRecordDto> rows = await Project(RecordsFor(points)
                .Where(record => record.CollectedAt >= from && record.CollectedAt < to))
            .Take(MaxExportRows)
            .ToListAsync(cancellationToken);

        System.Text.StringBuilder builder = new(rows.Count * 64);
        builder.Append("点位编码,点位名称,指标,数值,单位,采集时间,入库时间\n");

        foreach (CollectionDataRecordDto row in rows)
        {
            AppendCsvField(builder, row.CollectionPointCode);
            builder.Append(',');
            AppendCsvField(builder, row.CollectionPointName);
            builder.Append(',');
            AppendCsvField(builder, row.MetricName);
            builder.Append(',');
            builder.Append(row.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            builder.Append(',');
            AppendCsvField(builder, row.Unit);
            builder.Append(',');
            builder.Append(row.CollectedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff"));
            builder.Append(',');
            builder.Append((row.InsertedAt ?? row.CollectedAt).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff"));
            builder.Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>
    /// 追加一个 CSV 字段：含逗号、引号或换行时按 RFC 4180 用引号包裹并转义内部引号。
    /// </summary>
    private static void AppendCsvField(System.Text.StringBuilder builder, string? value)
    {
        string field = value ?? string.Empty;

        if (field.IndexOfAny([',', '"', '\n', '\r']) >= 0)
        {
            builder.Append('"').Append(field.Replace("\"", "\"\"", StringComparison.Ordinal)).Append('"');
            return;
        }

        builder.Append(field);
    }

    private IQueryable<CollectionDataRecord> RecordsFor(IQueryable<CollectionPoint> points)
    {
        return db.CollectionDataRecords.AsNoTracking()
            .Where(record => points.Select(point => point.Id).Contains(record.CollectionPointId));
    }

    private async Task<IQueryable<CollectionPoint>> GetScopedPointsAsync(
        string? domainCode, CancellationToken cancellationToken)
    {
        CurrentUser user = await currentUser.GetUserAsync(cancellationToken) ?? throw Denied();
        if (PlatformClaimsFactory.ReadPageLevel(user.Principal) < AuthorizationCatalog.ViewAccessLevel)
        {
            throw Denied();
        }

        if (user.IsSuperAdmin)
        {
            await RequireCurrentAdminAsync(user, cancellationToken);
        }

        IQueryable<BusinessDomain> domains = GetVisibleDomains(user);
        string? requestedCode = string.IsNullOrWhiteSpace(domainCode) ? null : domainCode.Trim();
        IQueryable<CollectionPoint> points = db.CollectionPoints.AsNoTracking();

        if (requestedCode is not null)
        {
            domains = domains.Where(domain => domain.Code == requestedCode);
            if (!await domains.AnyAsync(cancellationToken))
            {
                throw Denied();
            }
        }

        if (!user.IsSuperAdmin || requestedCode is not null)
        {
            IQueryable<Guid> domainIds = domains.Select(domain => domain.Id);
            points = points.Where(point =>
                (point.OwnerDomainId.HasValue && domainIds.Contains(point.OwnerDomainId.Value)) ||
                point.DomainShares.Any(share => domainIds.Contains(share.DomainId)));
        }

        return points;
    }

    private static IQueryable<CollectionDataRecordDto> Project(IQueryable<CollectionDataRecord> records)
    {
        return records.OrderByDescending(record => record.CollectedAt).ThenByDescending(record => record.Id)
            .Select(record => new CollectionDataRecordDto(
                record.Id, record.CollectionPointId, record.CollectionPoint!.Code, record.CollectionPoint.Name,
                record.MetricName, record.Value, record.Unit, record.CollectedAt,
                record.CollectionPoint.OwnerDomain == null ? null : record.CollectionPoint.OwnerDomain.Name,
                record.InsertedAt, record.CollectionPoint.LastSuccessfulCommunicationAt, false,
                record.CollectionPoint.CommunicationStatus));
    }

    public async Task EnsurePlatformAdminAsync(CancellationToken cancellationToken)
    {
        CurrentUser user = await currentUser.GetUserAsync(cancellationToken) ?? throw Denied();
        await RequireCurrentAdminAsync(user, cancellationToken);
    }

    private async Task RequireCurrentAdminAsync(CurrentUser user, CancellationToken cancellationToken)
    {
        if (!user.IsSuperAdmin || user.UserId is not { } id ||
            !await db.AppUsers.AnyAsync(account => account.Id == id && account.IsEnabled &&
                                                   account.UserRoles.Any(link => link.Role!.IsEnabled &&
                                                       link.Role.Code == AuthorizationCatalog.SuperAdminRole),
                cancellationToken))
        {
            throw Denied();
        }
    }

    private IQueryable<BusinessDomain> GetVisibleDomains(CurrentUser user)
    {
        IQueryable<BusinessDomain> domains = db.BusinessDomains.AsNoTracking().Where(domain => !domain.IsSystem);
        if (user.IsSuperAdmin)
        {
            return domains;
        }

        string[] claimCodes = user.Principal.FindAll(AuthorizationCatalog.PlatformClaimTypes.Domain)
            .Select(claim => claim.Value).Distinct(StringComparer.Ordinal).ToArray();
        domains = domains.Where(domain => domain.IsEnabled && claimCodes.Contains(domain.Code));
        if (PlatformClaimsFactory.IsBoardTerminal(user.Principal))
        {
            return domains.Where(domain => domain.Code == AuthorizationCatalog.BanknotePaperDomain);
        }

        // 会话只收窄、不扩大；撤掉部门授权或停用账号后，旧电路也不能继续读取。
        Guid? userId = user.UserId;
        return userId is null
            ? domains.Where(_ => false)
            : domains.Where(domain =>
                db.DepartmentDomainGrants.Any(grant => grant.DomainId == domain.Id && grant.Department!.IsEnabled &&
                                                       db.AppUsers.Any(account => account.Id == userId &&
                                                           account.IsEnabled &&
                                                           account.DepartmentId == grant.DepartmentId)));
    }

    private static ForbiddenAccessException Denied()
    {
        return new ForbiddenAccessException("当前账号无权查看指定范围的采集数据。");
    }
}
