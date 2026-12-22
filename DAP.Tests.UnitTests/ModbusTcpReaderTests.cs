using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using DAP.Core.Domain.Entities;
using DAP.Core.Domain.Services;
using DAP.Core.Shared.Catalog;
using DAP.Infrastructure.DataAccess.Persistence;
using DAP.Infrastructure.DataAccess.Repositories;
using DAP.Infrastructure.DataAccess.Services;
using DAP.Presentation.BlazorWeb.Security;
using DAP.Presentation.BlazorWeb.Services;
using DAP.Tests.UnitTests.TestDoubles;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace DAP.Tests.UnitTests;

public sealed class ModbusTcpReaderTests
{
    [Fact]
    public async Task Executor_ReadsAndStoresBoundNode()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task server = ServeAsync(listener, [3, 2, 0, 42], _ => { });
        using SqliteTestDatabase database = new();
        using DataAcquisitionPlatformDbContext db = database.CreateContext();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string address = $"tcp://127.0.0.1:{port}";
        ServerConnection connection = new()
        {
            Id = Guid.NewGuid(), Code = "MODBUS", DisplayName = "Modbus",
            AcquisitionType = AcquisitionServerCatalog.Modbus, Address = address,
            IsEnabled = true, UpdatedAt = now, ConfigurationJson = "{}"
        };
        CollectionPoint point = new()
        {
            Id = Guid.NewGuid(), Code = "MODBUS_P", Name = "功率", Protocol = AcquisitionServerCatalog.Modbus,
            Endpoint = address, IsEnabled = true, UpdatedAt = now
        };
        ManagedDataDefinition node = new()
        {
            Id = Guid.NewGuid(), Code = point.Code, Name = point.Name, Identifier = "40001",
            AcquisitionType = AcquisitionServerCatalog.Modbus, ConnectionAddress = address,
            CollectionPoint = point, ServerConnection = connection, Department = "钞纸", ProcessCode = "P",
            DataCategory = "电力", Unit = "kW", IsEnabled = true, UpdatedAt = now, ConfigurationJson = "{}"
        };
        db.ManagedDataDefinitions.Add(node);
        await db.SaveChangesAsync();
        DataAcquisitionPlatformService writer = new(db, new PostgreSqlCollectionPointRepository(db),
            new PostgreSqlManagedDataDefinitionRepository(db), new PostgreSqlCollectionDataRecordRepository(db), null!);
        ModbusAcquisitionExecutor executor = new(new AcquisitionServerConnectionResolver(db,
            new PlatformSecretProtector(new EphemeralDataProtectionProvider())), writer, db);

        var result = await executor.ExecuteAsync(node, "Collect", true, CancellationToken.None);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(42m, result.SavedRecord!.Value);
        Assert.Equal(42m, (await db.CollectionDataRecords.SingleAsync()).Value);
        await server;
    }

    [Fact]
    public async Task ReadAsync_ReadsHoldingRegisterAndAppliesScale()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task server = ServeAsync(listener, [3, 2, 0, 1234 / 10], request =>
        {
            Assert.Equal(3, request[7]);
            Assert.Equal(0, BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(8, 2)));
            Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(10, 2)));
        });
        Assert.True(ModbusTcpReader.TryCreateRequest($"tcp://127.0.0.1:{port}",
            new Dictionary<string, string>(), new Dictionary<string, string> { ["scale"] = "0.1" },
            "40001", out ModbusReadRequest? request, out _));

        Assert.Equal(12.3m, await ModbusTcpReader.ReadAsync(request!, CancellationToken.None));
        await server;
    }

    [Fact]
    public async Task ReadAsync_RespectsWordOrderAndInputRegisterFunction()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task server = ServeAsync(listener, [4, 4, 0, 0, 0x3f, 0x80], query => Assert.Equal(4, query[7]));
        ModbusReadRequest request = new("127.0.0.1", port, 1, 4, 12, "Float32", true, 2m);

        Assert.Equal(2m, await ModbusTcpReader.ReadAsync(request, CancellationToken.None));
        await server;
    }

    [Theory]
    [InlineData("tcp://localhost:502", "40001", "4", "UInt16")]
    [InlineData("tcp://localhost:502", "65535", "3", "Float32")]
    [InlineData("http://localhost:502", "1", "3", "UInt16")]
    [InlineData("tcp://localhost:502", "1", "3", "Bool")]
    public void TryCreateRequest_RejectsAmbiguousOrUnsupportedSettings(string address, string register,
        string function, string type)
    {
        Assert.False(ModbusTcpReader.TryCreateRequest(address, new Dictionary<string, string>(),
            new Dictionary<string, string> { ["functionCode"] = function, ["registerDataType"] = type },
            register, out _, out _));
    }

    [Fact]
    public async Task ReadAsync_RejectsModbusExceptionResponse()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task server = ServeAsync(listener, [0x83, 2], _ => { });
        ModbusReadRequest request = new("127.0.0.1", port, 1, 3, 0, "UInt16", false, 1m);
        CollectionDataRejectedException error = await Assert.ThrowsAsync<CollectionDataRejectedException>(() =>
            ModbusTcpReader.ReadAsync(request, CancellationToken.None));
        Assert.Contains("异常码 2", error.UserMessage);
        await server;
    }

    private static async Task ServeAsync(TcpListener listener, byte[] payload, Action<byte[]> inspect)
    {
        using TcpClient client = await listener.AcceptTcpClientAsync();
        using NetworkStream stream = client.GetStream();
        byte[] request = new byte[12];
        await stream.ReadExactlyAsync(request);
        inspect(request);
        byte[] header = [0, 1, 0, 0, 0, (byte)(payload.Length + 1), request[6]];
        await stream.WriteAsync(header);
        await stream.WriteAsync(payload);
    }
}
