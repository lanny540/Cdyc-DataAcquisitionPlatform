using System.Net;
using System.Net.Sockets;
using System.Text;
using DAP.Core.Domain.Entities;
using DAP.Core.Shared.Catalog;
using DAP.Infrastructure.DataAccess.Persistence;
using DAP.Infrastructure.DataAccess.Repositories;
using DAP.Infrastructure.DataAccess.Services;
using DAP.Presentation.BlazorWeb.Security;
using DAP.Presentation.BlazorWeb.Services;
using DAP.Tests.UnitTests.TestDoubles;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Server;

namespace DAP.Tests.UnitTests;

public sealed class MqttCollectionServiceTests
{
    [Theory]
    [InlineData("factory/steam", true)]
    [InlineData("factory/+", false)]
    [InlineData("factory/#", false)]
    [InlineData("", false)]
    public void Topic_MustBeExact(string topic, bool valid) =>
        Assert.Equal(valid, MqttCollectionService.IsExactTopic(topic));

    [Fact]
    public async Task Subscription_IngestsValidJsonAndIgnoresInvalidTime()
    {
        int port = FindFreePort();
        MqttFactory factory = new();
        using MqttServer broker = factory.CreateMqttServer(new MqttServerOptionsBuilder()
            .WithDefaultEndpoint().WithDefaultEndpointBoundIPAddress(IPAddress.Loopback)
            .WithDefaultEndpointPort(port).Build());
        TaskCompletionSource subscribed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource resubscribed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int subscriptions = 0;
        broker.ClientSubscribedTopicAsync += _ =>
        {
            if (Interlocked.Increment(ref subscriptions) == 1)
            {
                subscribed.TrySetResult();
            }
            else
            {
                resubscribed.TrySetResult();
            }
            return Task.CompletedTask;
        };
        await broker.StartAsync();
        using SqliteTestDatabase database = new();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using (DataAcquisitionPlatformDbContext db = database.CreateContext())
        {
            ServerConnection server = new()
            {
                Id = Guid.NewGuid(), Code = "MQTT", DisplayName = "MQTT",
                AcquisitionType = AcquisitionServerCatalog.Mqtt, Address = $"mqtt://127.0.0.1:{port}",
                IsEnabled = true, UpdatedAt = now
            };
            CollectionPoint point = new()
            {
                Id = Guid.NewGuid(), Code = "MQTT_P", Name = "流量", Protocol = AcquisitionServerCatalog.Mqtt,
                Endpoint = server.Address, IsEnabled = true, UpdatedAt = now
            };
            db.ManagedDataDefinitions.Add(new ManagedDataDefinition
            {
                Id = Guid.NewGuid(), Code = point.Code, Name = point.Name, Identifier = "test/flow",
                AcquisitionType = AcquisitionServerCatalog.Mqtt, ConnectionAddress = server.Address,
                CollectionPoint = point, ServerConnection = server, Department = "钞纸", ProcessCode = "P",
                DataCategory = "流量", Unit = "t/h", IsEnabled = true, UpdatedAt = now,
                ConfigurationJson = "{}"
            });
            await db.SaveChangesAsync();
        }

        ServiceCollection registrations = new();
        registrations.AddLogging();
        registrations.AddScoped(_ => database.CreateContext());
        registrations.AddSingleton(new PlatformSecretProtector(new EphemeralDataProtectionProvider()));
        registrations.AddScoped<IAcquisitionServerConnectionResolver, AcquisitionServerConnectionResolver>();
        registrations.AddScoped<ICollectionPointRepository, PostgreSqlCollectionPointRepository>();
        registrations.AddScoped<IManagedDataDefinitionRepository, PostgreSqlManagedDataDefinitionRepository>();
        registrations.AddScoped<ICollectionDataRecordRepository, PostgreSqlCollectionDataRecordRepository>();
        registrations.AddScoped<DataAcquisitionPlatformService>(sp => new DataAcquisitionPlatformService(
            sp.GetRequiredService<DataAcquisitionPlatformDbContext>(), sp.GetRequiredService<ICollectionPointRepository>(),
            sp.GetRequiredService<IManagedDataDefinitionRepository>(),
            sp.GetRequiredService<ICollectionDataRecordRepository>(), null!));
        await using ServiceProvider services = registrations.BuildServiceProvider();
        MqttCollectionService collector = new(services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new ManagedDataSchedulerOptions()), services.GetRequiredService<ILogger<MqttCollectionService>>());
        await collector.StartAsync(CancellationToken.None);
        try
        {
            await subscribed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            using IMqttClient publisher = factory.CreateMqttClient();
            await publisher.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer("127.0.0.1", port)
                .WithClientId("test-publisher").Build());
            await PublishAsync(publisher, """{"value":99,"timestamp":"2026-12-09T08:00:00"}""");
            await PublishAsync(publisher, """{"value":12.5,"timestamp":"2026-12-09T08:00:00+08:00"}""");

            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            while (true)
            {
                using DataAcquisitionPlatformDbContext db = database.CreateContext();
                CollectionDataRecord? record = await db.CollectionDataRecords.AsNoTracking().FirstOrDefaultAsync();
                if (record is not null)
                {
                    Assert.Equal(12.5m, record.Value);
                    Assert.Equal(new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero), record.CollectedAt);
                    Assert.Equal(1, await db.CollectionDataRecords.CountAsync());
                    break;
                }

                Assert.True(DateTime.UtcNow < deadline, "MQTT 消息未及时入库。");
                await Task.Delay(50);
            }

            await broker.StopAsync();
            await broker.StartAsync();
            await resubscribed.Task.WaitAsync(TimeSpan.FromSeconds(25));
            using IMqttClient reconnectedPublisher = factory.CreateMqttClient();
            await reconnectedPublisher.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer("127.0.0.1", port)
                .WithClientId("test-publisher-2").Build());
            await PublishAsync(reconnectedPublisher, """{"value":13,"timestamp":"2026-12-09T08:01:00+08:00"}""");
            deadline = DateTime.UtcNow.AddSeconds(10);
            while (true)
            {
                using DataAcquisitionPlatformDbContext db = database.CreateContext();
                if (await db.CollectionDataRecords.CountAsync() == 2)
                {
                    break;
                }

                Assert.True(DateTime.UtcNow < deadline, "MQTT 重连后的消息未及时入库。");
                await Task.Delay(50);
            }
        }
        finally
        {
            await collector.StopAsync(CancellationToken.None);
            collector.Dispose();
            await broker.StopAsync();
        }
    }

    private static async Task PublishAsync(IMqttClient publisher, string payload)
    {
        await publisher.PublishAsync(new MqttApplicationMessageBuilder().WithTopic("test/flow")
            .WithPayload(Encoding.UTF8.GetBytes(payload)).Build());
    }

    private static int FindFreePort()
    {
        using TcpListener socket = new(IPAddress.Loopback, 0);
        socket.Start();
        return ((IPEndPoint)socket.LocalEndpoint).Port;
    }
}
