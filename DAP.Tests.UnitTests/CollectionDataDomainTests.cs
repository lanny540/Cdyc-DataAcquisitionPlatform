using DAP.Core.Domain.Entities;
using DAP.Core.Domain.Services;
using DAP.Core.Shared.Catalog;
using DAP.Core.Shared.Contracts;
using DAP.Infrastructure.DataAccess.Persistence;
using DAP.Infrastructure.DataAccess.Repositories;
using DAP.Infrastructure.DataAccess.Services;
using DAP.Presentation.BlazorWeb.Security;
using DAP.Presentation.BlazorWeb.Security.Auditing;
using DAP.Presentation.BlazorWeb.Services;
using DAP.Tests.UnitTests.TestDoubles;
using Microsoft.EntityFrameworkCore;

namespace DAP.Tests.UnitTests;

public sealed class CollectionDataDomainTests
{
    private const string Paper = AuthorizationCatalog.BanknotePaperDomain;
    private const string Printing = AuthorizationCatalog.BanknotePrintingDomain;
    private const string Energy = AuthorizationCatalog.EnergyDomain;
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ReaderFiltersBeforeLimitAndDeniesExplicitForeignDomain()
    {
        using SqliteTestDatabase database = new();
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        Fixture fixture = await SeedAsync(db);
        CollectionDataAccessService reader = CreateReader(db, fixture.Viewer.Id, [Paper, Energy]);

        CollectionDataRecordDto record = Assert.Single(await reader.ReadAsync(1, null));
        Assert.Equal("PAPER", record.CollectionPointCode);
        Assert.Equal("钞纸", record.OwnerDomainName);
        Assert.Single(await reader.ReadAsync(10, Paper));
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => reader.ReadAsync(10, Printing));
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => reader.ReadAsync(10, Energy));
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => reader.EnsurePlatformAdminAsync(default));
    }

    [Fact]
    public async Task LatestReturnsOneRowPerMetricAndDoesNotConfuseOnlineWithFreshData()
    {
        using SqliteTestDatabase database = new();
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        Fixture fixture = await SeedAsync(db);
        CollectionPoint paper = await db.CollectionPoints.SingleAsync(point => point.Code == "PAPER");
        paper.CommunicationStatus = "在线";
        paper.LastSuccessfulCommunicationAt = Now.AddHours(1);
        db.CollectionDataRecords.AddRange(
            new CollectionDataRecord
            {
                Id = Guid.NewGuid(),
                CollectionPointId = paper.Id,
                MetricName = "量",
                Unit = "t",
                CollectedAt = Now.AddSeconds(2),
                InsertedAt = Now.AddMinutes(1)
            },
            new CollectionDataRecord
            {
                Id = Guid.NewGuid(),
                CollectionPointId = paper.Id,
                MetricName = "压力",
                Unit = "kPa",
                CollectedAt = Now.AddSeconds(3)
            });
        await db.SaveChangesAsync();

        CollectionDataAccessService reader = CreateReader(db, fixture.Viewer.Id, [Paper]);
        IReadOnlyList<CollectionDataRecordDto> rows = await reader.ReadAsync(2, Paper);

        Assert.Equal(["压力", "量"], rows.Select(row => row.MetricName));
        Assert.All(rows, row =>
        {
            Assert.True(row.IsStale);
            Assert.Equal("在线", row.CommunicationStatus);
            Assert.Equal(Now.AddHours(1), row.LastSuccessfulCommunicationAt);
        });
        Assert.Equal(Now.AddSeconds(2), rows[1].CollectedAt);
        Assert.Equal(Now.AddMinutes(1), rows[1].InsertedAt);
        Assert.Equal([Now.AddSeconds(3), Now.AddSeconds(2), Now.AddSeconds(1)],
            (await reader.ReadAsync(20, Paper, recent: true)).Select(row => row.CollectedAt));
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => reader.ReadAsync(20, Printing, recent: true));
    }

    [Fact]
    public async Task PointSharesGrantSeveralDomainsWithoutDuplicatingRecordsAndCanBeRevoked()
    {
        using SqliteTestDatabase database = new();
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        Fixture fixture = await SeedAsync(db);
        BusinessDomain printing = await db.BusinessDomains.SingleAsync(domain => domain.Code == Printing);
        BusinessDomain energy = await db.BusinessDomains.SingleAsync(domain => domain.Code == Energy);
        db.DepartmentDomainGrants.Add(new DepartmentDomainGrant
        {
            DepartmentId = fixture.Viewer.DepartmentId!.Value, DomainId = printing.Id
        });
        await db.SaveChangesAsync();
        CollectionDataAccessService reader = CreateReader(db, fixture.Viewer.Id, [Paper, Printing, Energy]);
        DataAcquisitionPlatformService points = new(db, new PostgreSqlCollectionPointRepository(db),
            new PostgreSqlManagedDataDefinitionRepository(db), new PostgreSqlCollectionDataRecordRepository(db), null!);
        CollectionPointUpsertRequest update = new(null, "LEGACY", "旧点位", "HTTP", "source", true, "Server");

        await Assert.ThrowsAsync<InvalidCollectionPointDomainException>(() =>
            points.UpsertCollectionPointAsync(update with { SharedDomainIds = [energy.Id] }));
        CollectionPointDto point = await points.UpsertCollectionPointAsync(
            update with { SharedDomainIds = [fixture.Paper.Id, printing.Id, printing.Id] });
        Assert.Null(point.OwnerDomainId);
        Assert.Equal(2, point.SharedDomainIds!.Count);
        Assert.Equal(2, (await points.UpsertCollectionPointAsync(update)).SharedDomainIds!.Count);

        Assert.Contains(await reader.ReadAsync(10, Paper), record => record.CollectionPointId == point.Id);
        Assert.Contains(await reader.ReadAsync(10, Printing), record => record.CollectionPointId == point.Id);
        Assert.Single(await reader.ReadAsync(10, null), record => record.CollectionPointId == point.Id);
        CollectionHistoryQuery history = new(point.Id, Now, Now.AddMinutes(1), DomainCode: Printing);
        Assert.Single((await reader.ReadHistoryAsync(history)).Records);

        energy.IsEnabled = true;
        await db.SaveChangesAsync();
        Assert.DoesNotContain(await reader.ReadAsync(10, Energy), record => record.CollectionPointId == point.Id);
        await Assert.ThrowsAsync<ForbiddenAccessException>(() =>
            reader.ReadHistoryAsync(history with { DomainCode = Energy }));

        printing.IsEnabled = false;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => reader.ReadHistoryAsync(history));
        Assert.Contains(await reader.ReadAsync(10, Paper), record => record.CollectionPointId == point.Id);

        printing.IsEnabled = true;
        await db.SaveChangesAsync();
        await points.UpsertCollectionPointAsync(update with { SharedDomainIds = [] });
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => reader.ReadHistoryAsync(history));
        Assert.DoesNotContain(await reader.ReadAsync(10, Paper), record => record.CollectionPointId == point.Id);
        Assert.Equal(4, await db.CollectionDataRecords.CountAsync());
    }

    [Fact]
    public async Task HistoryOrdersAndPagesWithinDateRangeAndChecksOwnership()
    {
        using SqliteTestDatabase database = new();
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        Fixture fixture = await SeedAsync(db);
        CollectionPoint paper = await db.CollectionPoints.SingleAsync(point => point.Code == "PAPER");
        CollectionPoint printing = await db.CollectionPoints.SingleAsync(point => point.Code == "PRINT");
        db.CollectionDataRecords.AddRange(Enumerable.Range(2, 52).Select(second => new CollectionDataRecord
        {
            Id = Guid.NewGuid(),
            CollectionPointId = paper.Id,
            MetricName = "量",
            Unit = "t",
            CollectedAt = Now.AddSeconds(second)
        }));
        await db.SaveChangesAsync();

        CollectionDataAccessService reader = CreateReader(db, fixture.Viewer.Id, [Paper]);
        CollectionHistoryQuery query = new(paper.Id, Now.AddSeconds(2).ToOffset(TimeSpan.FromHours(8)),
            Now.AddSeconds(53), DomainCode: Paper);
        CollectionHistoryPage first = await reader.ReadHistoryAsync(query);
        CollectionHistoryPage second = await reader.ReadHistoryAsync(query with { Page = 2 });

        Assert.Equal(51, first.TotalCount);
        Assert.Equal(CollectionHistoryQuery.PageSize, first.Records.Count);
        Assert.Equal(Now.AddSeconds(52), first.Records[0].CollectedAt);
        Assert.Equal(Now.AddSeconds(2), Assert.Single(second.Records).CollectedAt);
        await Assert.ThrowsAsync<ForbiddenAccessException>(() =>
            reader.ReadHistoryAsync(query with { PointId = printing.Id }));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reader.ReadHistoryAsync(query with { To = Now.AddDays(32) }));

        await db.DepartmentDomainGrants.Where(grant => grant.DomainId == fixture.Paper.Id).ExecuteDeleteAsync();
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => reader.ReadHistoryAsync(query with { Page = 2 }));
    }

    [Fact]
    public async Task RemovingGrantTakesEffectWithoutChangingCallerClaims()
    {
        using SqliteTestDatabase database = new();
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        Fixture fixture = await SeedAsync(db);
        CollectionDataAccessService reader = CreateReader(db, fixture.Viewer.Id, [Paper]);
        Assert.Single(await reader.ReadAsync(10, null));

        await db.DepartmentDomainGrants.Where(grant => grant.DomainId == fixture.Paper.Id).ExecuteDeleteAsync();

        Assert.Empty(await reader.ReadAsync(10, null));
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => reader.ReadAsync(10, Paper));
    }

    [Fact]
    public async Task BoardCanReadOnlyActivePaperDomainAndAnonymousIsDenied()
    {
        using SqliteTestDatabase database = new();
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        Fixture fixture = await SeedAsync(db);
        CollectionDataAccessService board = CreateReader(db, Guid.Empty, [Paper, Printing], true);
        Assert.Equal("PAPER", Assert.Single(await board.ReadAsync(10, null)).CollectionPointCode);

        fixture.Paper.IsEnabled = false;
        await db.SaveChangesAsync();

        Assert.Empty(await board.ReadAsync(10, null));
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => board.ReadAsync(10, Paper));
        CollectionDataAccessService anonymous = new(db, new FixedUser(null));
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => anonymous.ReadAsync(10, null));
    }

    [Fact]
    public async Task SuperAdminCanReadUnassignedButOldSuperAdminClaimDoesNotGrantAccess()
    {
        using SqliteTestDatabase database = new();
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        Fixture fixture = await SeedAsync(db);
        Role role = new() { Id = Guid.NewGuid(), Code = AuthorizationCatalog.SuperAdminRole, Name = "超管" };
        db.Add(new UserRole { User = fixture.Viewer, Role = role });
        await db.SaveChangesAsync();
        CollectionDataAccessService reader = CreateReader(db, fixture.Viewer.Id, [], isAdmin: true);

        Assert.Contains(await reader.ReadAsync(10, null),
            record => record.CollectionPointCode == "LEGACY" && record.OwnerDomainName is null);
        Assert.Equal("PRINT", Assert.Single(await reader.ReadAsync(10, Printing)).CollectionPointCode);

        role.IsEnabled = false;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => reader.ReadAsync(10, null));
    }

    [Fact]
    public async Task AssigningAndClearingPointOwnershipChangesHistoricalVisibility()
    {
        using SqliteTestDatabase database = new();
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        Fixture fixture = await SeedAsync(db);
        CollectionDataAccessService reader = CreateReader(db, fixture.Viewer.Id, [Paper]);
        DataAcquisitionPlatformService points = new(db, new PostgreSqlCollectionPointRepository(db),
            new PostgreSqlManagedDataDefinitionRepository(db), new PostgreSqlCollectionDataRecordRepository(db), null!);
        CollectionPointUpsertRequest update = new(null, "LEGACY", "旧点位", "HTTP", "source", true, "Server");

        await Assert.ThrowsAsync<InvalidCollectionPointDomainException>(() =>
            points.UpsertCollectionPointAsync(update with { OwnerDomainId = fixture.DisabledDomainId }));
        CollectionPointDto point =
            await points.UpsertCollectionPointAsync(update with { OwnerDomainId = fixture.Paper.Id });
        Assert.Equal(fixture.Paper.Id, point.OwnerDomainId);
        Assert.Equal(fixture.Paper.Id, (await points.UpsertCollectionPointAsync(update)).OwnerDomainId);
        Assert.Contains(await reader.ReadAsync(10, Paper), record => record.CollectionPointCode == "LEGACY");

        await points.UpsertCollectionPointAsync(update with { OwnerDomainId = Guid.Empty });
        Assert.DoesNotContain(await reader.ReadAsync(10, Paper), record => record.CollectionPointCode == "LEGACY");
        Assert.Equal(4, await db.CollectionDataRecords.CountAsync());
    }

    [Fact]
    public async Task ExportHistoryCsvAsync_按点位导出转义后的CSV()
    {
        using SqliteTestDatabase database = new();
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        Fixture fixture = await SeedAsync(db);
        CollectionDataAccessService reader = CreateReader(db, fixture.Viewer.Id, [Paper, Energy]);

        // 引号+逗号字段验证 RFC 4180 转义。
        CollectionPoint paper = await db.CollectionPoints.SingleAsync(point => point.Code == "PAPER");
        paper.Name = "一号,点位\"A\"";
        await db.SaveChangesAsync();

        CollectionHistoryQuery query = new(
            paper.Id,
            Now.AddSeconds(-10),
            Now.AddSeconds(10),
            1,
            null);

        string csv = await reader.ExportHistoryCsvAsync(query);

        Assert.StartsWith("点位编码,点位名称,指标,数值,单位,采集时间,入库时间\n", csv);
        Assert.Contains("\"一号,点位\"\"A\"\"\"", csv);
        Assert.Contains("PAPER", csv);
        Assert.Contains("量", csv);
        // 只导出该点位的行：其余种子点位不出现。
        Assert.DoesNotContain("PRINT", csv);
    }

    [Fact]
    public async Task ExportHistoryCsvAsync_越权点位与非法窗口被拒绝()
    {
        using SqliteTestDatabase database = new();
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        Fixture fixture = await SeedAsync(db);
        CollectionDataAccessService reader = CreateReader(db, fixture.Viewer.Id, [Paper, Energy]);
        CollectionPoint paper = await db.CollectionPoints.SingleAsync(point => point.Code == "PAPER");
        CollectionPoint printing = await db.CollectionPoints.SingleAsync(point => point.Code == "PRINT");

        // 非法时间窗（超过 31 天）：校验失败。
        await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ExportHistoryCsvAsync(
            new CollectionHistoryQuery(paper.Id, Now.AddDays(-60), Now, 1, null)));

        // 外域点位：与查询同一口径，直接拒绝。
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => reader.ExportHistoryCsvAsync(
            new CollectionHistoryQuery(printing.Id, Now.AddSeconds(-10), Now.AddSeconds(10), 1, null)));
    }

    private static CollectionDataAccessService CreateReader(
        DataAcquisitionPlatformDbContext db, Guid id, string[] domains, bool isBoard = false, bool isAdmin = false)
    {
        AuthUserDto account = new(id, "view", "查看者", null, [], domains, 1, [], false, isAdmin, isBoard);
        return new CollectionDataAccessService(db,
            new FixedUser(CurrentUser.FromPrincipal(PlatformClaimsFactory.CreatePrincipal(account, Now), null, null)),
            new FixedClock());
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return Now.AddHours(1);
        }
    }

    private static async Task<Fixture> SeedAsync(DataAcquisitionPlatformDbContext db)
    {
        BusinessDomain paper = new() { Id = Guid.NewGuid(), Code = Paper, Name = "钞纸" };
        BusinessDomain printing = new() { Id = Guid.NewGuid(), Code = Printing, Name = "印钞" };
        BusinessDomain energy = new() { Id = Guid.NewGuid(), Code = Energy, Name = "能源", IsEnabled = false };
        Department department = new() { Id = Guid.NewGuid(), Code = "WORKSHOP", Name = "车间" };
        AppUser viewer = new() { Id = Guid.NewGuid(), UserName = "view", DisplayName = "查看者", Department = department };
        db.AddRange(paper, printing, energy, viewer);
        db.DepartmentDomainGrants.AddRange(
            new DepartmentDomainGrant { Department = department, Domain = paper },
            new DepartmentDomainGrant { Department = department, Domain = energy });
        AddRecord(db, "PAPER", paper, 1);
        AddRecord(db, "PRINT", printing, 2);
        AddRecord(db, "ENERGY", energy, 3);
        AddRecord(db, "LEGACY", null, 4);
        await db.SaveChangesAsync();
        return new Fixture(paper, viewer, energy.Id);
    }

    private static void AddRecord(DataAcquisitionPlatformDbContext db, string code, BusinessDomain? owner, int second)
    {
        CollectionPoint point = new()
        {
            Id = Guid.NewGuid(),
            Code = code,
            Name = code,
            Protocol = "HTTP",
            Endpoint = "source",
            OwnerDomain = owner
        };
        db.CollectionDataRecords.Add(new CollectionDataRecord
        {
            Id = Guid.NewGuid(),
            CollectionPoint = point,
            MetricName = "量",
            Unit = "t",
            CollectedAt = Now.AddSeconds(second)
        });
    }

    private sealed record Fixture(BusinessDomain Paper, AppUser Viewer, Guid DisabledDomainId);

    private sealed class FixedUser(CurrentUser? user) : ICurrentUserContext
    {
        public Task<CurrentUser?> GetUserAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(user);
        }
    }
}
