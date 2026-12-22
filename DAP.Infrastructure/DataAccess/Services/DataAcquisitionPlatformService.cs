using System.Text.Json;
using DAP.Core.Domain.Entities;
using DAP.Core.Domain.Services;
using DAP.Core.Shared.Catalog;
using DAP.Core.Shared.Contracts;
using DAP.Infrastructure.DataAccess.Persistence;
using DAP.Infrastructure.DataAccess.Persistence.Configurations;
using DAP.Infrastructure.DataAccess.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace DAP.Infrastructure.DataAccess.Services;

/// <summary>
/// 提供采集平台业务编排服务。
/// </summary>
public sealed class DataAcquisitionPlatformService : IDataAcquisitionPlatformService
{
    /// <summary>
    /// 客户端一次性同步采集点的数量上限。
    /// </summary>
    private const int MaxLocalSyncPoints = 2000;

    private readonly DataAcquisitionPlatformDbContext _dbContext;
    private readonly ICollectionPointRepository _collectionPointRepository;
    private readonly IManagedDataDefinitionRepository _managedDataDefinitionRepository;
    private readonly ICollectionDataRecordRepository _collectionDataRecordRepository;
    private readonly IPlatformReadRepository _platformReadRepository;

    /// <summary>
    /// 初始化一个新的 <see cref="DataAcquisitionPlatformService"/> 实例。
    /// </summary>
    public DataAcquisitionPlatformService(
        DataAcquisitionPlatformDbContext dbContext,
        ICollectionPointRepository collectionPointRepository,
        IManagedDataDefinitionRepository managedDataDefinitionRepository,
        ICollectionDataRecordRepository collectionDataRecordRepository,
        IPlatformReadRepository platformReadRepository)
    {
        _dbContext = dbContext;
        _collectionPointRepository = collectionPointRepository;
        _managedDataDefinitionRepository = managedDataDefinitionRepository;
        _collectionDataRecordRepository = collectionDataRecordRepository;
        _platformReadRepository = platformReadRepository;
    }

    /// <inheritdoc />
    public Task<DashboardOverviewDto> GetDashboardOverviewAsync(CancellationToken cancellationToken = default)
    {
        return _platformReadRepository.GetDashboardOverviewAsync(cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyCollection<CollectionPointDto>> GetCollectionPointsAsync(
        CancellationToken cancellationToken = default)
    {
        return _platformReadRepository.GetCollectionPointsAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<CollectionPointDto> UpsertCollectionPointAsync(
        CollectionPointUpsertRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateCollectionPointRequest(request);

        string normalizedCode = NormalizeCode(request.Code);
        CollectionPoint? existingPoint = request.Id.HasValue
            ? await _collectionPointRepository.GetByIdAsync(request.Id.Value, cancellationToken)
            : null;

        existingPoint ??= await _collectionPointRepository.GetByCodeAsync(normalizedCode, cancellationToken);
        if (existingPoint is not null &&
            (existingPoint.Code != normalizedCode || existingPoint.Name != request.Name.Trim() ||
             existingPoint.Protocol != request.Protocol.Trim() || existingPoint.Endpoint != request.Endpoint.Trim()) &&
            await HasActiveDefinitionAsync(existingPoint.Id, cancellationToken))
        {
            throw new CollectionPointConflictException("该点位已有采集节点，请在采集配置中修改编码、名称、协议或地址。");
        }

        BusinessDomain? owner = await ResolvePointOwnerAsync(
            request.OwnerDomainId, existingPoint?.OwnerDomainId, cancellationToken);
        Guid pointId = existingPoint?.Id ?? request.Id ?? Guid.NewGuid();
        Guid[] sharedDomains = await UpdatePointSharesAsync(
            pointId, request.SharedDomainIds,
            existingPoint is not null, cancellationToken);

        string source = NormalizeSource(request.Source);
        DateTimeOffset updatedAt = DateTimeOffset.UtcNow;

        if (existingPoint is null)
        {
            existingPoint = new CollectionPoint
            {
                Id = pointId,
                Code = normalizedCode,
                Name = request.Name.Trim(),
                Protocol = request.Protocol.Trim(),
                Endpoint = request.Endpoint.Trim(),
                IsEnabled = request.IsEnabled,
                CommunicationStatus = ResolveCommunicationStatus(null, request.IsEnabled),
                Source = source,
                UpdatedAt = updatedAt
            };

            await _collectionPointRepository.AddAsync(existingPoint, cancellationToken);
        }
        else
        {
            existingPoint.Code = normalizedCode;
            existingPoint.Name = request.Name.Trim();
            existingPoint.Protocol = request.Protocol.Trim();
            existingPoint.Endpoint = request.Endpoint.Trim();
            existingPoint.IsEnabled = request.IsEnabled;
            existingPoint.Source = source;
            existingPoint.CommunicationStatus =
                ResolveCommunicationStatus(existingPoint.CommunicationStatus, request.IsEnabled);
            existingPoint.UpdatedAt = updatedAt;
        }

        existingPoint.OwnerDomainId = owner?.Id;
        await SaveChangesAsync(normalizedCode, "采集点编码", cancellationToken);
        return MapCollectionPoint(existingPoint, owner?.Name, sharedDomains);
    }

    private async Task<Guid[]> UpdatePointSharesAsync(Guid pointId, IReadOnlyCollection<Guid>? requested,
        bool pointExists, CancellationToken cancellationToken)
    {
        DbSet<CollectionPointDomainShare> shares = _dbContext.Set<CollectionPointDomainShare>();
        List<CollectionPointDomainShare> existing = pointExists
            ? await shares.Where(share => share.CollectionPointId == pointId).ToListAsync(cancellationToken)
            : [];
        if (requested is null)
        {
            return existing.Select(share => share.DomainId).ToArray();
        }

        HashSet<Guid> selected = requested.ToHashSet();
        Guid[] added = selected.Except(existing.Select(share => share.DomainId)).ToArray();
        if (added.Length > 0 && await _dbContext.BusinessDomains.CountAsync(
                domain => added.Contains(domain.Id) && domain.IsEnabled && !domain.IsSystem, cancellationToken) !=
            added.Length)
        {
            throw new InvalidCollectionPointDomainException();
        }

        shares.RemoveRange(existing.Where(share => !selected.Contains(share.DomainId)));
        shares.AddRange(
            added.Select(id => new CollectionPointDomainShare { CollectionPointId = pointId, DomainId = id }));
        return selected.ToArray();
    }

    private async Task<BusinessDomain?> ResolvePointOwnerAsync(
        Guid? requestedId, Guid? currentId, CancellationToken cancellationToken)
    {
        Guid? domainId = requestedId ?? currentId;
        if (domainId is null || domainId == Guid.Empty)
        {
            return null;
        }

        BusinessDomain? domain = await _dbContext.BusinessDomains.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == domainId && !item.IsSystem, cancellationToken);
        if (domain is null || (!domain.IsEnabled && domain.Id != currentId))
        {
            throw new InvalidCollectionPointDomainException();
        }

        return domain;
    }

    /// <inheritdoc />
    public async Task<bool> DeleteCollectionPointAsync(Guid id, CancellationToken cancellationToken = default)
    {
        CollectionPoint? collectionPoint = await _collectionPointRepository.GetByIdAsync(id, cancellationToken);
        if (collectionPoint is null)
        {
            return false;
        }

        const string nodeConflict = "该点位仍关联采集节点，请先归档节点；暂停采集请使用停用功能。";
        if (await HasActiveDefinitionAsync(id, cancellationToken))
        {
            throw new CollectionPointConflictException(nodeConflict);
        }

        const string historyConflict = "该点位已有采集历史，不能删除。停止采集请改为停用点位。";
        if (await _dbContext.CollectionDataRecords.AnyAsync(record => record.CollectionPointId == id,
                cancellationToken))
        {
            throw new CollectionPointConflictException(historyConflict);
        }

        _collectionPointRepository.Remove(collectionPoint);
        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                                           {
                                               SqlState: PostgresErrorCodes.ForeignKeyViolation,
                                               ConstraintName: CollectionDataRecordConfiguration.PointForeignKey
                                           })
        {
            throw new CollectionPointConflictException(historyConflict);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                                           {
                                               SqlState: PostgresErrorCodes.ForeignKeyViolation,
                                               ConstraintName: ManagedDataDefinitionConfiguration.PointForeignKey
                                           })
        {
            throw new CollectionPointConflictException(nodeConflict);
        }

        return true;
    }

    private Task<bool> HasActiveDefinitionAsync(Guid pointId, CancellationToken cancellationToken)
    {
        return _dbContext.ManagedDataDefinitions.AnyAsync(definition => definition.CollectionPointId == pointId,
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyCollection<ManagedDataDefinitionDto>> GetManagedDataDefinitionsAsync(
        CancellationToken cancellationToken = default)
    {
        return _platformReadRepository.GetManagedDataDefinitionsAsync(cancellationToken);
    }

    /// <inheritdoc />
    public Task<ManagedDataDefinitionDetailsDto?> GetManagedDataDefinitionDetailsAsync(
        Guid id,
        int historyLimit = 50,
        CancellationToken cancellationToken = default)
    {
        return _platformReadRepository.GetManagedDataDefinitionDetailsAsync(id, historyLimit, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ManagedDataDefinitionDto> UpsertManagedDataDefinitionAsync(
        ManagedDataDefinitionUpsertRequest request,
        CancellationToken cancellationToken = default)
    {
        string normalizedCode = NormalizeCode(request.Code);
        ManagedDataDefinition? existingDefinition = request.Id.HasValue
            ? await _managedDataDefinitionRepository.GetByIdAsync(request.Id.Value, cancellationToken)
            : null;

        existingDefinition ??= await _managedDataDefinitionRepository.GetByCodeAsync(normalizedCode, cancellationToken);
        bool isNew = existingDefinition is null;

        // 请求来自 JSON：非必填字符串缺失时是 null 而不是空串，
        // 直接 .Trim() 会在校验之前抛 NullReferenceException（表现为 500 而不是中文校验提示）。
        string name = request.Name?.Trim() ?? string.Empty;
        string identifier = request.Identifier?.Trim() ?? string.Empty;
        string department = request.Department?.Trim() ?? string.Empty;
        string processCode = request.ProcessCode?.Trim() ?? string.Empty;
        string dataCategory = request.DataCategory?.Trim() ?? string.Empty;
        string unit = request.Unit?.Trim() ?? string.Empty;
        string description = request.Description?.Trim() ?? string.Empty;

        // 选择采集服务器后，采集方式与连接地址由服务器决定，节点只需补充自身采集信息。
        ServerConnection? boundServer = await ResolveBoundServerAsync(
            request.ServerConnectionId ?? existingDefinition?.ServerConnectionId, cancellationToken);
        (string acquisitionType, string connectionAddress) = ResolveAcquisitionTarget(request, boundServer);

        ValidateManagedDataDefinitionRequest(request, acquisitionType, connectionAddress);

        Dictionary<string, string> nodeConfiguration = ParseJsonDictionary(request.ConfigurationJson);
        IReadOnlyCollection<string> nodeErrors = AcquisitionServerCatalog.ValidateNode(
            acquisitionType, identifier, nodeConfiguration);
        if (nodeErrors.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", nodeErrors));
        }

        DateTimeOffset updatedAt = DateTimeOffset.UtcNow;
        Guid? serverConnectionId = boundServer?.Id ?? request.ServerConnectionId;

        if (existingDefinition is null)
        {
            existingDefinition = new ManagedDataDefinition
            {
                Id = request.Id ?? Guid.NewGuid(),
                Code = normalizedCode,
                Name = name,
                AcquisitionType = acquisitionType,
                ConnectionAddress = connectionAddress,
                ServerConnectionId = serverConnectionId,
                Identifier = identifier,
                Department = department,
                ProcessCode = processCode,
                DataCategory = dataCategory,
                Unit = unit,
                Description = description,
                ConfigurationJson = NormalizeJsonOrEmptyObject(request.ConfigurationJson),
                BusinessTagsJson = NormalizeJsonOrEmptyObject(request.BusinessTagsJson),
                CollectionIntervalSeconds = request.CollectionIntervalSeconds,
                IsEnabled = request.IsEnabled,
                UpdatedAt = updatedAt
            };

            await _managedDataDefinitionRepository.AddAsync(existingDefinition, cancellationToken);
        }
        else
        {
            string configurationJson = NormalizeJsonOrEmptyObject(request.ConfigurationJson);
            if (existingDefinition.ServerConnectionId != serverConnectionId ||
                existingDefinition.AcquisitionType != acquisitionType ||
                existingDefinition.Identifier != identifier ||
                ReadHistorianMode(existingDefinition.ConfigurationJson) != ReadHistorianMode(configurationJson))
            {
                existingDefinition.HistorianReadThrough = null;
            }

            existingDefinition.Code = normalizedCode;
            existingDefinition.Name = name;
            existingDefinition.AcquisitionType = acquisitionType;
            existingDefinition.ConnectionAddress = connectionAddress;
            existingDefinition.ServerConnectionId = serverConnectionId;
            existingDefinition.Identifier = identifier;
            existingDefinition.Department = department;
            existingDefinition.ProcessCode = processCode;
            existingDefinition.DataCategory = dataCategory;
            existingDefinition.Unit = unit;
            existingDefinition.Description = description;
            existingDefinition.ConfigurationJson = configurationJson;
            existingDefinition.BusinessTagsJson = NormalizeJsonOrEmptyObject(request.BusinessTagsJson);
            existingDefinition.CollectionIntervalSeconds = request.CollectionIntervalSeconds;
            existingDefinition.IsEnabled = request.IsEnabled;
            existingDefinition.UpdatedAt = updatedAt;
        }

        await UpsertCollectionPointForManagedDefinitionAsync(existingDefinition, isNew, cancellationToken);
        if (boundServer is null && serverConnectionId is null)
        {
            ServerConnection ensuredServer =
                await EnsureServerConnectionForManagedDefinitionAsync(existingDefinition, cancellationToken);
            existingDefinition.ServerConnectionId = ensuredServer.Id;
        }

        await SaveChangesAsync(normalizedCode, "后台数据编码", cancellationToken);
        return MapManagedDataDefinition(existingDefinition, boundServer?.DisplayName);
    }

    /// <inheritdoc />
    public async Task<bool> DeleteManagedDataDefinitionAsync(Guid id, CancellationToken cancellationToken = default)
    {
        ManagedDataDefinition? definition = await _managedDataDefinitionRepository.GetByIdAsync(id, cancellationToken);
        if (definition is null)
        {
            return false;
        }

        DateTimeOffset deletedAt = DateTimeOffset.UtcNow;
        definition.IsEnabled = false;
        definition.DeletedAt = deletedAt;
        definition.UpdatedAt = deletedAt;

        // 只停用同步采集点，不删除点位及其历史记录；节点本身也保留为归档行。
        await DisableCollectionPointForManagedDefinitionAsync(definition.CollectionPointId, deletedAt,
            cancellationToken);
        definition.CollectionPointId = null;
        await _dbContext.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <inheritdoc />
    public Task<IReadOnlyCollection<CollectionDataRecordDto>> GetCollectionDataAsync(
        int limit = 20,
        CancellationToken cancellationToken = default)
    {
        return _platformReadRepository.GetCollectionDataAsync(limit, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<CollectionDataRecordDto> IngestCollectionDataAsync(
        IngestCollectionDataRequest request,
        CancellationToken cancellationToken = default,
        Guid? managedDefinitionId = null)
    {
        if (string.IsNullOrWhiteSpace(request.CollectionPointCode) ||
            string.IsNullOrWhiteSpace(request.MetricName))
        {
            throw new CollectionDataRejectedException("采集点编码和指标名称不能为空。");
        }

        // 单位在库上有「不得为空」的 check 约束：这里先给出可读的中文提示，
        // 而不是让一次登录式上报变成 500。
        string unit = request.Unit?.Trim() ?? string.Empty;

        if (unit.Length == 0)
        {
            throw new CollectionDataRejectedException("指标单位不能为空。");
        }

        string metricName = request.MetricName.Trim();
        if (metricName.Length > 100 || unit.Length > 50)
        {
            throw new CollectionDataRejectedException("指标名称最多 100 字，单位最多 50 字。");
        }

        if (request.CollectedAt == default)
        {
            throw new CollectionDataRejectedException("采集时间不能为空。");
        }

        CollectionPoint? collectionPoint = managedDefinitionId is { } definitionId
            ? await _dbContext.ManagedDataDefinitions
                .Where(definition => definition.Id == definitionId && definition.IsEnabled)
                .Select(definition => definition.CollectionPoint).SingleOrDefaultAsync(cancellationToken)
            : await _collectionPointRepository.GetByCodeAsync(NormalizeCode(request.CollectionPointCode),
                cancellationToken);
        if (collectionPoint is null)
        {
            throw new CollectionDataRejectedException("采集点未登记，请先配置点位。");
        }

        if (!collectionPoint.IsEnabled)
        {
            throw new CollectionDataRejectedException("采集点已停用，未入库。");
        }

        collectionPoint.CommunicationStatus = "在线";
        collectionPoint.LastError = null;
        collectionPoint.UpdatedAt = DateTimeOffset.UtcNow;
        collectionPoint.LastSuccessfulCommunicationAt = collectionPoint.UpdatedAt;

        // PostgreSQL 时间戳精度为微秒，写入与查询使用相同精度和时区。
        long utcTicks = request.CollectedAt.UtcTicks;
        CollectionDataRecord record = new()
        {
            Id = Guid.NewGuid(),
            CollectionPointId = collectionPoint.Id,
            MetricName = metricName,
            Value = request.Value,
            Unit = unit,
            InsertedAt = collectionPoint.UpdatedAt,
            CollectedAt = new DateTimeOffset(utcTicks - (utcTicks % TimeSpan.TicksPerMicrosecond), TimeSpan.Zero)
        };

        CollectionDataRecord savedRecord = await SaveSampleAsync(record, cancellationToken);

        return new CollectionDataRecordDto(
            savedRecord.Id,
            collectionPoint.Id,
            collectionPoint.Code,
            collectionPoint.Name,
            savedRecord.MetricName,
            savedRecord.Value,
            savedRecord.Unit,
            savedRecord.CollectedAt);
    }

    public async Task<(CollectionDataRecordDto Latest, int Inserted)> IngestManagedSamplesAsync(
        Guid definitionId, IReadOnlyList<IngestCollectionDataRequest> samples, CancellationToken cancellationToken)
    {
        if (samples.Count == 0)
        {
            throw new CollectionDataRejectedException("采集样本不能为空。");
        }

        CollectionPoint? point = await _dbContext.ManagedDataDefinitions
            .Where(node => node.Id == definitionId && node.IsEnabled)
            .Select(node => node.CollectionPoint).SingleOrDefaultAsync(cancellationToken);
        if (point is null || !point.IsEnabled)
        {
            throw new CollectionDataRejectedException("采集点未登记或已停用，未入库。");
        }

        IngestCollectionDataRequest first = samples[0];
        string metric = first.MetricName?.Trim() ?? string.Empty;
        string unit = first.Unit?.Trim() ?? string.Empty;
        if (metric.Length is 0 or > 100 || unit.Length is 0 or > 50 ||
            samples.Any(sample => sample.CollectedAt == default ||
                sample.MetricName?.Trim() != metric || sample.Unit?.Trim() != unit))
        {
            throw new CollectionDataRejectedException("样本指标和单位必须一致且非空，采集时间不能为空。");
        }

        DateTimeOffset receivedAt = DateTimeOffset.UtcNow;
        (DateTimeOffset At, decimal Value)[] ordered = samples.Select(sample =>
            {
                long ticks = sample.CollectedAt.UtcTicks;
                return (At: new DateTimeOffset(ticks - (ticks % TimeSpan.TicksPerMicrosecond), TimeSpan.Zero),
                    sample.Value);
            })
            .DistinctBy(sample => sample.At).OrderBy(sample => sample.At).ToArray();
        if (_dbContext.Database.IsNpgsql())
        {
            return await IngestPostgresSamplesAsync(point, metric, unit, receivedAt, ordered, cancellationToken);
        }

        DateTimeOffset[] times = ordered.Select(sample => sample.At).ToArray();
        Dictionary<DateTimeOffset, CollectionDataRecord> existing = await _dbContext.CollectionDataRecords
            .AsNoTracking()
            .Where(record => record.CollectionPointId == point.Id && record.MetricName == metric &&
                             times.Contains(record.CollectedAt))
            .ToDictionaryAsync(record => record.CollectedAt, cancellationToken);
        CollectionDataRecord[] pending = ordered.Where(sample => !existing.ContainsKey(sample.At))
            .Select(sample => new CollectionDataRecord
            {
                Id = Guid.NewGuid(),
                CollectionPointId = point.Id,
                MetricName = metric,
                Value = sample.Value,
                Unit = unit,
                CollectedAt = sample.At,
                InsertedAt = receivedAt
            }).ToArray();

        _dbContext.CollectionDataRecords.AddRange(pending);
        point.CommunicationStatus = "在线";
        point.LastError = null;
        point.UpdatedAt = receivedAt;
        point.LastSuccessfulCommunicationAt = receivedAt;
        await _dbContext.SaveChangesAsync(cancellationToken);
        foreach (CollectionDataRecord record in pending)
        {
            _dbContext.Entry(record).State = EntityState.Detached;
        }

        CollectionDataRecord latest = existing.GetValueOrDefault(times[^1]) ?? pending[^1];
        return (new CollectionDataRecordDto(latest.Id, point.Id, point.Code, point.Name, latest.MetricName,
            latest.Value, latest.Unit, latest.CollectedAt, InsertedAt: latest.InsertedAt), pending.Length);
    }

    private async Task<(CollectionDataRecordDto Latest, int Inserted)> IngestPostgresSamplesAsync(
        CollectionPoint point, string metric, string unit, DateTimeOffset receivedAt,
        (DateTimeOffset At, decimal Value)[] samples, CancellationToken cancellationToken)
    {
        Guid[] ids = samples.Select(_ => Guid.NewGuid()).ToArray();
        DateTimeOffset[] times = samples.Select(sample => sample.At).ToArray();
        decimal[] values = samples.Select(sample => sample.Value).ToArray();
        await using IDbContextTransaction? transaction = _dbContext.Database.CurrentTransaction is null
            ? await _dbContext.Database.BeginTransactionAsync(cancellationToken)
            : null;

        // 由数据库处理并发冲突：同键保留首写，样本和通信状态处于同一事务。
        int inserted = await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO collection_data_records
                (id, collection_point_id, metric_name, value, unit, collected_at, inserted_at)
            SELECT sample.id, {point.Id}, {metric}, sample.value, {unit}, sample.collected_at, {receivedAt}
            FROM unnest(CAST({ids} AS uuid[]), CAST({times} AS timestamptz[]), CAST({values} AS numeric[]))
                AS sample(id, collected_at, value)
            ON CONFLICT (collection_point_id, metric_name, collected_at) DO NOTHING
            """, cancellationToken);

        point.CommunicationStatus = "在线";
        point.LastError = null;
        point.UpdatedAt = receivedAt;
        point.LastSuccessfulCommunicationAt = receivedAt;
        await _dbContext.SaveChangesAsync(cancellationToken);
        DateTimeOffset latestTime = times[^1];
        CollectionDataRecord latest = await _dbContext.CollectionDataRecords.AsNoTracking()
            .SingleAsync(record => record.CollectionPointId == point.Id && record.MetricName == metric &&
                                   record.CollectedAt == latestTime, cancellationToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return (new CollectionDataRecordDto(latest.Id, point.Id, point.Code, point.Name, latest.MetricName,
            latest.Value, latest.Unit, latest.CollectedAt, InsertedAt: latest.InsertedAt), inserted);
    }

    private async Task<CollectionDataRecord> SaveSampleAsync(
        CollectionDataRecord record, CancellationToken cancellationToken)
    {
        CollectionDataRecord? existing = await FindSampleAsync(record, cancellationToken);
        if (existing is not null)
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
            return existing;
        }

        await _collectionDataRecordRepository.AddAsync(record, cancellationToken);
        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
            return record;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                                           {
                                               SqlState: PostgresErrorCodes.UniqueViolation,
                                               ConstraintName: CollectionDataRecordConfiguration.SampleIdentityIndex
                                           })
        {
            // 另一请求可能在查询后先完成写入，返回已入库样本。
            _dbContext.Entry(record).State = EntityState.Detached;
            existing = await FindSampleAsync(record, cancellationToken);
            if (existing is null)
            {
                throw;
            }

            await _dbContext.SaveChangesAsync(cancellationToken);
            return existing;
        }
    }

    private Task<CollectionDataRecord?> FindSampleAsync(CollectionDataRecord record,
        CancellationToken cancellationToken)
    {
        return _dbContext.CollectionDataRecords.AsNoTracking().FirstOrDefaultAsync(
            item => item.CollectionPointId == record.CollectionPointId &&
                    item.MetricName == record.MetricName && item.CollectedAt == record.CollectedAt, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<SyncCollectionPointsResponse> SyncLocalCollectionPointsAsync(
        SyncCollectionPointsRequest request,
        CancellationToken cancellationToken = default)
    {
        int createdCount = 0;
        int updatedCount = 0;
        List<Guid> syncedIds = new();

        // 上限防止一次请求塞进几十万条：这是客户端配置同步，正常规模是几十到几百。
        if (request.Points.Count > MaxLocalSyncPoints)
        {
            throw new InvalidOperationException(
                $"单次最多同步 {MaxLocalSyncPoints} 个采集点，本次提交 {request.Points.Count} 个。");
        }

        // 批量预取全部已存在点位：逐点查询会把一次同步放大成 N 次数据库往返，
        // 两千个点的同步就是两千次往返。字典同时承接「本批次新建」的实体，
        // 这样同一批次里重复出现的编码仍然命中同一条记录，与逐点查询时的行为一致。
        string[] normalizedCodes = request.Points
            .Select(localPoint => NormalizeCode(localPoint.Code))
            .ToArray();
        Dictionary<string, CollectionPoint> pointsByCode = new(StringComparer.Ordinal);
        foreach ((string code, CollectionPoint point) in await _collectionPointRepository
                     .GetByCodesAsync(normalizedCodes, cancellationToken))
        {
            pointsByCode[code] = point;
        }

        foreach ((LocalCollectionPointDto localPoint, int index) in request.Points.Select((point, index) =>
                     (point, index)))
        {
            string normalizedCode = normalizedCodes[index];

            if (normalizedCode.Length == 0)
            {
                throw new InvalidOperationException("采集点编码不能为空。");
            }

            string name = localPoint.Name?.Trim() ?? string.Empty;
            string protocol = localPoint.Protocol?.Trim() ?? string.Empty;
            string endpoint = localPoint.Endpoint?.Trim() ?? string.Empty;

            if (name.Length == 0 || protocol.Length == 0 || endpoint.Length == 0)
            {
                throw new InvalidOperationException($"采集点 {normalizedCode} 的名称、协议和端点不能为空。");
            }

            if (!pointsByCode.TryGetValue(normalizedCode, out CollectionPoint? collectionPoint))
            {
                collectionPoint = new CollectionPoint
                {
                    Id = Guid.NewGuid(),
                    Code = normalizedCode,
                    Name = name,
                    Protocol = protocol,
                    Endpoint = endpoint,
                    IsEnabled = localPoint.IsEnabled,
                    CommunicationStatus = ResolveCommunicationStatus(null, localPoint.IsEnabled),
                    Source = "Local",
                    UpdatedAt = DateTimeOffset.UtcNow
                };

                await _collectionPointRepository.AddAsync(collectionPoint, cancellationToken);
                pointsByCode[normalizedCode] = collectionPoint;
                createdCount++;
            }
            else
            {
                collectionPoint.Name = name;
                collectionPoint.Protocol = protocol;
                collectionPoint.Endpoint = endpoint;
                collectionPoint.IsEnabled = localPoint.IsEnabled;
                collectionPoint.CommunicationStatus =
                    ResolveCommunicationStatus(collectionPoint.CommunicationStatus, localPoint.IsEnabled);
                collectionPoint.Source = "Local";
                collectionPoint.UpdatedAt = DateTimeOffset.UtcNow;
                updatedCount++;
            }

            syncedIds.Add(localPoint.LocalId);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);

        return new SyncCollectionPointsResponse(
            createdCount,
            updatedCount,
            DateTimeOffset.UtcNow,
            syncedIds);
    }

    private static void ValidateCollectionPointRequest(CollectionPointUpsertRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Code) ||
            string.IsNullOrWhiteSpace(request.Name) ||
            string.IsNullOrWhiteSpace(request.Protocol) ||
            string.IsNullOrWhiteSpace(request.Endpoint))
        {
            throw new InvalidOperationException("编码、名称、协议和端点不能为空。");
        }
    }

    private static void ValidateManagedDataDefinitionRequest(
        ManagedDataDefinitionUpsertRequest request,
        string acquisitionType,
        string connectionAddress)
    {
        List<string> errors = [];

        if (string.IsNullOrWhiteSpace(request.Code))
        {
            errors.Add("编码不能为空。");
        }

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            errors.Add("名称不能为空。");
        }

        if (string.IsNullOrWhiteSpace(acquisitionType))
        {
            errors.Add("采集方式不能为空。");
        }

        if (string.IsNullOrWhiteSpace(connectionAddress))
        {
            errors.Add("连接地址不能为空，请选择已配置地址的采集服务器。");
        }

        if (string.IsNullOrWhiteSpace(request.Identifier))
        {
            errors.Add("数据标识不能为空。");
        }

        if (string.IsNullOrWhiteSpace(request.Department))
        {
            errors.Add("部门不能为空。");
        }

        if (string.IsNullOrWhiteSpace(request.ProcessCode))
        {
            errors.Add("工序不能为空。");
        }

        if (string.IsNullOrWhiteSpace(request.DataCategory))
        {
            errors.Add("数据类别不能为空。");
        }

        if (acquisitionType is AcquisitionServerCatalog.Modbus or AcquisitionServerCatalog.Mqtt &&
            string.IsNullOrWhiteSpace(request.Unit))
        {
            errors.Add("单位不能为空。");
        }

        if (request.CollectionIntervalSeconds <= 0)
        {
            errors.Add("采集频次必须大于 0 秒。");
        }

        if (errors.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", errors));
        }
    }

    private async Task<ServerConnection?> ResolveBoundServerAsync(
        Guid? serverConnectionId,
        CancellationToken cancellationToken)
    {
        if (!serverConnectionId.HasValue)
        {
            return null;
        }

        return await _dbContext.ServerConnections
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == serverConnectionId.Value, cancellationToken);
    }

    private static (string AcquisitionType, string ConnectionAddress) ResolveAcquisitionTarget(
        ManagedDataDefinitionUpsertRequest request,
        ServerConnection? boundServer)
    {
        if (boundServer is not null)
        {
            return (boundServer.AcquisitionType.Trim(), boundServer.Address.Trim());
        }

        return (request.AcquisitionType?.Trim() ?? string.Empty, request.ConnectionAddress?.Trim() ?? string.Empty);
    }

    private static string NormalizeCode(string? code)
    {
        return string.IsNullOrWhiteSpace(code) ? string.Empty : code.Trim().ToUpperInvariant();
    }

    private static string NormalizeSource(string source)
    {
        return string.IsNullOrWhiteSpace(source) ? "Server" : source.Trim();
    }

    private static string ResolveCommunicationStatus(string? existingStatus, bool isEnabled)
    {
        if (!isEnabled)
        {
            return "停用";
        }

        return existingStatus is "在线" or "离线" ? existingStatus : "在线";
    }

    private static CollectionPointDto MapCollectionPoint(CollectionPoint item, string? ownerName, Guid[] sharedDomains)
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
            item.UpdatedAt,
            item.OwnerDomainId,
            ownerName,
            sharedDomains);
    }

    private static ManagedDataDefinitionDto MapManagedDataDefinition(
        ManagedDataDefinition item,
        string? serverName = null)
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
            item.UpdatedAt,
            item.ServerConnectionId,
            serverName ?? item.ServerConnection?.DisplayName,
            item.CollectionPointId);
    }

    private async Task UpsertCollectionPointForManagedDefinitionAsync(
        ManagedDataDefinition definition,
        bool isNew,
        CancellationToken cancellationToken)
    {
        CollectionPoint? collectionPoint = definition.CollectionPointId is { } pointId
            ? await _collectionPointRepository.GetByIdAsync(pointId, cancellationToken)
            : null;
        if (collectionPoint?.Code != definition.Code)
        {
            CollectionPoint? matchingPoint =
                await _collectionPointRepository.GetByCodeAsync(definition.Code, cancellationToken);
            if (matchingPoint is not null)
            {
                if (!isNew || await HasActiveDefinitionAsync(matchingPoint.Id, cancellationToken))
                {
                    throw new InvalidOperationException("目标编码已被其他采集点使用，请更换节点编码。");
                }

                collectionPoint = matchingPoint;
            }
        }

        if (collectionPoint is null)
        {
            collectionPoint = new CollectionPoint
            {
                Id = Guid.NewGuid(),
                Code = definition.Code,
                Name = definition.Name,
                Protocol = definition.AcquisitionType,
                Endpoint = definition.ConnectionAddress,
                IsEnabled = definition.IsEnabled,
                CommunicationStatus = ResolveCommunicationStatus(null, definition.IsEnabled),
                Source = "Server",
                UpdatedAt = definition.UpdatedAt
            };

            await _collectionPointRepository.AddAsync(collectionPoint, cancellationToken);
        }

        definition.CollectionPointId = collectionPoint.Id;

        if (collectionPoint.Code != definition.Code || collectionPoint.Name != definition.Name ||
            collectionPoint.Protocol != definition.AcquisitionType ||
            collectionPoint.Endpoint != definition.ConnectionAddress)
        {
            collectionPoint.Code = definition.Code;
            collectionPoint.Name = definition.Name;
            collectionPoint.Protocol = definition.AcquisitionType;
            collectionPoint.Endpoint = definition.ConnectionAddress;
            collectionPoint.UpdatedAt = definition.UpdatedAt;
        }
    }

    private async Task DisableCollectionPointForManagedDefinitionAsync(
        Guid? pointId,
        DateTimeOffset updatedAt,
        CancellationToken cancellationToken)
    {
        CollectionPoint? collectionPoint = pointId is { } id
            ? await _collectionPointRepository.GetByIdAsync(id, cancellationToken)
            : null;
        if (collectionPoint is null)
        {
            return;
        }

        collectionPoint.IsEnabled = false;
        collectionPoint.CommunicationStatus = "停用";
        collectionPoint.UpdatedAt = updatedAt;
    }

    private async Task<ServerConnection> EnsureServerConnectionForManagedDefinitionAsync(
        ManagedDataDefinition definition,
        CancellationToken cancellationToken)
    {
        if (definition.ServerConnectionId.HasValue)
        {
            ServerConnection? boundConnection = await _dbContext.ServerConnections
                .FirstOrDefaultAsync(item => item.Id == definition.ServerConnectionId.Value, cancellationToken);
            if (boundConnection is not null)
            {
                return boundConnection;
            }
        }

        string acquisitionType = definition.AcquisitionType.Trim();
        string address = NormalizeServerAddress(definition.ConnectionAddress);

        ServerConnection? existingConnection = await _dbContext.ServerConnections
            .FirstOrDefaultAsync(
                item => item.AcquisitionType == acquisitionType && item.Address == address,
                cancellationToken);
        if (existingConnection is not null)
        {
            return existingConnection;
        }

        ServerConnection serverConnection = new()
        {
            Id = Guid.NewGuid(),
            Code = $"SRV_{Guid.NewGuid():N}".ToUpperInvariant(),
            DisplayName = $"{acquisitionType} 服务器",
            AcquisitionType = acquisitionType,
            Address = address,
            ConfigurationJson = definition.ConfigurationJson,
            IsEnabled = definition.IsEnabled,
            UpdatedAt = definition.UpdatedAt
        };
        _dbContext.ServerConnections.Add(serverConnection);
        return serverConnection;
    }

    private static string NormalizeServerAddress(string address)
    {
        return address.Trim().TrimEnd('/');
    }

    private static string NormalizeJsonOrEmptyObject(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return "{}";
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            return document.RootElement.GetRawText();
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("配置 JSON 或业务标识 JSON 格式不正确。", ex);
        }
    }

    private static string ReadHistorianMode(string json)
    {
        return ParseJsonDictionary(json).GetValueOrDefault("queryMode", "CurrentValue");
    }

    private static Dictionary<string, string> ParseJsonDictionary(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            Dictionary<string, JsonElement>? parsed =
                JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json);

            return parsed?.ToDictionary(
                       item => item.Key,
                       item => item.Value.ValueKind == JsonValueKind.String
                           ? item.Value.GetString() ?? string.Empty
                           : item.Value.ToString(),
                       StringComparer.OrdinalIgnoreCase) ??
                   new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private async Task SaveChangesAsync(string code, string codeDisplayName, CancellationToken cancellationToken)
    {
        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                                           {
                                               SqlState: PostgresErrorCodes.UniqueViolation
                                           })
        {
            throw new InvalidOperationException($"{codeDisplayName} {code} 已存在。", ex);
        }
    }
}
