using System.Net;
using System.Text;
using System.Text.Json;
using DAP.Core.Domain.Entities;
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

public sealed class HttpAcquisitionExecutorTests
{
    private const string Payload = """{"data":{"value":12.5,"timestamp":"2026-12-09T08:00:00+08:00"}}""";

    [Fact]
    public void Scheduler_OnlyDispatchesEnabledRegisteredTypes()
    {
        ManagedDataDefinitionDto node = new(Guid.NewGuid(), "P", "流量", AcquisitionServerCatalog.HttpApi,
            "https://api.test", "tag", "钞纸", "P01", "流量", "t/h", "", "{}", "{}", 60, true,
            DateTimeOffset.UtcNow);
        ManagedDataDefinitionDto[] nodes =
        [
            node,
            node with { Id = Guid.NewGuid(), Code = "M", AcquisitionType = AcquisitionServerCatalog.Mqtt },
            node with { Id = Guid.NewGuid(), Code = "D", IsEnabled = false }
        ];
        HashSet<string> registered = new(StringComparer.OrdinalIgnoreCase)
        {
            AcquisitionServerCatalog.Historian, AcquisitionServerCatalog.HttpApi
        };

        Assert.Equal(node, Assert.Single(ManagedDataCollectionScheduler.GetDefinitionsToDispatch(nodes, registered)));
    }

    [Fact]
    public async Task Collect_UsesSourceTimeAndPreservesFirstWrite()
    {
        using SqliteTestDatabase database = new();
        Guid id = await SeedAsync(database);
        StubHandler handler = new(_ => Response(Payload));
        ManagedDataExecutionResultDto first = await RunAsync(database, id, handler);
        handler.Respond = _ => Response(Payload.Replace("12.5", "99", StringComparison.Ordinal));
        ManagedDataExecutionResultDto replay = await RunAsync(database, id, handler);

        Assert.True(first.Success, first.ErrorMessage);
        Assert.True(replay.Success, replay.ErrorMessage);
        Assert.Equal(first.SavedRecord!.Id, replay.SavedRecord!.Id);
        Assert.Equal(12.5m, replay.SavedRecord.Value);
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero), replay.SavedRecord.CollectedAt);
        Assert.Equal("https://api.test/metrics/tag%2Fone", handler.LastTarget);
        Assert.Equal("key", handler.LastApiKey);
        Assert.Equal("Bearer token", handler.LastAuthorization);
        using DataAcquisitionPlatformDbContext check = database.CreateContext();
        Assert.Single(await check.CollectionDataRecords.ToListAsync());
    }

    [Theory]
    [InlineData("""{"data":{"value":1}}""")]
    [InlineData("""{"data":{"value":1,"timestamp":"2026-12-09T08:00:00"}}""")]
    [InlineData("""{"data":{"value":"not-a-number","timestamp":"2026-12-09T08:00:00Z"}}""")]
    [InlineData("""{"other":42}""")]
    [InlineData("not-json")]
    public async Task Collect_RejectsMissingOrInvalidSamples(string payload)
    {
        using SqliteTestDatabase database = new();
        Guid id = await SeedAsync(database);
        ManagedDataExecutionResultDto result = await RunAsync(database, id, new StubHandler(_ => Response(payload)));
        Assert.False(result.Success);
        using DataAcquisitionPlatformDbContext check = database.CreateContext();
        Assert.Empty(await check.CollectionDataRecords.ToListAsync());
    }

    [Fact]
    public async Task DebugRead_WithoutTimeIsAllowedButCollectionRejectsIt()
    {
        using SqliteTestDatabase database = new();
        Guid id = await SeedAsync(database, includeTimestampPath: false);
        StubHandler handler = new(_ => Response("""{"data":{"value":12.5}}"""));
        ManagedDataExecutionResultDto debug = await RunAsync(database, id, handler, debug: true);
        ManagedDataExecutionResultDto collect = await RunAsync(database, id, handler);
        Assert.True(debug.Success, debug.ErrorMessage);
        Assert.False(collect.Success);
        Assert.Contains("源时间", collect.ErrorMessage);
        using DataAcquisitionPlatformDbContext check = database.CreateContext();
        Assert.Empty(await check.CollectionDataRecords.ToListAsync());
    }

    [Theory]
    [InlineData("//other.test/path")]
    [InlineData("https://other.test/path")]
    [InlineData("/\\other.test/path")]
    public async Task Collect_RejectsCrossOriginPathsWithoutSendingCredentials(string path)
    {
        using SqliteTestDatabase database = new();
        Guid id = await SeedAsync(database, path: path);
        StubHandler handler = new(_ => Response(Payload));
        ManagedDataExecutionResultDto result = await RunAsync(database, id, handler);
        Assert.False(result.Success);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task Collect_RejectsDisabledServerWithoutFallback()
    {
        using SqliteTestDatabase database = new();
        Guid id = await SeedAsync(database, enabled: false);
        StubHandler handler = new(_ => Response(Payload));
        ManagedDataExecutionResultDto result = await RunAsync(database, id, handler);
        Assert.False(result.Success);
        Assert.Contains("未绑定可用", result.ErrorMessage);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task Collect_DoesNotExposeServerErrorPayload()
    {
        using SqliteTestDatabase database = new();
        Guid id = await SeedAsync(database);
        StubHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("secret response")
        });
        ManagedDataExecutionResultDto result = await RunAsync(database, id, handler);
        Assert.False(result.Success);
        Assert.DoesNotContain("secret", result.ErrorMessage);
        Assert.Equal("{}", result.PayloadJson);
    }

    [Fact]
    public async Task Post_EncodesIdentifierInJsonTemplate()
    {
        using SqliteTestDatabase database = new();
        Guid id = await SeedAsync(database, post: true);
        StubHandler handler = new(_ => Response(Payload));
        ManagedDataExecutionResultDto result = await RunAsync(database, id, handler);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("POST", handler.LastMethod);
        using JsonDocument document = JsonDocument.Parse(handler.LastBody!);
        Assert.Equal("tag/one", document.RootElement.GetProperty("id").GetString());
    }

    private static HttpResponseMessage Response(string payload) =>
        new(HttpStatusCode.OK) { Content = new StringContent(payload, Encoding.UTF8, "application/json") };

    private static async Task<Guid> SeedAsync(SqliteTestDatabase database, string path = "/metrics/{identifier}",
        bool enabled = true, bool includeTimestampPath = true, bool post = false)
    {
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid pointId = Guid.NewGuid();
        Guid serverId = Guid.NewGuid();
        Guid id = Guid.NewGuid();
        Dictionary<string, string> settings = new()
        {
            ["responseValuePath"] = "data.value", ["apiKey"] = "key", ["authToken"] = "token",
            ["httpMethod"] = post ? "POST" : "GET", ["requestBody"] = """{"id":"{identifier}"}"""
        };
        if (includeTimestampPath)
        {
            settings["responseTimestampPath"] = "data.timestamp";
        }

        db.ServerConnections.Add(new ServerConnection
        {
            Id = serverId, Code = "HTTP", DisplayName = "HTTP", AcquisitionType = AcquisitionServerCatalog.HttpApi,
            Address = "https://api.test", ConfigurationJson = JsonSerializer.Serialize(settings),
            IsEnabled = enabled, UpdatedAt = now
        });
        db.CollectionPoints.Add(new CollectionPoint
        {
            Id = pointId, Code = "POINT", Name = "流量", Protocol = AcquisitionServerCatalog.HttpApi,
            Endpoint = "https://api.test", IsEnabled = true, UpdatedAt = now
        });
        db.ManagedDataDefinitions.Add(new ManagedDataDefinition
        {
            Id = id, Code = "POINT", Name = "流量", Identifier = "tag/one",
            AcquisitionType = AcquisitionServerCatalog.HttpApi, ConnectionAddress = "https://api.test",
            CollectionPointId = pointId, ServerConnectionId = serverId, Department = "钞纸", ProcessCode = "P01",
            DataCategory = "流量", Unit = "t/h", IsEnabled = true, UpdatedAt = now,
            ConfigurationJson = JsonSerializer.Serialize(new Dictionary<string, string> { ["apiPath"] = path })
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task<ManagedDataExecutionResultDto> RunAsync(SqliteTestDatabase database, Guid id,
        StubHandler handler, bool debug = false)
    {
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        DataAcquisitionPlatformService writer = new(db, new PostgreSqlCollectionPointRepository(db),
            new PostgreSqlManagedDataDefinitionRepository(db), new PostgreSqlCollectionDataRecordRepository(db), null!);
        HttpAcquisitionExecutor executor = new(new AcquisitionServerConnectionResolver(db,
            new PlatformSecretProtector(new EphemeralDataProtectionProvider())), writer, new StubFactory(handler), db);
        ManagedDataExecutionService service = new(new PostgreSqlManagedDataDefinitionRepository(db), [executor],
            NullLogger<ManagedDataExecutionService>.Instance);
        return debug ? await service.DebugReadAsync(id) : await service.CollectAsync(id);
    }

    private sealed class StubFactory(StubHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, false) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } = respond;
        public int Calls { get; private set; }
        public string? LastTarget { get; private set; }
        public string? LastApiKey { get; private set; }
        public string? LastAuthorization { get; private set; }
        public string? LastMethod { get; private set; }
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            LastTarget = request.RequestUri!.AbsoluteUri;
            LastApiKey = request.Headers.TryGetValues("X-Api-Key", out IEnumerable<string>? values)
                ? values.Single() : null;
            LastAuthorization = request.Headers.Authorization?.ToString();
            LastMethod = request.Method.Method;
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(token);
            return Respond(request);
        }
    }
}
