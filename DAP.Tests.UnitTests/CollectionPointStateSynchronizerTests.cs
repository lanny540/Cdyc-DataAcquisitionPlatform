using DAP.Core.Domain.Entities;
using DAP.Infrastructure.DataAccess.Persistence;
using DAP.Presentation.BlazorWeb.Services;
using DAP.Tests.UnitTests.TestDoubles;
using Microsoft.EntityFrameworkCore;

namespace DAP.Tests.UnitTests;

/// <summary>
/// 验证运行状态写入不会覆盖点位配置。
/// </summary>
public class CollectionPointStateSynchronizerTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 19, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task 采集失败不自动创建点位()
    {
        using SqliteTestDatabase database = new();
        using DataAcquisitionPlatformDbContext db = database.CreateContext();

        Assert.Equal(0, await new CollectionPointStateSynchronizer(db).RecordFailureAsync(Guid.NewGuid(), "超时", Now));
        Assert.False(await db.CollectionPoints.AnyAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task 采集失败只更新启用点位的运行状态(bool isEnabled)
    {
        using SqliteTestDatabase database = new();
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        CollectionPoint point = new()
        {
            Id = Guid.NewGuid(),
            Code = "CP-01",
            Name = "配置名称",
            Protocol = "OPC UA",
            Endpoint = "opc.tcp://server",
            IsEnabled = isEnabled,
            CommunicationStatus = isEnabled ? "在线" : "停用",
            Source = "Local",
            UpdatedAt = Now.AddHours(-1)
        };
        ManagedDataDefinition definition = new()
        {
            Id = Guid.NewGuid(),
            Code = "OLD-CP",
            Name = "采集节点",
            AcquisitionType = "OPC UA",
            ConnectionAddress = "opc.tcp://server",
            Identifier = "tag1",
            Department = "车间",
            ProcessCode = "P1",
            DataCategory = "仪表",
            IsEnabled = true,
            CollectionPoint = point
        };
        db.ManagedDataDefinitions.Add(definition);
        await db.SaveChangesAsync();

        int changed = await new CollectionPointStateSynchronizer(db).RecordFailureAsync(definition.Id, "超时", Now);

        CollectionPoint persisted = await db.CollectionPoints.AsNoTracking().SingleAsync();
        Assert.Equal(isEnabled ? 1 : 0, changed);
        Assert.Equal("配置名称", persisted.Name);
        Assert.Equal("Local", persisted.Source);
        Assert.Equal(isEnabled, persisted.IsEnabled);
        Assert.Equal(isEnabled ? "离线" : "停用", persisted.CommunicationStatus);
        Assert.Equal(isEnabled ? "超时" : null, persisted.LastError);
        Assert.Equal(isEnabled ? Now : Now.AddHours(-1), persisted.UpdatedAt);
    }
}
