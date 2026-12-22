using System.Buffers.Binary;
using System.Globalization;
using System.Net.Sockets;
using System.Text.Json;
using DAP.Core.Domain.Entities;
using DAP.Core.Domain.Services;
using DAP.Core.Shared.Catalog;
using DAP.Core.Shared.Contracts;
using DAP.Infrastructure.DataAccess.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DAP.Presentation.BlazorWeb.Services;

/// <summary>使用 Modbus TCP 读取单个寄存器值；时间记录为平台读取完成时间。</summary>
public sealed class ModbusAcquisitionExecutor(
    IAcquisitionServerConnectionResolver resolver,
    IDataAcquisitionPlatformService platformService,
    DataAcquisitionPlatformDbContext db) : IAcquisitionExecutor
{
    public string AcquisitionType => AcquisitionServerCatalog.Modbus;

    public async Task<ManagedDataExecutionResultDto> ExecuteAsync(ManagedDataDefinition definition, string executionMode,
        bool persistRecord, CancellationToken cancellationToken)
    {
        ServerConnectionSettings? settings = definition.ServerConnectionId is { } id
            ? await resolver.ResolveAsync(id, AcquisitionType, cancellationToken) : null;
        if (settings is null)
        {
            return Fail("节点未绑定可用的 Modbus 服务器。");
        }

        if (settings.Configuration.TryGetValue("protocolVariant", out string? variant) &&
            !string.IsNullOrWhiteSpace(variant) && !variant.Equals("TCP", StringComparison.OrdinalIgnoreCase))
        {
            return Fail("当前仅支持 Modbus TCP，串口 RTU 暂不支持采集。");
        }

        Dictionary<string, string>? node;
        try
        {
            node = JsonSerializer.Deserialize<Dictionary<string, string>>(definition.ConfigurationJson);
        }
        catch (JsonException)
        {
            return Fail("Modbus 节点配置格式不正确。");
        }

        if (node is null)
        {
            return Fail("Modbus 节点配置格式不正确。");
        }

        if (!ModbusTcpReader.TryCreateRequest(settings.Address, settings.Configuration, node,
                definition.Identifier, out ModbusReadRequest? request, out string error))
        {
            return Fail(error);
        }

        decimal value = await ModbusTcpReader.ReadAsync(request!, cancellationToken);
        DateTimeOffset sampledAt = DateTimeOffset.UtcNow;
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
                definition.Code, definition.Name, value, definition.Unit, sampledAt), cancellationToken,
                definition.Id);
        }

        return new ManagedDataExecutionResultDto(definition.Id, definition.Code, definition.Name,
            definition.AcquisitionType, executionMode, true, "Modbus TCP", settings.Address,
            definition.Identifier, value, definition.Unit, sampledAt, "{}",
            persistRecord ? "Modbus TCP 采集成功，时间为平台读取时间。" : "Modbus TCP 调试读取成功。",
            DateTimeOffset.UtcNow, saved);

        ManagedDataExecutionResultDto Fail(string message) =>
            ManagedDataExecutionService.Failure(definition, executionMode, message);
    }
}

internal sealed record ModbusReadRequest(string Host, int Port, byte UnitId, byte Function, ushort Address,
    string DataType, bool ReverseWords, decimal Scale);

internal static class ModbusTcpReader
{
    internal static bool TryCreateRequest(string address, IReadOnlyDictionary<string, string> server,
        IReadOnlyDictionary<string, string> node, string identifier, out ModbusReadRequest? request,
        out string error)
    {
        request = null;
        error = "Modbus TCP 配置无效，请检查地址、从站、寄存器和数据类型。";
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) || uri.Scheme != "tcp" ||
            uri.Port is <= 0 or > 65535 || uri.UserInfo.Length > 0 || uri.AbsolutePath != "/" ||
            !int.TryParse(identifier, NumberStyles.None, CultureInfo.InvariantCulture, out int register) ||
            !byte.TryParse(Get(node, "slaveId", Get(server, "unitId", "1")), out byte unit) ||
            unit is < 1 or > 247 ||
            !byte.TryParse(Get(node, "functionCode", "3"), out byte function) || function is not (3 or 4) ||
            !decimal.TryParse(Get(node, "scale", "1"), NumberStyles.Float, CultureInfo.InvariantCulture,
                out decimal scale))
        {
            return false;
        }

        if (register is >= 40001 and <= 49999)
        {
            if (function != 3)
            {
                return false;
            }

            register -= 40001;
        }

        string type = Get(node, "registerDataType", "UInt16");
        string order = Get(node, "wordOrder", "BigEndian");
        int count = RegisterCount(type);
        if (register < 0 || count == 0 || register + count > 65536 ||
            order is not ("BigEndian" or "LittleEndian"))
        {
            return false;
        }

        request = new ModbusReadRequest(uri.Host, uri.Port, unit, function, (ushort)register, type,
            order == "LittleEndian", scale);
        return true;
    }

    internal static async Task<decimal> ReadAsync(ModbusReadRequest request, CancellationToken token)
    {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        using TcpClient client = new();
        await client.ConnectAsync(request.Host, request.Port, deadline.Token);
        using NetworkStream stream = client.GetStream();
        byte[] query = new byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(query.AsSpan(0, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(query.AsSpan(4, 2), 6);
        query[6] = request.UnitId;
        query[7] = request.Function;
        BinaryPrimitives.WriteUInt16BigEndian(query.AsSpan(8, 2), request.Address);
        int count = RegisterCount(request.DataType);
        BinaryPrimitives.WriteUInt16BigEndian(query.AsSpan(10, 2), (ushort)count);
        await stream.WriteAsync(query, deadline.Token);
        byte[] header = new byte[7];
        await stream.ReadExactlyAsync(header, deadline.Token);
        int length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4, 2));
        if (BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(0, 2)) != 1 ||
            BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2, 2)) != 0 ||
            header[6] != request.UnitId || length is < 3 or > 254)
        {
            throw new CollectionDataRejectedException("Modbus 响应报文头无效。");
        }

        byte[] payload = new byte[length - 1];
        await stream.ReadExactlyAsync(payload, deadline.Token);
        if (payload[0] == (request.Function | 0x80))
        {
            throw new CollectionDataRejectedException($"Modbus 设备返回异常码 {payload[1]}。");
        }

        if (payload[0] != request.Function || payload[1] != count * 2 || payload.Length != 2 + count * 2)
        {
            throw new CollectionDataRejectedException("Modbus 响应的寄存器数量或功能码不正确。");
        }

        byte[] bytes = payload[2..];
        if (request.ReverseWords)
        {
            for (int left = 0, right = bytes.Length - 2; left < right; left += 2, right -= 2)
            {
                (bytes[left], bytes[right]) = (bytes[right], bytes[left]);
                (bytes[left + 1], bytes[right + 1]) = (bytes[right + 1], bytes[left + 1]);
            }
        }

        try
        {
            decimal value = request.DataType switch
            {
                "Int16" => BinaryPrimitives.ReadInt16BigEndian(bytes),
                "UInt16" => BinaryPrimitives.ReadUInt16BigEndian(bytes),
                "Int32" => BinaryPrimitives.ReadInt32BigEndian(bytes),
                "UInt32" => BinaryPrimitives.ReadUInt32BigEndian(bytes),
                "Float32" => (decimal)BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(bytes)),
                "Float64" => (decimal)BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64BigEndian(bytes)),
                _ => throw new CollectionDataRejectedException("不支持的 Modbus 数据类型。")
            };
            return checked(value * request.Scale);
        }
        catch (OverflowException)
        {
            throw new CollectionDataRejectedException("Modbus 数值超出可用范围或不是有限数值。");
        }
    }

    private static int RegisterCount(string type) => type switch
    {
        "Int16" or "UInt16" => 1,
        "Int32" or "UInt32" or "Float32" => 2,
        "Float64" => 4,
        _ => 0
    };

    private static string Get(IReadOnlyDictionary<string, string> values, string key, string fallback) =>
        values.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : fallback;
}
