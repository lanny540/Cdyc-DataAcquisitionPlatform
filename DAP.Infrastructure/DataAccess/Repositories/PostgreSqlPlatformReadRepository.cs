using DAP.Core.Shared.Contracts;
using DAP.Infrastructure.DataAccess.Queries;
using Dapper;
using Npgsql;

namespace DAP.Infrastructure.DataAccess.Repositories;

/// <summary>
/// 提供基于 Dapper 的平台只读查询仓储。
/// </summary>
public sealed class PostgreSqlPlatformReadRepository : IPlatformReadRepository
{
    private readonly NpgsqlDataSource _dataSource;

    /// <summary>
    /// 初始化一个新的 <see cref="PostgreSqlPlatformReadRepository"/> 实例。
    /// </summary>
    /// <param name="dataSource">PostgreSQL 数据源。</param>
    public PostgreSqlPlatformReadRepository(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyCollection<CollectionPointDto>> GetCollectionPointsAsync(
        CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        IEnumerable<CollectionPointReadModel> items = await connection.QueryAsync<CollectionPointReadModel>(
            new CommandDefinition(
                PlatformReadSql.CollectionPoints,
                cancellationToken: cancellationToken));

        return items.Select(MapCollectionPoint).ToArray();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyCollection<ManagedDataDefinitionDto>> GetManagedDataDefinitionsAsync(
        CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        IEnumerable<ManagedDataDefinitionReadModel> items = await connection.QueryAsync<ManagedDataDefinitionReadModel>(
            new CommandDefinition(
                PlatformReadSql.ManagedDataDefinitions,
                cancellationToken: cancellationToken));

        return items.Select(MapManagedDataDefinition).ToArray();
    }

    /// <inheritdoc />
    public async Task<ManagedDataDefinitionDetailsDto?> GetManagedDataDefinitionDetailsAsync(
        Guid id,
        int historyLimit = 50,
        CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken);

        ManagedDataDefinitionReadModel? definition =
            await connection.QuerySingleOrDefaultAsync<ManagedDataDefinitionReadModel>(
                new CommandDefinition(
                    PlatformReadSql.ManagedDataDefinitionById,
                    new { Id = id },
                    cancellationToken: cancellationToken));

        if (definition is null)
        {
            return null;
        }

        if (definition.CollectionPointId is not { } pointId)
        {
            return new ManagedDataDefinitionDetailsDto(MapManagedDataDefinition(definition), null, null, []);
        }

        CollectionPointReadModel? collectionPoint =
            await connection.QuerySingleOrDefaultAsync<CollectionPointReadModel>(
                new CommandDefinition(
                    PlatformReadSql.CollectionPointById,
                    new { PointId = pointId },
                    cancellationToken: cancellationToken));

        IEnumerable<CollectionDataRecordReadModel> records =
            await connection.QueryAsync<CollectionDataRecordReadModel>(
                new CommandDefinition(
                    PlatformReadSql.CollectionDataByPointId,
                    new { PointId = pointId, Limit = Math.Max(1, historyLimit) },
                    cancellationToken: cancellationToken));

        CollectionDataRecordDto[] recentRecords = records.Select(MapCollectionDataRecord).ToArray();

        return new ManagedDataDefinitionDetailsDto(
            MapManagedDataDefinition(definition),
            collectionPoint is null ? null : MapCollectionPoint(collectionPoint),
            recentRecords.FirstOrDefault(),
            recentRecords);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyCollection<CollectionDataRecordDto>> GetCollectionDataAsync(
        int limit = 20,
        CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        IEnumerable<CollectionDataRecordReadModel> items = await connection.QueryAsync<CollectionDataRecordReadModel>(
            new CommandDefinition(
                PlatformReadSql.CollectionData,
                new { Limit = Math.Max(1, limit) },
                cancellationToken: cancellationToken));

        return items.Select(MapCollectionDataRecord).ToArray();
    }

    /// <inheritdoc />
    public async Task<DashboardOverviewDto> GetDashboardOverviewAsync(CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await _dataSource.OpenConnectionAsync(cancellationToken);

        // 汇总、最近十条采集记录与点位清单合并为一次多结果集往返：
        // 仪表板是常开页，三段各自开连接串行执行会把网络 RTT 叠满三份。
        using SqlMapper.GridReader multi = await connection.QueryMultipleAsync(
            new CommandDefinition(
                PlatformReadSql.DashboardOverview,
                new { Limit = 10 },
                cancellationToken: cancellationToken));

        DashboardSummaryModel summary = multi.ReadSingle<DashboardSummaryModel>();
        IReadOnlyCollection<CollectionDataRecordDto> latestRecords =
            (await multi.ReadAsync<CollectionDataRecordReadModel>())
            .Select(MapCollectionDataRecord).ToArray();
        IReadOnlyCollection<CollectionPointDto> collectionPoints =
            (await multi.ReadAsync<CollectionPointReadModel>())
            .Select(MapCollectionPoint).ToArray();

        return new DashboardOverviewDto(
            summary.TotalCollectionPoints,
            summary.OnlineCollectionPoints,
            summary.OfflineCollectionPoints,
            summary.LocalSourcedCollectionPoints,
            latestRecords,
            collectionPoints);
    }

    private sealed record DashboardSummaryModel(
        int TotalCollectionPoints,
        int OnlineCollectionPoints,
        int OfflineCollectionPoints,
        int LocalSourcedCollectionPoints);

    /// <summary>
    /// 采集点只读模型。
    /// 必须用属性 + init 而非定位 record：Dapper 构造函数匹配按列类型逐参数比对，
    /// Npgsql 10 对数组列的 GetFieldType 返回 System.Array，与构造参数 Guid[] 不相等
    /// 会导致整个构造函数匹配失败（运行时报「无匹配构造函数」）。
    /// setter 路径按列名赋值并对实际实例做 cast，不受该行为影响。
    /// </summary>
    private sealed class CollectionPointReadModel
    {
        public Guid Id { get; init; }
        public string Code { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string Protocol { get; init; } = string.Empty;
        public string Endpoint { get; init; } = string.Empty;
        public bool IsEnabled { get; init; }
        public string CommunicationStatus { get; init; } = string.Empty;
        public string Source { get; init; } = string.Empty;
        public string? LastError { get; init; }
        public DateTime UpdatedAt { get; init; }
        public Guid? OwnerDomainId { get; init; }
        public string? OwnerDomainName { get; init; }
        public Guid[] SharedDomainIds { get; init; } = [];
    }

    private sealed record CollectionDataRecordReadModel(
        Guid Id,
        Guid CollectionPointId,
        string CollectionPointCode,
        string CollectionPointName,
        string MetricName,
        decimal Value,
        string Unit,
        DateTime CollectedAt);

    private sealed record ManagedDataDefinitionReadModel(
        Guid Id,
        string Code,
        string Name,
        string AcquisitionType,
        string ConnectionAddress,
        string Identifier,
        string Department,
        string ProcessCode,
        string DataCategory,
        string Unit,
        string Description,
        string ConfigurationJson,
        string BusinessTagsJson,
        int CollectionIntervalSeconds,
        bool IsEnabled,
        DateTime UpdatedAt,
        Guid? ServerConnectionId,
        string? ServerName,
        Guid? CollectionPointId);

    private static CollectionPointDto MapCollectionPoint(CollectionPointReadModel item)
    {
        return new CollectionPointDto(
            item.Id,
            item.Code,
            item.Name,
            item.Protocol,
            item.Endpoint,
            item.IsEnabled,
            item.CommunicationStatus,
            item.Source,
            item.LastError,
            new DateTimeOffset(DateTime.SpecifyKind(item.UpdatedAt, DateTimeKind.Utc)),
            item.OwnerDomainId,
            item.OwnerDomainName,
            item.SharedDomainIds);
    }

    private static CollectionDataRecordDto MapCollectionDataRecord(CollectionDataRecordReadModel item)
    {
        return new CollectionDataRecordDto(
            item.Id,
            item.CollectionPointId,
            item.CollectionPointCode,
            item.CollectionPointName,
            item.MetricName,
            item.Value,
            item.Unit,
            new DateTimeOffset(DateTime.SpecifyKind(item.CollectedAt, DateTimeKind.Utc)));
    }

    private static ManagedDataDefinitionDto MapManagedDataDefinition(ManagedDataDefinitionReadModel item)
    {
        return new ManagedDataDefinitionDto(
            item.Id,
            item.Code,
            item.Name,
            item.AcquisitionType,
            item.ConnectionAddress,
            item.Identifier,
            item.Department,
            item.ProcessCode,
            item.DataCategory,
            item.Unit,
            item.Description,
            item.ConfigurationJson,
            item.BusinessTagsJson,
            item.CollectionIntervalSeconds,
            item.IsEnabled,
            new DateTimeOffset(DateTime.SpecifyKind(item.UpdatedAt, DateTimeKind.Utc)),
            item.ServerConnectionId,
            item.ServerName,
            item.CollectionPointId);
    }
}
