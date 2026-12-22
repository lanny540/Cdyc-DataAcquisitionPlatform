using System.Text;
using System.Text.Json;
using DAP.Core.Domain.Entities;
using DAP.Core.Shared.Catalog;
using DAP.Core.Shared.Contracts;
using DAP.Infrastructure.DataAccess.Persistence;
using DAP.Infrastructure.DataAccess.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;

namespace DAP.Presentation.BlazorWeb.Services;

/// <summary>按服务器常驻订阅 MQTT；使用非持久会话，不承诺断线期间消息不丢失。</summary>
public sealed class MqttCollectionService(
    IServiceScopeFactory scopes,
    IOptions<ManagedDataSchedulerOptions> schedulerOptions,
    ILogger<MqttCollectionService> logger) : BackgroundService
{
    private const int MaxPayloadBytes = 1024 * 1024;
    private readonly Dictionary<Guid, SubscriptionWorker> _workers = [];
    private readonly string _instance = Guid.NewGuid().ToString("N")[..8];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!schedulerOptions.Value.Enabled)
        {
            return;
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RefreshAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "MQTT 采集配置刷新失败。");
                }

                await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            foreach (SubscriptionWorker worker in _workers.Values)
            {
                await worker.StopAsync();
            }
        }
    }

    private async Task RefreshAsync(CancellationToken token)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        DataAcquisitionPlatformDbContext db = scope.ServiceProvider.GetRequiredService<DataAcquisitionPlatformDbContext>();
        List<ManagedDataDefinition> nodes = await db.ManagedDataDefinitions.AsNoTracking()
            .Where(item => item.IsEnabled && item.AcquisitionType == AcquisitionServerCatalog.Mqtt &&
                           item.CollectionPointId != null && item.CollectionPoint!.IsEnabled &&
                           item.ServerConnectionId != null && item.ServerConnection!.IsEnabled)
            .ToListAsync(token);
        Dictionary<Guid, DateTimeOffset> servers = await db.ServerConnections.AsNoTracking()
            .Where(item => item.IsEnabled && item.AcquisitionType == AcquisitionServerCatalog.Mqtt)
            .ToDictionaryAsync(item => item.Id, item => item.UpdatedAt, token);
        Dictionary<Guid, (string Signature, ManagedDataDefinition[] Nodes)> desired = nodes
            .Where(node => servers.ContainsKey(node.ServerConnectionId!.Value))
            .GroupBy(node => node.ServerConnectionId!.Value)
            .ToDictionary(group => group.Key, group =>
            {
                ManagedDataDefinition[] ordered = group.OrderBy(node => node.Id).ToArray();
                string signature = JsonSerializer.Serialize(new
                {
                    Server = servers[group.Key],
                    Nodes = ordered.Select(node => new { node.Id, node.UpdatedAt }).ToArray()
                });
                return (signature, ordered);
            });

        foreach (Guid id in _workers.Keys.ToArray())
        {
            if (!desired.TryGetValue(id, out var entry) || _workers[id].Signature != entry.Signature ||
                _workers[id].Task.IsCompleted)
            {
                await _workers[id].StopAsync();
                _workers.Remove(id);
            }
        }

        foreach ((Guid id, var entry) in desired)
        {
            if (!_workers.ContainsKey(id))
            {
                CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                Task task = RunServerAsync(id, entry.Nodes, cancellation.Token);
                _workers.Add(id, new SubscriptionWorker(entry.Signature, cancellation, task));
            }
        }
    }

    private async Task RunServerAsync(Guid serverId, ManagedDataDefinition[] nodes, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await ConnectAndSubscribeAsync(serverId, nodes, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "MQTT 服务器 {ServerId} 连接或订阅失败，将重试。", serverId);
            }

            await Task.Delay(TimeSpan.FromSeconds(10), token);
        }
    }

    private async Task ConnectAndSubscribeAsync(Guid serverId, ManagedDataDefinition[] nodes, CancellationToken token)
    {
        ServerConnectionSettings? settings;
        await using (AsyncServiceScope scope = scopes.CreateAsyncScope())
        {
            settings = await scope.ServiceProvider.GetRequiredService<IAcquisitionServerConnectionResolver>()
                .ResolveAsync(serverId, AcquisitionServerCatalog.Mqtt, token);
        }

        if (settings is null || !Uri.TryCreate(settings.Address, UriKind.Absolute, out Uri? address) ||
            address.Scheme is not ("mqtt" or "mqtts") || address.UserInfo.Length != 0 ||
            address.AbsolutePath != "/")
        {
            throw new InvalidOperationException("MQTT 服务器地址或状态无效。");
        }

        MqttFactory factory = new();
        using IMqttClient client = factory.CreateMqttClient();
        client.ApplicationMessageReceivedAsync += message => HandleMessageAsync(serverId, settings, nodes, message, token);
        int port = address.Port > 0 ? address.Port : address.Scheme == "mqtts" ? 8883 : 1883;
        string configuredId = Get(settings.Configuration, "clientId", "dap");
        string prefix = new(configuredId.Where(char.IsAsciiLetterOrDigit).Take(5).ToArray());
        if (prefix.Length == 0)
        {
            prefix = "dap";
        }

        MqttClientOptionsBuilder builder = new MqttClientOptionsBuilder()
            .WithTcpServer(address.Host, port)
            .WithClientId($"{prefix}{serverId.ToString("N")[..8]}{_instance}")
            .WithCleanSession()
            .WithTimeout(TimeSpan.FromSeconds(10));
        if (address.Scheme == "mqtts")
        {
            builder.WithTlsOptions(tls => tls.UseTls());
        }

        string username = Get(settings.Configuration, "username", "");
        if (username.Length > 0)
        {
            builder.WithCredentials(username, Get(settings.Configuration, "password", ""));
        }

        await client.ConnectAsync(builder.Build(), token);
        foreach (IGrouping<string, ManagedDataDefinition> group in nodes.GroupBy(node => node.Identifier))
        {
            if (!IsExactTopic(group.Key))
            {
                logger.LogWarning("MQTT 节点主题无效或包含通配符，跳过订阅。");
                continue;
            }

            int qos = group.Select(node => ParseQos(node.ConfigurationJson)).Max();
            MqttClientSubscribeOptions subscription = factory.CreateSubscribeOptionsBuilder()
                .WithTopicFilter(filter => filter.WithTopic(group.Key)
                    .WithQualityOfServiceLevel((MqttQualityOfServiceLevel)qos))
                .Build();
            MqttClientSubscribeResult result = await client.SubscribeAsync(subscription, token);
            if (result.Items.Any(item => (int)item.ResultCode >= 128))
            {
                throw new InvalidOperationException("MQTT Broker 拒绝订阅主题。");
            }
        }

        logger.LogInformation("MQTT 服务器 {ServerId} 已连接并订阅节点主题。", serverId);
        while (client.IsConnected && !token.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), token);
        }
    }

    private async Task HandleMessageAsync(Guid serverId, ServerConnectionSettings settings,
        ManagedDataDefinition[] nodes, MqttApplicationMessageReceivedEventArgs message, CancellationToken token)
    {
        ArraySegment<byte> bytes = message.ApplicationMessage.PayloadSegment;
        if (bytes.Count > MaxPayloadBytes)
        {
            logger.LogWarning("MQTT 消息超过大小限制，已忽略。");
            return;
        }

        string payload = Encoding.UTF8.GetString(bytes);
        string valuePath = Get(settings.Configuration, "responseValuePath", "value");
        string timePath = Get(settings.Configuration, "responseTimestampPath", "timestamp");
        if (!HttpAcquisitionExecutor.TryParseSample(payload, valuePath, timePath, out decimal value,
                out DateTimeOffset? sampledAt) || sampledAt is null)
        {
            logger.LogWarning("MQTT 消息无法解析为数值和带时区的源时间，已忽略。");
            return;
        }

        foreach (ManagedDataDefinition snapshot in nodes.Where(node => node.Identifier == message.ApplicationMessage.Topic))
        {
            if (message.ApplicationMessage.Retain && !AcceptRetained(snapshot.ConfigurationJson))
            {
                continue;
            }

            try
            {
                await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                DataAcquisitionPlatformDbContext db = scope.ServiceProvider.GetRequiredService<DataAcquisitionPlatformDbContext>();
                bool unchanged = await db.ManagedDataDefinitions.AsNoTracking().AnyAsync(node =>
                    node.Id == snapshot.Id && node.IsEnabled && node.UpdatedAt == snapshot.UpdatedAt &&
                    node.CollectionPointId == snapshot.CollectionPointId && node.CollectionPoint!.IsEnabled &&
                    node.ServerConnectionId == serverId && node.ServerConnection!.IsEnabled &&
                    node.ServerConnection.UpdatedAt == settings.UpdatedAt, token);
                if (!unchanged)
                {
                    continue;
                }

                await scope.ServiceProvider.GetRequiredService<DataAcquisitionPlatformService>()
                    .IngestCollectionDataAsync(new IngestCollectionDataRequest(snapshot.Code, snapshot.Name,
                        value, snapshot.Unit, sampledAt.Value), token, snapshot.Id);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "MQTT 节点 {NodeId} 消息入库失败，该消息可能丢失。", snapshot.Id);
            }
        }
    }

    internal static bool IsExactTopic(string topic) =>
        !string.IsNullOrWhiteSpace(topic) && topic.IndexOfAny(['+', '#', '\0']) < 0;

    internal static int ParseQos(string json) =>
        int.TryParse(Get(Parse(json), "qos", "0"), out int qos) && qos is >= 0 and <= 2 ? qos : 0;

    private static bool AcceptRetained(string json) =>
        bool.TryParse(Get(Parse(json), "retain", "false"), out bool accept) && accept;

    private static Dictionary<string, string> Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string Get(IReadOnlyDictionary<string, string> values, string key, string fallback) =>
        values.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : fallback;

    private sealed record SubscriptionWorker(string Signature, CancellationTokenSource Cancellation, Task Task)
    {
        public async Task StopAsync()
        {
            await Cancellation.CancelAsync();
            try
            {
                await Task;
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                Cancellation.Dispose();
            }
        }
    }
}
