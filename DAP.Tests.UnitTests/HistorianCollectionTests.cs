using DAP.Core.Domain.Entities;
using DAP.Core.Domain.Services;
using DAP.Core.Shared.Catalog;
using DAP.Core.Shared.Contracts;
using DAP.Infrastructure.DataAccess.Persistence;
using DAP.Infrastructure.DataAccess.Repositories;
using DAP.Infrastructure.DataAccess.Services;
using DAP.Presentation.BlazorWeb.Security;
using DAP.Presentation.BlazorWeb.Services;
using DAP.Tests.UnitTests.TestDoubles;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace DAP.Tests.UnitTests;

public sealed class HistorianCollectionTests
{
    private const string PointCode = "HIS-01";
    private const string SampleJson = """[{"tagName":"Tag01","value":12.5,"timestamp":"2026-12-09T08:00:00+08:00"}]""";
    private static readonly DateTimeOffset SourceTime = new(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Collect_ReusesStoredSampleAcrossScopesAndPreservesSourceTime()
    {
        using SqliteTestDatabase database = new();
        Guid id = await SeedAsync(database);
        DateTimeOffset beforeCollect = DateTimeOffset.UtcNow;
        ManagedDataExecutionResultDto first = await RunAsync(database, id, new HistorianStub(SampleJson));
        using (DataAcquisitionPlatformDbContext rename = database.CreateContext())
        {
            await rename.CollectionPoints.ExecuteUpdateAsync(setters =>
                setters.SetProperty(point => point.Code, "RENAMED"));
        }

        ManagedDataExecutionResultDto repeat = await RunAsync(database, id,
            new HistorianStub(SampleJson.Replace("12.5", "13.5", StringComparison.Ordinal)));

        Assert.True(first.Success, first.ErrorMessage);
        Assert.True(repeat.Success, repeat.ErrorMessage);
        Assert.NotNull(first.SavedRecord);
        Assert.NotNull(repeat.SavedRecord);
        Assert.Equal(first.SavedRecord.Id, repeat.SavedRecord.Id);
        Assert.Equal("RENAMED", repeat.SavedRecord.CollectionPointCode);
        Assert.Equal(12.5m, repeat.SavedRecord.Value);
        Assert.Equal(SourceTime, repeat.SavedRecord.CollectedAt);

        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        Assert.Single(await db.CollectionDataRecords.ToListAsync());
        CollectionPoint point = await db.CollectionPoints.SingleAsync();
        Assert.Equal("在线", point.CommunicationStatus);
        Assert.InRange(point.UpdatedAt, beforeCollect, DateTimeOffset.UtcNow);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Collect_DoesNotFallBackToAnotherHistorian(bool hasDisabledBinding)
    {
        using SqliteTestDatabase database = new();
        Guid id = await SeedAsync(database, hasDisabledBinding, false);
        HistorianStub historian = new(SampleJson);

        ManagedDataExecutionResultDto result = await RunAsync(database, id, historian);

        Assert.False(result.Success);
        Assert.Contains("未绑定可用", result.ErrorMessage);
        Assert.Equal(0, historian.Reads);
    }

    [Fact]
    public async Task Collect_DoesNotInferPointFromCodeWhenBindingIsMissing()
    {
        using SqliteTestDatabase database = new();
        Guid id = await SeedAsync(database);
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        await db.ManagedDataDefinitions.ExecuteUpdateAsync(setters =>
            setters.SetProperty(definition => definition.CollectionPointId, (Guid?)null));
        HistorianStub historian = new(SampleJson);

        ManagedDataExecutionResultDto result = await RunAsync(database, id, historian);

        Assert.False(result.Success);
        Assert.Contains("尚未绑定点位", result.ErrorMessage);
        Assert.Equal(0, historian.Reads);
        Assert.False(await db.CollectionDataRecords.AnyAsync());
    }

    [Fact]
    public async Task Raw_ResumesSameWindowAfterFailureAndDeduplicatesBoundary()
    {
        using SqliteTestDatabase database = new();
        Guid id = await SeedAsync(database);
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        await db.ManagedDataDefinitions.ExecuteUpdateAsync(setters =>
            setters.SetProperty(node => node.ConfigurationJson, """{"queryMode":"Raw"}"""));

        FixedTimeProvider clock = new(SourceTime.AddMinutes(30).AddSeconds(5));
        HistorianStub historian = new(SampleJson);
        historian.RawPage = request => request.StartIndex == 0
            ? SampleJson
            : null;
        ManagedDataExecutionResultDto failed = await RunAsync(database, id, historian, clock: clock);
        Assert.False(failed.Success);
        DateTimeOffset originalStart = historian.RawRequests[0].StartTime;
        Assert.Equal(originalStart,
            await db.ManagedDataDefinitions.Select(node => node.HistorianReadThrough).SingleAsync());
        Assert.Single(await db.CollectionDataRecords.ToListAsync());

        clock.Now = clock.Now.AddHours(2);
        historian.RawRequests.Clear();
        historian.RawPage = request => request.StartTime == originalStart
            ? request.StartIndex switch
            {
                0 => SampleJson,
                1 => """[{"tagName":"Tag01","value":13,"timestamp":"2026-12-09T00:30:00Z"}]""",
                _ => "[]"
            }
            : request.StartIndex == 0
                ? """[{"tagName":"Tag01","value":99,"timestamp":"2026-12-09T00:30:00Z"},{"tagName":"Tag01","value":15,"timestamp":"2026-12-09T01:00:00Z"}]"""
                : "[]";

        ManagedDataExecutionResultDto recovered = await RunAsync(database, id, historian, clock: clock);
        Assert.True(recovered.Success, recovered.ErrorMessage);
        Assert.Equal([0, 1, 2], historian.RawRequests.Select(request => request.StartIndex));
        Assert.All(historian.RawRequests, request => Assert.Equal(originalStart, request.StartTime));
        Assert.Equal(originalStart.AddHours(1),
            await db.ManagedDataDefinitions.Select(node => node.HistorianReadThrough).SingleAsync());

        ManagedDataExecutionResultDto next = await RunAsync(database, id, historian, clock: clock);
        Assert.True(next.Success, next.ErrorMessage);
        Assert.Equal(15m, next.SavedRecord!.Value);
        Assert.Equal([12.5m, 13m, 15m], await db.CollectionDataRecords.OrderBy(record => record.CollectedAt)
            .Select(record => record.Value).ToListAsync());
    }

    [Fact]
    public async Task Raw_PageLimitKeepsProgressAndCommittedPagesCanReplay()
    {
        using SqliteTestDatabase database = new();
        Guid id = await SeedAsync(database);
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        await db.ManagedDataDefinitions.ExecuteUpdateAsync(setters =>
            setters.SetProperty(node => node.ConfigurationJson, """{"queryMode":"Raw"}"""));
        FixedTimeProvider clock = new(SourceTime.AddMinutes(30).AddSeconds(5));
        HistorianStub historian = new(SampleJson)
        {
            RawPage = request =>
                $$"""[{"tagName":"Tag01","value":1,"timestamp":"{{SourceTime.AddSeconds(request.StartIndex):O}}"}]"""
        };

        ManagedDataExecutionResultDto failed = await RunAsync(database, id, historian, clock: clock);
        Assert.False(failed.Success);
        Assert.Contains("分页上限", failed.ErrorMessage);
        Assert.Equal(32, historian.RawRequests.Count);
        Assert.Equal(historian.RawRequests[0].StartTime,
            await db.ManagedDataDefinitions.Select(node => node.HistorianReadThrough).SingleAsync());
        Assert.Equal(32, await db.CollectionDataRecords.CountAsync());

        historian.RawPage = request => request.StartIndex < 32
            ? $$"""[{"tagName":"Tag01","value":99,"timestamp":"{{SourceTime.AddSeconds(request.StartIndex):O}}"}]"""
            : "[]";
        ManagedDataExecutionResultDto stillTooLarge = await RunAsync(database, id, historian, clock: clock);
        Assert.False(stillTooLarge.Success);
        Assert.Equal(32, await db.CollectionDataRecords.CountAsync());
        Assert.All(await db.CollectionDataRecords.ToListAsync(), item => Assert.Equal(1m, item.Value));
    }

    [Fact]
    public async Task Raw_ConfigurationChangePreventsWriteAndProgress()
    {
        using SqliteTestDatabase database = new();
        Guid id = await SeedAsync(database);
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        await db.ManagedDataDefinitions.ExecuteUpdateAsync(setters =>
            setters.SetProperty(node => node.ConfigurationJson, """{"queryMode":"Raw"}"""));
        FixedTimeProvider clock = new(SourceTime.AddMinutes(30).AddSeconds(5));
        HistorianStub historian = new(SampleJson)
        {
            RawPage = _ =>
            {
                db.ManagedDataDefinitions.ExecuteUpdate(setters =>
                    setters.SetProperty(node => node.UpdatedAt, SourceTime.AddMinutes(1)));
                return SampleJson;
            }
        };

        ManagedDataExecutionResultDto result = await RunAsync(database, id, historian, clock: clock);

        Assert.False(result.Success);
        Assert.Contains("配置已变更", result.ErrorMessage);
        Assert.False(await db.CollectionDataRecords.AnyAsync());
        Assert.Equal(historian.RawRequests[0].StartTime,
            await db.ManagedDataDefinitions.Select(node => node.HistorianReadThrough).SingleAsync());
    }

    [Fact]
    public async Task Collect_RejectsMissingTimestampButDebugReadStillWorks()
    {
        using SqliteTestDatabase database = new();
        Guid id = await SeedAsync(database);
        HistorianStub historian = new("""[{"tagName":"Tag01","value":12.5}]""");

        ManagedDataExecutionResultDto debug = await RunAsync(database, id, historian, true);
        ManagedDataExecutionResultDto result = await RunAsync(database, id, historian);

        Assert.True(debug.Success);
        Assert.False(result.Success);
        Assert.Contains("源时间", result.ErrorMessage);
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        Assert.False(await db.CollectionDataRecords.AnyAsync());
    }

    [Theory]
    [InlineData("UNKNOWN")]
    [InlineData(PointCode)]
    public async Task Ingest_RejectsUnknownOrDisabledPoint(string code)
    {
        using SqliteTestDatabase database = new();
        await SeedAsync(database, pointEnabled: false);
        using DataAcquisitionPlatformDbContext db = database.CreateContext();

        await Assert.ThrowsAsync<CollectionDataRejectedException>(() => CreateWriter(db)
            .IngestCollectionDataAsync(new IngestCollectionDataRequest(code, "流量", 10m, "t/h", SourceTime)));

        Assert.False((await db.CollectionPoints.SingleAsync()).IsEnabled);
        Assert.False(await db.CollectionDataRecords.AnyAsync());
    }

    [Fact]
    public async Task BatchIngest_RejectsEmptyAndInconsistentSamples()
    {
        using SqliteTestDatabase database = new();
        Guid id = await SeedAsync(database);
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        DataAcquisitionPlatformService writer = CreateWriter(db);
        IngestCollectionDataRequest[] samples =
        [
            new(PointCode, "流量", 10m, "t/h", SourceTime),
            new(PointCode, "流量", 11m, "kg", SourceTime.AddSeconds(1))
        ];

        await Assert.ThrowsAsync<CollectionDataRejectedException>(() =>
            writer.IngestManagedSamplesAsync(id, [], CancellationToken.None));
        await Assert.ThrowsAsync<CollectionDataRejectedException>(() =>
            writer.IngestManagedSamplesAsync(id, samples, CancellationToken.None));
        Assert.False(await db.CollectionDataRecords.AnyAsync());
    }

    private static async Task<Guid> SeedAsync(
        SqliteTestDatabase database, bool bound = true, bool serverEnabled = true, bool pointEnabled = true)
    {
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        ServerConnection server = CreateServer("HIS", serverEnabled);
        db.ServerConnections.AddRange(server, CreateServer("OTHER", true));
        Guid definitionId = Guid.NewGuid();
        Guid pointId = Guid.NewGuid();
        db.ManagedDataDefinitions.Add(new ManagedDataDefinition
        {
            Id = definitionId,
            CollectionPointId = pointId,
            Code = PointCode,
            Name = "流量",
            Identifier = "Tag01",
            AcquisitionType = AcquisitionServerCatalog.Historian,
            ConnectionAddress = server.Address,
            ServerConnectionId = bound ? server.Id : null,
            Department = "钞纸",
            ProcessCode = "P01",
            DataCategory = "流量",
            Unit = "t/h",
            IsEnabled = true,
            UpdatedAt = SourceTime
        });
        db.CollectionPoints.Add(new CollectionPoint
        {
            Id = pointId,
            Code = PointCode,
            Name = "流量",
            Protocol = AcquisitionServerCatalog.Historian,
            Endpoint = server.Address,
            IsEnabled = pointEnabled,
            UpdatedAt = SourceTime.AddHours(-1)
        });
        await db.SaveChangesAsync();
        return definitionId;
    }

    private static ServerConnection CreateServer(string code, bool enabled)
    {
        return new ServerConnection
        {
            Id = Guid.NewGuid(),
            Code = code,
            DisplayName = code,
            AcquisitionType = AcquisitionServerCatalog.Historian,
            Address = $"https://{code.ToLowerInvariant()}.test",
            IsEnabled = enabled,
            UpdatedAt = SourceTime
        };
    }

    private static async Task<ManagedDataExecutionResultDto> RunAsync(
        SqliteTestDatabase database, Guid id, HistorianStub historian, bool debugOnly = false,
        TimeProvider? clock = null)
    {
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        HistorianAcquisitionExecutor executor = new(historian, CreateWriter(db),
            new AcquisitionServerConnectionResolver(db, new PlatformSecretProtector(new EphemeralDataProtectionProvider())),
            NullLogger<HistorianAcquisitionExecutor>.Instance, db, clock);
        ManagedDataExecutionService service = new(new PostgreSqlManagedDataDefinitionRepository(db), [executor],
            NullLogger<ManagedDataExecutionService>.Instance);

        return debugOnly ? await service.DebugReadAsync(id) : await service.CollectAsync(id);
    }

    private static DataAcquisitionPlatformService CreateWriter(DataAcquisitionPlatformDbContext db)
    {
        return new DataAcquisitionPlatformService(db, new PostgreSqlCollectionPointRepository(db),
            new PostgreSqlManagedDataDefinitionRepository(db),
            new PostgreSqlCollectionDataRecordRepository(db), null!);
    }

    private sealed class HistorianStub(string payload) : IHistoryApiProxyService
    {
        public int Reads { get; private set; }
        public List<HistoryRawDataQueryRequest> RawRequests { get; } = [];
        public Func<HistoryRawDataQueryRequest, string?>? RawPage { get; set; }

        public Task<HistoryApiQueryResponse> GetCurrentValueAsync(HistoryCurrentValueQueryRequest request,
            HistoryApiConnectionOptions connectionOptions, CancellationToken cancellationToken = default)
        {
            Reads++;
            return Task.FromResult(new HistoryApiQueryResponse(true, "CurrentValue", "https://his.test", 200,
                payload, SourceTime));
        }

        public Task<HistoryApiQueryResponse> GetRawDataAsync(HistoryRawDataQueryRequest request,
            HistoryApiConnectionOptions connectionOptions, CancellationToken cancellationToken = default)
        {
            RawRequests.Add(request);
            string? page = RawPage?.Invoke(request);
            return Task.FromResult(new HistoryApiQueryResponse(page is not null, "Raw", "https://his.test",
                page is null ? 503 : 200, page ?? "{}", SourceTime));
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow()
        {
            return Now;
        }
    }
}
