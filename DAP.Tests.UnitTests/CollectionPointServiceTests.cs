using DAP.Core.Domain.Entities;
using DAP.Core.Domain.Services;
using DAP.Core.Shared.Contracts;
using DAP.Infrastructure.DataAccess.Persistence;
using DAP.Infrastructure.DataAccess.Repositories;
using DAP.Infrastructure.DataAccess.Services;
using DAP.Tests.UnitTests.TestDoubles;
using Microsoft.EntityFrameworkCore;

namespace DAP.Tests.UnitTests;

/// <summary>
/// 验证采集点相关核心行为。
/// </summary>
public class CollectionPointServiceTests
{
    [Fact]
    public async Task DeleteCollectionPointAsync_RejectsHistoryAndActiveNodeButDeletesUnusedPoint()
    {
        using SqliteTestDatabase database = new();
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        DataAcquisitionPlatformService service = CreateService(db);

        CollectionPointDto historical = await service.UpsertCollectionPointAsync(NewPoint("HISTORY"));
        CollectionPointDto unused = await service.UpsertCollectionPointAsync(NewPoint("UNUSED"));
        ManagedDataDefinitionDto node = await service.UpsertManagedDataDefinitionAsync(NewNode("BOUND"));
        CollectionPoint bound = await db.CollectionPoints.SingleAsync(point => point.Code == node.Code);
        await service.IngestCollectionDataAsync(new IngestCollectionDataRequest(
            historical.Code, "流量", 1m, "t/h", DateTimeOffset.UtcNow));

        await Assert.ThrowsAsync<CollectionPointConflictException>(() =>
            service.DeleteCollectionPointAsync(historical.Id));
        await Assert.ThrowsAsync<CollectionPointConflictException>(() => service.DeleteCollectionPointAsync(bound.Id));
        Assert.True(await service.DeleteCollectionPointAsync(unused.Id));

        Assert.Equal(2, await db.CollectionPoints.CountAsync());
        Assert.Equal(historical.Id, (await db.CollectionDataRecords.SingleAsync()).CollectionPointId);
    }

    [Fact]
    public async Task EditingNodePreservesPointSettingsAndCannotBeUnlinkedByEditingPointCode()
    {
        using SqliteTestDatabase database = new();
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        DataAcquisitionPlatformService service = CreateService(db);
        BusinessDomain domain = new() { Id = Guid.NewGuid(), Code = "energy", Name = "能源" };
        db.BusinessDomains.Add(domain);
        await db.SaveChangesAsync();

        CollectionPointUpsertRequest point = NewPoint("BOUND") with
        {
            IsEnabled = false, SharedDomainIds = [domain.Id]
        };
        CollectionPointDto saved = await service.UpsertCollectionPointAsync(point);
        ManagedDataDefinitionDto node = await service.UpsertManagedDataDefinitionAsync(NewNode(saved.Code));
        Assert.Equal(saved.Id, node.CollectionPointId);
        await Assert.ThrowsAsync<CollectionPointConflictException>(() =>
            service.UpsertCollectionPointAsync(point with { Id = saved.Id, Code = "OTHER" }));
        await Assert.ThrowsAsync<CollectionPointConflictException>(() =>
            service.UpsertCollectionPointAsync(point with { Id = saved.Id, Name = "不一致名称" }));
        (await db.ServerConnections.SingleAsync()).Address = "http://newhost/historian-rest-api";
        await db.SaveChangesAsync();
        await service.UpsertManagedDataDefinitionAsync(NewNode("RENAMED") with
        {
            Id = node.Id, Name = "新节点名称", ConnectionAddress = "http://newhost/historian-rest-api",
            IsEnabled = false
        });

        CollectionPoint stored = await db.CollectionPoints.Include(item => item.DomainShares).SingleAsync();
        Assert.Equal(saved.Id, stored.Id);
        Assert.Equal("RENAMED", stored.Code);
        Assert.False(stored.IsEnabled);
        Assert.Equal("新节点名称", stored.Name);
        Assert.Equal("http://newhost/historian-rest-api", stored.Endpoint);
        Assert.Equal(domain.Id, Assert.Single(stored.DomainShares).DomainId);

        await service.UpsertCollectionPointAsync(new CollectionPointUpsertRequest(
            stored.Id, stored.Code, stored.Name, stored.Protocol, stored.Endpoint, true, stored.Source,
            stored.OwnerDomainId, [domain.Id]));
        Assert.True(stored.IsEnabled);
        Assert.False((await db.ManagedDataDefinitions.SingleAsync()).IsEnabled);
    }

    private static CollectionPointUpsertRequest NewPoint(string code)
    {
        return new CollectionPointUpsertRequest(null, code, "测试点位", "Historian API",
            "http://localhost/historian-rest-api", true, "Server");
    }

    private static ManagedDataDefinitionUpsertRequest NewNode(string code)
    {
        return new ManagedDataDefinitionUpsertRequest(null, code, "节点显示名", "Historian API",
            "http://localhost/historian-rest-api", "tag1",
            "工段", "A1", "蒸汽", "t/h", string.Empty, """{"tagName":"tag1"}""", "{}", 60, true);
    }

    private static DataAcquisitionPlatformService CreateService(DataAcquisitionPlatformDbContext db)
    {
        return new DataAcquisitionPlatformService(db, new PostgreSqlCollectionPointRepository(db),
            new PostgreSqlManagedDataDefinitionRepository(db),
            new PostgreSqlCollectionDataRecordRepository(db), null!);
    }
}
