using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DAP.Core.Domain.Entities;
using DAP.Core.Domain.Services;
using DAP.Core.Shared.Catalog;
using DAP.Core.Shared.Contracts;
using DAP.Infrastructure.DataAccess.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DAP.Presentation.BlazorWeb.Services;

/// <summary>按明确的 JSON 路径读取 HTTP 快照，不推断历史补采能力。</summary>
public sealed class HttpAcquisitionExecutor(
    IAcquisitionServerConnectionResolver resolver,
    IDataAcquisitionPlatformService platformService,
    IHttpClientFactory clients,
    DataAcquisitionPlatformDbContext db) : IAcquisitionExecutor
{
    public const string HttpClientName = "HttpAcquisition";
    private const int MaxPayloadBytes = 1024 * 1024;
    public string AcquisitionType => AcquisitionServerCatalog.HttpApi;

    public async Task<ManagedDataExecutionResultDto> ExecuteAsync(ManagedDataDefinition definition, string executionMode,
        bool persistRecord, CancellationToken cancellationToken)
    {
        ServerConnectionSettings? settings = definition.ServerConnectionId is { } id
            ? await resolver.ResolveAsync(id, AcquisitionType, cancellationToken) : null;
        if (settings is null)
        {
            return Fail("节点未绑定可用的 HTTP API 服务器，请检查绑定与启用状态。");
        }

        Dictionary<string, string>? node = ParseNodeConfiguration(definition.ConfigurationJson);
        if (node is null || !node.TryGetValue("apiPath", out string? path) || string.IsNullOrWhiteSpace(path))
        {
            return Fail("HTTP 节点接口路径未配置或配置格式不正确。");
        }

        path = path.Replace("{identifier}", Uri.EscapeDataString(definition.Identifier), StringComparison.Ordinal);
        if (!TryCreateTarget(settings.Address, path, out Uri? target))
        {
            return Fail("HTTP 接口路径必须是当前服务器的相对路径。");
        }

        string method = Get(settings.Configuration, "httpMethod", "GET").ToUpperInvariant();
        if (method is not ("GET" or "POST"))
        {
            return Fail("HTTP 采集仅支持 GET 或 POST。");
        }

        using HttpClient client = CreateClient(settings.Configuration);
        using HttpRequestMessage request = new(new HttpMethod(method), target);
        ApplyAuthentication(request, settings.Configuration);
        if (method == "POST")
        {
            string template = Get(settings.Configuration, "requestBody", "{}");
            string escaped = JsonSerializer.Serialize(definition.Identifier);
            string body = template.Replace("{identifier}", escaped[1..^1], StringComparison.Ordinal);
            try
            {
                using JsonDocument _ = JsonDocument.Parse(body);
            }
            catch (JsonException)
            {
                return Fail("HTTP 请求体模板不是有效的 JSON。");
            }

            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        int timeout = int.TryParse(Get(settings.Configuration, "timeoutSeconds", "15"), out int seconds)
            ? Math.Clamp(seconds, 1, 300) : 15;
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(timeout));
        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
            deadline.Token);
        if (!response.IsSuccessStatusCode)
        {
            return Fail($"HTTP 采集接口返回状态码 {(int)response.StatusCode}。");
        }

        string payload = await ReadPayloadAsync(response.Content, deadline.Token);
        string valuePath = Get(settings.Configuration, "responseValuePath", definition.Identifier);
        string timePath = Get(settings.Configuration, "responseTimestampPath", string.Empty);
        if (!TryParseSample(payload, valuePath, timePath, out decimal value, out DateTimeOffset? sampledAt))
        {
            return Fail("HTTP 响应无法按配置解析数值或源时间。");
        }

        if (persistRecord && sampledAt is null)
        {
            return Fail("HTTP 采集入库必须配置含时区的源时间路径。");
        }

        CollectionDataRecordDto? saved = null;
        if (persistRecord)
        {
            bool unchanged = await db.ManagedDataDefinitions.AsNoTracking().AnyAsync(item =>
                item.Id == definition.Id && item.IsEnabled && item.CollectionPointId == definition.CollectionPointId &&
                item.ServerConnectionId == definition.ServerConnectionId && item.UpdatedAt == definition.UpdatedAt &&
                item.ServerConnection!.IsEnabled && item.ServerConnection.UpdatedAt == settings.UpdatedAt,
                cancellationToken);
            if (!unchanged)
            {
                return Fail("采集节点或服务器配置已变更，本次未入库。");
            }

            saved = await platformService.IngestCollectionDataAsync(new IngestCollectionDataRequest(
                definition.Code, definition.Name, value, definition.Unit, sampledAt!.Value), cancellationToken,
                definition.Id);
        }

        return new ManagedDataExecutionResultDto(definition.Id, definition.Code, definition.Name,
            definition.AcquisitionType, executionMode, true, "HTTP", target!.GetLeftPart(UriPartial.Path),
            definition.Identifier, value, definition.Unit, sampledAt, payload,
            persistRecord ? "HTTP 快照采集成功。" : "HTTP 快照调试读取成功。", DateTimeOffset.UtcNow, saved);

        ManagedDataExecutionResultDto Fail(string message) =>
            ManagedDataExecutionService.Failure(definition, executionMode, message);
    }

    private HttpClient CreateClient(IReadOnlyDictionary<string, string> configuration)
    {
        if (bool.TryParse(Get(configuration, "ignoreCertificateErrors", "false"), out bool ignore) && ignore)
        {
            return new HttpClient(new HttpClientHandler
            {
                AllowAutoRedirect = false,
                ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
            }) { Timeout = Timeout.InfiniteTimeSpan };
        }

        return clients.CreateClient(HttpClientName);
    }

    private static void ApplyAuthentication(HttpRequestMessage request, IReadOnlyDictionary<string, string> settings)
    {
        string apiKey = Get(settings, "apiKey", string.Empty);
        string token = Get(settings, "authToken", string.Empty);
        if (apiKey.Length > 0)
        {
            request.Headers.TryAddWithoutValidation("X-Api-Key", apiKey);
        }

        if (token.Length > 0)
        {
            request.Headers.TryAddWithoutValidation(Get(settings, "authHeaderName", "Authorization"), $"Bearer {token}");
        }
    }

    private static bool TryCreateTarget(string address, string path, out Uri? target)
    {
        target = null;
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? baseUri) ||
            baseUri.Scheme is not ("http" or "https") || baseUri.UserInfo.Length > 0 ||
            !path.StartsWith('/') || path.StartsWith("//", StringComparison.Ordinal) || path.Contains('\\'))
        {
            return false;
        }

        return Uri.TryCreate(baseUri, path, out target) && target.Scheme == baseUri.Scheme &&
               target.Host == baseUri.Host && target.Port == baseUri.Port;
    }

    private static async Task<string> ReadPayloadAsync(HttpContent content, CancellationToken token)
    {
        if (content.Headers.ContentLength > MaxPayloadBytes)
        {
            throw new CollectionDataRejectedException("HTTP 响应超过允许的大小。");
        }

        await using Stream stream = await content.ReadAsStreamAsync(token);
        using MemoryStream buffer = new();
        byte[] chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, token)) > 0)
        {
            if (buffer.Length + read > MaxPayloadBytes)
            {
                throw new CollectionDataRejectedException("HTTP 响应超过允许的大小。");
            }

            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    internal static bool TryParseSample(string payload, string valuePath, string timePath, out decimal value,
        out DateTimeOffset? time)
    {
        value = 0;
        time = null;
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            if (!TryReadPath(document.RootElement, valuePath, out JsonElement element) ||
                !decimal.TryParse(element.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                return false;
            }

            if (timePath.Length == 0)
            {
                return true;
            }

            if (!TryReadPath(document.RootElement, timePath, out JsonElement timestamp) ||
                timestamp.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            string text = timestamp.GetString() ?? string.Empty;
            if (!Regex.IsMatch(text, @"(?:Z|[+-]\d{2}:\d{2})$", RegexOptions.IgnoreCase,
                    TimeSpan.FromMilliseconds(100)) ||
                !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset parsed))
            {
                return false;
            }

            time = parsed.ToUniversalTime();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryReadPath(JsonElement root, string path, out JsonElement result)
    {
        result = root;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        foreach (string segment in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty(segment, out JsonElement property))
            {
                result = property;
            }
            else if (result.ValueKind == JsonValueKind.Array && int.TryParse(segment, out int index) &&
                     index >= 0 && index < result.GetArrayLength())
            {
                result = result[index];
            }
            else
            {
                return false;
            }
        }

        return true;
    }

    private static Dictionary<string, string>? ParseNodeConfiguration(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Get(IReadOnlyDictionary<string, string> values, string key, string fallback) =>
        values.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : fallback;
}
