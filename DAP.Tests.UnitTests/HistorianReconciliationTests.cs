using DAP.Core.Domain.Entities;
using DAP.Core.Domain.Services;
using DAP.Core.Shared.Catalog;
using DAP.Core.Shared.Contracts;
using DAP.Infrastructure.DataAccess.Persistence;
using DAP.Presentation.BlazorWeb.Security;
using DAP.Presentation.BlazorWeb.Security.Auditing;
using DAP.Presentation.BlazorWeb.Services;
using DAP.Tests.UnitTests.TestDoubles;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace DAP.Tests.UnitTests;

public sealed class HistorianReconciliationTests
{
    private static readonly DateTimeOffset From = new(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Compare_ReportsMissingExtraMismatchAndAmbiguousSourceTime()
    {
        (DateTimeOffset, decimal)[] source =
        [
            (From, 1), (From.AddSeconds(1), 2), (From.AddSeconds(2), 3),
            (From.AddSeconds(3), 4), (From.AddSeconds(3), 5)
        ];
        (DateTimeOffset, decimal)[] stored =
        [
            (From, 1), (From.AddSeconds(1), 9), (From.AddSeconds(3), 4), (From.AddSeconds(4), 7)
        ];
        CollectionReconciliationResult result = HistorianReconciliationService.Compare(Guid.NewGuid(), From,
            From.AddMinutes(1), source, stored);
        Assert.Equal(5, result.SourceCount);
        Assert.Equal(4, result.StoredCount);
        Assert.Equal(["ValueMismatch", "MissingStored", "DuplicateSourceTime", "ExtraStored"],
            result.Differences.Select(item => item.Kind));
        Assert.Null(result.Differences[2].SourceValue);
        Assert.Equal(2, result.Differences[2].SourceCount);
    }

    [Fact]
    public async Task CompareAsync_IsReadOnlyAndExcludesUpperBoundary()
    {
        using SqliteTestDatabase database = new();
        await using DataAcquisitionPlatformDbContext db = database.CreateContext();
        (Guid nodeId, Guid userId) = await SeedAsync(db);
        HistorianStub source = new(index => index == 0
            ? """[{"tagName":"tag","value":1,"timestamp":"2026-12-09T00:00:00Z"},{"tagName":"tag","value":3,"timestamp":"2026-12-09T00:01:00Z"}]"""
            : "[]");
        HistorianReconciliationService service = CreateService(db, userId, true, source);

        CollectionReconciliationResult result = await service.CompareAsync(
            new CollectionReconciliationQuery(nodeId, From, From.AddMinutes(1)));

        Assert.Equal(1, result.SourceCount);
        Assert.Equal(1, result.StoredCount);
        Assert.Empty(result.Differences);
        Assert.Equal(2, source.Calls);
        Assert.Equal(From.AddMinutes(-10), (await db.ManagedDataDefinitions.SingleAsync()).HistorianReadThrough);
        Assert.Single(await db.CollectionDataRecords.ToListAsync());
    }

    [Fact]
    public async Task CompareAsync_DeniesNonAdminBeforeCallingSource()
    {
        using SqliteTestDatabase database = new();
        await using DataAcquisitionPlatformDbContext db = database.CreateContext();
        (Guid nodeId, Guid userId) = await SeedAsync(db);
        HistorianStub source = new(_ => "[]");
        HistorianReconciliationService service = CreateService(db, userId, false, source);
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => service.CompareAsync(
            new CollectionReconciliationQuery(nodeId, From, From.AddMinutes(1))));
        Assert.Equal(0, source.Calls);
    }

    [Fact]
    public async Task CompareAsync_RejectsAmbiguousPageInsteadOfClaimingSuccess()
    {
        using SqliteTestDatabase database = new();
        await using DataAcquisitionPlatformDbContext db = database.CreateContext();
        (Guid nodeId, Guid userId) = await SeedAsync(db);
        HistorianStub source = new(_ => """{"message":"not a sample page"}""");
        HistorianReconciliationService service = CreateService(db, userId, true, source);
        await Assert.ThrowsAsync<CollectionDataRejectedException>(() => service.CompareAsync(
            new CollectionReconciliationQuery(nodeId, From, From.AddMinutes(1))));
    }

    [Fact]
    public async Task CompareAsync_PageLimitFailsAndDoesNotAdvanceProgress()
    {
        using SqliteTestDatabase database = new();
        await using DataAcquisitionPlatformDbContext db = database.CreateContext();
        (Guid nodeId, Guid userId) = await SeedAsync(db);
        HistorianStub source = new(_ =>
            """[{"tagName":"tag","value":1,"timestamp":"2026-12-09T00:00:00Z"}]""");
        HistorianReconciliationService service = CreateService(db, userId, true, source);
        CollectionDataRejectedException error = await Assert.ThrowsAsync<CollectionDataRejectedException>(() =>
            service.CompareAsync(new CollectionReconciliationQuery(nodeId, From, From.AddMinutes(1))));
        Assert.Contains("分页上限", error.UserMessage);
        Assert.Equal(32, source.Calls);
        Assert.Equal(From.AddMinutes(-10), (await db.ManagedDataDefinitions.SingleAsync()).HistorianReadThrough);
    }

    [Fact]
    public async Task CompareAsync_RejectsInvalidDomainBeforeCallingSource()
    {
        using SqliteTestDatabase database = new();
        await using DataAcquisitionPlatformDbContext db = database.CreateContext();
        (Guid nodeId, Guid userId) = await SeedAsync(db);
        HistorianStub source = new(_ => "[]");
        HistorianReconciliationService service = CreateService(db, userId, true, source);
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => service.CompareAsync(
            new CollectionReconciliationQuery(nodeId, From, From.AddMinutes(1), "UNKNOWN")));
        Assert.Equal(0, source.Calls);
    }

    private static HistorianReconciliationService CreateService(DataAcquisitionPlatformDbContext db, Guid userId,
        bool isAdmin, HistorianStub source)
    {
        AuthUserDto user = new(userId, "admin", "管理员", null, [], [], 99, [], false, isAdmin, false);
        CurrentUser current = CurrentUser.FromPrincipal(PlatformClaimsFactory.CreatePrincipal(user, From), null, null)
                              ?? throw new InvalidOperationException("测试用户未创建。");
        CollectionDataAccessService access = new(db, new FixedUser(current));
        AcquisitionServerConnectionResolver resolver = new(db,
            new PlatformSecretProtector(new EphemeralDataProtectionProvider()));
        return new HistorianReconciliationService(db, access, resolver, source);
    }

    private static async Task<(Guid NodeId, Guid UserId)> SeedAsync(DataAcquisitionPlatformDbContext db)
    {
        AppUser user = new() { Id = Guid.NewGuid(), UserName = "admin", DisplayName = "管理员" };
        Role role = new() { Id = Guid.NewGuid(), Code = AuthorizationCatalog.SuperAdminRole, Name = "超管" };
        db.UserRoles.Add(new UserRole { User = user, Role = role });
        ServerConnection server = new()
        {
            Id = Guid.NewGuid(), Code = "S", DisplayName = "S", Address = "https://example.test",
            AcquisitionType = AcquisitionServerCatalog.Historian, IsEnabled = true, UpdatedAt = From
        };
        CollectionPoint point = new()
        {
            Id = Guid.NewGuid(), Code = "P", Name = "流量", Protocol = AcquisitionServerCatalog.Historian,
            Endpoint = server.Address, IsEnabled = true, UpdatedAt = From
        };
        ManagedDataDefinition node = new()
        {
            Id = Guid.NewGuid(), Code = "P", Name = "流量", AcquisitionType = AcquisitionServerCatalog.Historian,
            ConnectionAddress = server.Address, Identifier = "tag", Department = "钞纸", ProcessCode = "P",
            DataCategory = "流量", Unit = "t/h", CollectionPoint = point, ServerConnection = server,
            IsEnabled = true, UpdatedAt = From, HistorianReadThrough = From.AddMinutes(-10)
        };
        db.ManagedDataDefinitions.Add(node);
        db.CollectionDataRecords.Add(new CollectionDataRecord
        {
            Id = Guid.NewGuid(), CollectionPoint = point, MetricName = "流量", Value = 1, Unit = "t/h",
            CollectedAt = From
        });
        await db.SaveChangesAsync();
        return (node.Id, user.Id);
    }

    private sealed class FixedUser(CurrentUser user) : ICurrentUserContext
    {
        public Task<CurrentUser?> GetUserAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<CurrentUser?>(user);
    }

    private sealed class HistorianStub(Func<int, string> page) : IHistoryApiProxyService
    {
        public int Calls { get; private set; }

        public Task<HistoryApiQueryResponse> GetRawDataAsync(HistoryRawDataQueryRequest request,
            HistoryApiConnectionOptions connectionOptions, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new HistoryApiQueryResponse(true, "Raw", "https://example.test", 200,
                page(request.StartIndex), DateTimeOffset.UtcNow));
        }

        public Task<HistoryApiQueryResponse> GetCurrentValueAsync(HistoryCurrentValueQueryRequest request,
            HistoryApiConnectionOptions connectionOptions, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
