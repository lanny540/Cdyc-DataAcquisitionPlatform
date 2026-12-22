using DAP.Core.Domain.Entities;
using DAP.Core.Domain.Services;
using DAP.Core.Shared.Catalog;
using DAP.Core.Shared.Contracts;
using DAP.Infrastructure.DataAccess.Persistence;
using DAP.Infrastructure.DataAccess.Repositories;
using DAP.Infrastructure.DataAccess.Services;
using DAP.Presentation.BlazorWeb.Services.Alerting;
using DAP.Presentation.BlazorWeb.Security;
using DAP.Presentation.BlazorWeb.Security.Auditing;
using DAP.Presentation.BlazorWeb.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace DAP.Tests.UnitTests;

/// <summary>通过显式配置的隔离 PostgreSQL 验证真实并发与事务行为。</summary>
public sealed class PostgresCollectionIngestTests
{
    [PostgresFact]
    public async Task ConcurrentBatches_PreserveFirstWriteAndReportInsertedCount()
    {
        await using TestSchema schema = await TestSchema.CreateAsync();
        Guid definitionId = await schema.SeedAsync();
        DateTimeOffset time = new(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);
        await using (DataAcquisitionPlatformDbContext db = schema.CreateContext())
        {
            await CreateWriter(db).IngestManagedSamplesAsync(definitionId,
                [new("TEST", "流量", 42m, "t/h", time)], CancellationToken.None);
        }

        Task<(CollectionDataRecordDto Latest, int Inserted)>[] tasks = Enumerable.Range(0, 8)
            .Select(async value =>
            {
                await using DataAcquisitionPlatformDbContext db = schema.CreateContext();
                IngestCollectionDataRequest[] samples =
                [
                    new("TEST", "流量", value, "t/h", time),
                    new("TEST", "流量", value, "t/h", time.AddSeconds(1))
                ];
                return await CreateWriter(db).IngestManagedSamplesAsync(definitionId, samples, CancellationToken.None);
            }).ToArray();
        (CollectionDataRecordDto Latest, int Inserted)[] results = await Task.WhenAll(tasks);

        await using DataAcquisitionPlatformDbContext check = schema.CreateContext();
        List<CollectionDataRecord> records = await check.CollectionDataRecords.OrderBy(item => item.CollectedAt)
            .ToListAsync();
        Assert.Equal(2, records.Count);
        Assert.Equal(42m, records[0].Value);
        Assert.Equal(1, results.Sum(result => result.Inserted));
        Assert.All(results, result => Assert.Equal(records[1].Id, result.Latest.Id));
        Assert.NotNull(records[1].InsertedAt);
    }

    [PostgresFact]
    public async Task BatchInsideExistingTransaction_RollsBackSamplesAndCommunication()
    {
        await using TestSchema schema = await TestSchema.CreateAsync();
        Guid definitionId = await schema.SeedAsync();
        await using (DataAcquisitionPlatformDbContext db = schema.CreateContext())
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            await CreateWriter(db).IngestManagedSamplesAsync(definitionId,
                [new("TEST", "流量", 1m, "t/h", DateTimeOffset.UtcNow)], CancellationToken.None);
            await transaction.RollbackAsync();
        }

        await using DataAcquisitionPlatformDbContext check = schema.CreateContext();
        Assert.Empty(await check.CollectionDataRecords.ToListAsync());
        Assert.Null((await check.CollectionPoints.SingleAsync()).LastSuccessfulCommunicationAt);
    }

    [PostgresFact]
    public async Task InvalidDatabaseValue_DoesNotPersistAnySampleOrCommunication()
    {
        await using TestSchema schema = await TestSchema.CreateAsync();
        Guid definitionId = await schema.SeedAsync();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await using (DataAcquisitionPlatformDbContext db = schema.CreateContext())
        {
            await Assert.ThrowsAsync<PostgresException>(() => CreateWriter(db).IngestManagedSamplesAsync(definitionId,
            [
                new("TEST", "流量", 1m, "t/h", now),
                new("TEST", "流量", decimal.MaxValue, "t/h", now.AddSeconds(1))
            ], CancellationToken.None));
        }

        await using DataAcquisitionPlatformDbContext check = schema.CreateContext();
        Assert.Empty(await check.CollectionDataRecords.ToListAsync());
        Assert.Null((await check.CollectionPoints.SingleAsync()).LastSuccessfulCommunicationAt);
    }

    [PostgresFact]
    public async Task RawCollection_ReplaysCommittedPageAfterFailureAndAdvancesCursor()
    {
        await using TestSchema schema = await TestSchema.CreateAsync();
        Guid id = await schema.SeedAsync();
        DateTimeOffset now = new(2026, 12, 9, 1, 0, 5, TimeSpan.Zero);
        await using (DataAcquisitionPlatformDbContext db = schema.CreateContext())
        {
            await db.ManagedDataDefinitions.Where(node => node.Id == id)
                .ExecuteUpdateAsync(update => update.SetProperty(node => node.ConfigurationJson,
                    """{"queryMode":"Raw"}"""));
        }

        RawHistorianStub historian = new();
        ManagedDataExecutionResultDto failed = await CollectAsync(schema, id, historian, now);
        Assert.False(failed.Success);
        await using (DataAcquisitionPlatformDbContext db = schema.CreateContext())
        {
            Assert.Single(await db.CollectionDataRecords.ToListAsync());
            Assert.Equal(now.AddSeconds(-5).AddHours(-1),
                await db.ManagedDataDefinitions.Select(node => node.HistorianReadThrough).SingleAsync());
        }

        historian.Recover = true;
        ManagedDataExecutionResultDto recovered = await CollectAsync(schema, id, historian, now);
        Assert.True(recovered.Success, recovered.ErrorMessage);
        await using DataAcquisitionPlatformDbContext check = schema.CreateContext();
        CollectionDataRecord saved = Assert.Single(await check.CollectionDataRecords.ToListAsync());
        Assert.Equal(42m, saved.Value);
        Assert.Equal(now.AddSeconds(-5),
            await check.ManagedDataDefinitions.Select(node => node.HistorianReadThrough).SingleAsync());
    }

    private static async Task<ManagedDataExecutionResultDto> CollectAsync(
        TestSchema schema, Guid id, IHistoryApiProxyService historian, DateTimeOffset now)
    {
        await using DataAcquisitionPlatformDbContext db = schema.CreateContext();
        HistorianAcquisitionExecutor executor = new(historian, CreateWriter(db),
            new AcquisitionServerConnectionResolver(db, new PlatformSecretProtector(new EphemeralDataProtectionProvider())),
            NullLogger<HistorianAcquisitionExecutor>.Instance, db, new FixedClock(now));
        ManagedDataExecutionService service = new(new PostgreSqlManagedDataDefinitionRepository(db), [executor],
            NullLogger<ManagedDataExecutionService>.Instance);
        return await service.CollectAsync(id);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class RawHistorianStub : IHistoryApiProxyService
    {
        public bool Recover { get; set; }

        public Task<HistoryApiQueryResponse> GetRawDataAsync(HistoryRawDataQueryRequest request,
            HistoryApiConnectionOptions connectionOptions, CancellationToken cancellationToken = default)
        {
            bool success = request.StartIndex == 0 || Recover;
            string payload = request.StartIndex == 0
                ? $$"""[{"tagName":"Tag01","value":{{(Recover ? 99 : 42)}},"timestamp":"{{request.StartTime.AddMinutes(1):O}}"}]"""
                : "[]";
            return Task.FromResult(new HistoryApiQueryResponse(success, "Raw", "https://example.test",
                success ? 200 : 503, payload, DateTimeOffset.UtcNow));
        }

        public Task<HistoryApiQueryResponse> GetCurrentValueAsync(HistoryCurrentValueQueryRequest request,
            HistoryApiConnectionOptions connectionOptions, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    [PostgresFact]
    public async Task HealthEvaluator_NotifiesAndRecoversForThreeDistinctConditions()
    {
        await using TestSchema schema = await TestSchema.CreateAsync();
        Guid definitionId = await schema.SeedAsync();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await using (DataAcquisitionPlatformDbContext db = schema.CreateContext())
        {
            await db.ManagedDataDefinitions.Where(node => node.Id == definitionId)
                .ExecuteUpdateAsync(update => update.SetProperty(node => node.UpdatedAt, now.AddHours(-2))
                    .SetProperty(node => node.HistorianReadThrough, now.AddHours(-1)));
        }

        ServiceCollection services = new();
        services.AddScoped(_ => schema.CreateContext());
        await using ServiceProvider provider = services.BuildServiceProvider();
        AlertRecorder recorder = new();
        AcquisitionAlertEvaluator evaluator = new(provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new PlatformAlertOptions()), recorder, NullLogger<AcquisitionAlertEvaluator>.Instance);

        await evaluator.EvaluateOnceAsync(CancellationToken.None);
        await evaluator.EvaluateOnceAsync(CancellationToken.None);
        Assert.Equal(3, recorder.Messages.Count);
        Assert.All(recorder.Messages, item => Assert.False(item.Recovery));

        await using (DataAcquisitionPlatformDbContext db = schema.CreateContext())
        {
            await CreateWriter(db).IngestManagedSamplesAsync(definitionId,
                [new("TEST", "流量", 1m, "t/h", now)], CancellationToken.None);
            await db.ManagedDataDefinitions.Where(node => node.Id == definitionId)
                .ExecuteUpdateAsync(update => update.SetProperty(node => node.HistorianReadThrough, now));
        }

        await evaluator.EvaluateOnceAsync(CancellationToken.None);
        Assert.Equal(6, recorder.Messages.Count);
        Assert.Equal(3, recorder.Messages.Count(item => item.Recovery));
    }

    [PostgresFact]
    public async Task StorageCapacity_ReportsPostgresSizesForAuthorizedAdministrator()
    {
        await using TestSchema schema = await TestSchema.CreateAsync();
        Guid definitionId = await schema.SeedAsync();
        await using DataAcquisitionPlatformDbContext db = schema.CreateContext();
        AppUser user = new() { Id = Guid.NewGuid(), UserName = "capacity-admin", DisplayName = "管理员" };
        Role role = new() { Id = Guid.NewGuid(), Code = AuthorizationCatalog.SuperAdminRole, Name = "超管" };
        db.UserRoles.Add(new UserRole { User = user, Role = role });
        await db.SaveChangesAsync();
        await CreateWriter(db).IngestManagedSamplesAsync(definitionId,
            [new("TEST", "流量", 1m, "t/h", DateTimeOffset.UtcNow)], CancellationToken.None);
        await db.Database.ExecuteSqlRawAsync("ANALYZE collection_data_records");

        AuthUserDto dto = new(user.Id, user.UserName, user.DisplayName, null, [], [], 99, [], false, true, false);
        CurrentUser current = CurrentUser.FromPrincipal(PlatformClaimsFactory.CreatePrincipal(dto, DateTimeOffset.UtcNow),
            null, null) ?? throw new InvalidOperationException("测试用户未创建。");
        CollectionDataAccessService access = new(db, new FixedCurrentUser(current));
        CollectionStorageCapacityDto result = await new CollectionStorageCapacityService(db, access).ReadAsync();

        Assert.True(result.TableBytes > 0);
        Assert.True(result.IndexBytes > 0);
        Assert.True(result.TotalBytes >= result.TableBytes + result.IndexBytes);
        Assert.Equal(1, result.EstimatedLiveRows);
        Assert.NotNull(result.LastAnalyzedAt);
    }

    [PostgresFact]
    public async Task AlertLedger_RetriesAfterRestartAndRecordsRecovery()
    {
        await using TestSchema schema = await TestSchema.CreateAsync();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid subject = Guid.NewGuid();
        CollectionAlertSignal[] signals = [new(subject, "stale", "POINT", "数据陈旧", true)];
        AlertRecorder notifier = new() { Succeed = false };
        await using (DataAcquisitionPlatformDbContext db = schema.CreateContext())
        {
            await new CollectionAlertLedger(db, notifier).EvaluateAsync(signals, now, 1, CancellationToken.None);
            CollectionAlertEvent raised = await db.CollectionAlertEvents.SingleAsync();
            Assert.Null(raised.RaisedNotifiedAt);
            Assert.NotNull(raised.LastAttemptAt);
        }

        notifier.Succeed = true;
        await using (DataAcquisitionPlatformDbContext db = schema.CreateContext())
        {
            await new CollectionAlertLedger(db, notifier).EvaluateAsync(signals, now.AddSeconds(30), 1,
                CancellationToken.None);
            Assert.Single(notifier.Messages);
            await new CollectionAlertLedger(db, notifier).EvaluateAsync(signals, now.AddMinutes(2), 1,
                CancellationToken.None);
            Assert.Equal(2, notifier.Messages.Count);
        }

        await using (DataAcquisitionPlatformDbContext db = schema.CreateContext())
        {
            await new CollectionAlertLedger(db, notifier).EvaluateAsync(
                [signals[0] with { Active = false }], now.AddMinutes(3), 1, CancellationToken.None);
            CollectionAlertEvent closed = await db.CollectionAlertEvents.SingleAsync();
            Assert.Equal("Recovered", closed.CloseReason);
            Assert.NotNull(closed.RaisedNotifiedAt);
            Assert.NotNull(closed.RecoveryNotifiedAt);
            Assert.True(notifier.Messages.Last().Recovery);
        }
    }

    [PostgresFact]
    public async Task AlertLedger_DisabledSubjectClosesWithoutRecoveryNotification()
    {
        await using TestSchema schema = await TestSchema.CreateAsync();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        AlertRecorder notifier = new();
        await using DataAcquisitionPlatformDbContext db = schema.CreateContext();
        CollectionAlertLedger ledger = new(db, notifier);
        await ledger.EvaluateAsync([new(Guid.NewGuid(), "stale", "P", "数据陈旧", true)], now, 1,
            CancellationToken.None);
        await ledger.EvaluateAsync([], now.AddMinutes(1), 1, CancellationToken.None);
        Assert.Single(notifier.Messages);
        Assert.Equal("Disabled", (await db.CollectionAlertEvents.SingleAsync()).CloseReason);
    }

    [PostgresFact]
    public async Task AlertLedger_RemindsAfterCooldownUntilAcknowledged()
    {
        await using TestSchema schema = await TestSchema.CreateAsync();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        AlertRecorder notifier = new();
        await using DataAcquisitionPlatformDbContext db = schema.CreateContext();
        CollectionAlertLedger ledger = new(db, notifier);
        CollectionAlertSignal[] signals = [new(Guid.NewGuid(), "stale", "P", "数据陈旧", true)];
        await ledger.EvaluateAsync(signals, now, 1, CancellationToken.None);
        await ledger.EvaluateAsync(signals, now.AddSeconds(30), 1, CancellationToken.None);
        Assert.Single(notifier.Messages);
        await ledger.EvaluateAsync(signals, now.AddMinutes(2), 1, CancellationToken.None);
        Assert.Equal(2, notifier.Messages.Count);
        CollectionAlertEvent alert = await db.CollectionAlertEvents.SingleAsync();
        alert.AcknowledgedAt = now.AddMinutes(2);
        alert.AcknowledgedBy = "admin";
        await db.SaveChangesAsync();
        await ledger.EvaluateAsync(signals, now.AddMinutes(4), 1, CancellationToken.None);
        Assert.Equal(2, notifier.Messages.Count);
    }

    [PostgresFact]
    public async Task AlertService_RequiresAdminAndAcknowledgementIsIdempotent()
    {
        await using TestSchema schema = await TestSchema.CreateAsync();
        await using DataAcquisitionPlatformDbContext db = schema.CreateContext();
        AppUser user = new() { Id = Guid.NewGuid(), UserName = "alert-admin", DisplayName = "管理员" };
        Role role = new() { Id = Guid.NewGuid(), Code = AuthorizationCatalog.SuperAdminRole, Name = "超管" };
        db.UserRoles.Add(new UserRole { User = user, Role = role });
        CollectionAlertEvent alert = new()
        {
            Id = Guid.NewGuid(), SubjectId = Guid.NewGuid(), Kind = "stale", SubjectCode = "P",
            Title = "数据陈旧", RaisedAt = DateTimeOffset.UtcNow
        };
        db.CollectionAlertEvents.Add(alert);
        await db.SaveChangesAsync();
        AuthUserDto dto = new(user.Id, user.UserName, user.DisplayName, null, [], [], 99, [], false, true, false);
        CurrentUser current = CurrentUser.FromPrincipal(PlatformClaimsFactory.CreatePrincipal(dto, DateTimeOffset.UtcNow),
            null, null) ?? throw new InvalidOperationException("测试用户未创建。");
        FixedCurrentUser currentUser = new(current);
        CollectionAlertEventService service = new(db, new CollectionDataAccessService(db, currentUser), currentUser,
            new AuditLogWriter(db, TimeProvider.System, NullLogger<AuditLogWriter>.Instance));
        CollectionAlertEventDto first = await service.AcknowledgeAsync(alert.Id);
        CollectionAlertEventDto second = await service.AcknowledgeAsync(alert.Id);
        Assert.Equal(first.AcknowledgedAt, second.AcknowledgedAt);
        Assert.Equal(user.UserName, first.AcknowledgedBy);
        Assert.Single(await db.AuditLogs.ToListAsync());
        Assert.Single((await service.ReadAsync(1, true)).Events);

        CurrentUser nonAdmin = CurrentUser.FromPrincipal(
            PlatformClaimsFactory.CreatePrincipal(dto with { IsSuperAdmin = false }, DateTimeOffset.UtcNow), null, null)
                               ?? throw new InvalidOperationException("测试用户未创建。");
        FixedCurrentUser unprivileged = new(nonAdmin);
        CollectionAlertEventService denied = new(db, new CollectionDataAccessService(db, unprivileged), unprivileged,
            new AuditLogWriter(db, TimeProvider.System, NullLogger<AuditLogWriter>.Instance));
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => denied.ReadAsync(1, false));
        await Assert.ThrowsAsync<ForbiddenAccessException>(() => denied.AcknowledgeAsync(alert.Id));
    }

    private sealed class FixedCurrentUser(CurrentUser user) : ICurrentUserContext
    {
        public Task<CurrentUser?> GetUserAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<CurrentUser?>(user);
    }

    private sealed class AlertRecorder : IAlertNotifier
    {
        public List<(string Title, bool Recovery)> Messages { get; } = [];
        public bool Succeed { get; set; } = true;

        public Task<bool> SendAsync(string title, string text, bool isRecovery, CancellationToken cancellationToken = default)
        {
            Messages.Add((title, isRecovery));
            return Task.FromResult(Succeed);
        }
    }

    private static DataAcquisitionPlatformService CreateWriter(DataAcquisitionPlatformDbContext db) =>
        new(db, new PostgreSqlCollectionPointRepository(db), new PostgreSqlManagedDataDefinitionRepository(db),
            new PostgreSqlCollectionDataRecordRepository(db), null!);

    private sealed class TestSchema(string connectionString, string schemaName) : IAsyncDisposable
    {
        public static async Task<TestSchema> CreateAsync()
        {
            NpgsqlConnectionStringBuilder builder = new(Environment.GetEnvironmentVariable("DAP_TEST_POSTGRES"));
            if (builder.Host is not ("127.0.0.1" or "localhost") || builder.Database != "daptest")
            {
                throw new InvalidOperationException("集成测试仅允许连接本机的 daptest 隔离数据库。");
            }

            string schemaName = $"dap_test_{Guid.NewGuid():N}";
            await using (NpgsqlConnection connection = new(builder.ConnectionString))
            {
                await connection.OpenAsync();
                await using NpgsqlCommand command = new($"CREATE SCHEMA \"{schemaName}\"", connection);
                await command.ExecuteNonQueryAsync();
            }

            builder.SearchPath = schemaName;
            TestSchema schema = new(builder.ConnectionString, schemaName);
            await using DataAcquisitionPlatformDbContext db = schema.CreateContext();
            await db.Database.MigrateAsync();
            return schema;
        }

        public DataAcquisitionPlatformDbContext CreateContext() =>
            new(new DbContextOptionsBuilder<DataAcquisitionPlatformDbContext>().UseNpgsql(connectionString).Options);

        public async Task<Guid> SeedAsync()
        {
            await using DataAcquisitionPlatformDbContext db = CreateContext();
            Guid pointId = Guid.NewGuid();
            Guid definitionId = Guid.NewGuid();
            Guid serverId = Guid.NewGuid();
            db.ServerConnections.Add(new ServerConnection
            {
                Id = serverId, Code = "SERVER", DisplayName = "服务器", AcquisitionType = "Historian API",
                Address = "https://example.test", IsEnabled = true, UpdatedAt = DateTimeOffset.UtcNow
            });
            db.CollectionPoints.Add(new CollectionPoint
            {
                Id = pointId, Code = "TEST", Name = "流量", Protocol = "Historian API",
                Endpoint = "https://example.test", IsEnabled = true, UpdatedAt = DateTimeOffset.UtcNow
            });
            db.ManagedDataDefinitions.Add(new ManagedDataDefinition
            {
                Id = definitionId, CollectionPointId = pointId, Code = "TEST", Name = "流量",
                AcquisitionType = "Historian API", ConnectionAddress = "https://example.test",
                ServerConnectionId = serverId,
                Identifier = "Tag01", Department = "钞纸", ProcessCode = "P01", DataCategory = "流量",
                Unit = "t/h", IsEnabled = true, UpdatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
            return definitionId;
        }

        public async ValueTask DisposeAsync()
        {
            await using NpgsqlConnection connection = new(connectionString);
            await connection.OpenAsync();
            await using NpgsqlCommand command = new($"DROP SCHEMA \"{schemaName}\" CASCADE", connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}

internal sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DAP_TEST_POSTGRES")))
        {
            Skip = "未配置隔离 PostgreSQL 集成测试连接。";
        }
    }
}
