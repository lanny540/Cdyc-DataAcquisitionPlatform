using DAP.Core.Shared.Contracts;

namespace DAP.Core.Domain.Services;

/// <summary>
/// 定义采集平台在服务端对外提供的核心业务能力。
/// </summary>
public interface IDataAcquisitionPlatformService
{
    /// <summary>
    /// 获取平台概览数据。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>概览结果。</returns>
    Task<DashboardOverviewDto> GetDashboardOverviewAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 获取所有采集点配置。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>采集点集合。</returns>
    Task<IReadOnlyCollection<CollectionPointDto>> GetCollectionPointsAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 新增或更新采集点配置。
    /// </summary>
    /// <param name="request">采集点请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>保存后的采集点。</returns>
    Task<CollectionPointDto> UpsertCollectionPointAsync(
        CollectionPointUpsertRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 删除指定采集点配置。
    /// </summary>
    /// <param name="id">采集点标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>删除是否成功。</returns>
    Task<bool> DeleteCollectionPointAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// 获取后台维护的数据定义列表。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>数据定义集合。</returns>
    Task<IReadOnlyCollection<ManagedDataDefinitionDto>> GetManagedDataDefinitionsAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 获取后台数据节点详情。
    /// </summary>
    /// <param name="id">数据定义标识。</param>
    /// <param name="historyLimit">历史记录数量。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>数据节点详情。</returns>
    Task<ManagedDataDefinitionDetailsDto?> GetManagedDataDefinitionDetailsAsync(
        Guid id,
        int historyLimit = 50,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 新增或更新后台维护的数据定义。
    /// </summary>
    /// <param name="request">数据定义请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>保存后的数据定义。</returns>
    Task<ManagedDataDefinitionDto> UpsertManagedDataDefinitionAsync(
        ManagedDataDefinitionUpsertRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 软删除指定后台数据定义，并停用关联采集点；历史采集记录保留。
    /// </summary>
    /// <param name="id">数据定义标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>删除是否成功。</returns>
    Task<bool> DeleteManagedDataDefinitionAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// 获取最新采集数据。
    /// </summary>
    /// <param name="limit">返回数量上限。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>采集数据集合。</returns>
    Task<IReadOnlyCollection<CollectionDataRecordDto>> GetCollectionDataAsync(
        int limit = 20,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 接收外部设备采集到的数据并写入服务端。
    /// </summary>
    /// <param name="request">采集数据请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <param name="managedDefinitionId">内部采集节点标识；外部上报不传，按点位编码定位。</param>
    /// <returns>写入后的数据记录。</returns>
    Task<CollectionDataRecordDto> IngestCollectionDataAsync(
        IngestCollectionDataRequest request,
        CancellationToken cancellationToken = default,
        Guid? managedDefinitionId = null);

    Task<(CollectionDataRecordDto Latest, int Inserted)> IngestManagedSamplesAsync(
        Guid definitionId, IReadOnlyList<IngestCollectionDataRequest> samples, CancellationToken cancellationToken)
    {
        throw new NotSupportedException();
    }

    /// <summary>
    /// 将客户端本地配置同步到服务端。
    /// </summary>
    /// <param name="request">同步请求。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>同步结果。</returns>
    Task<SyncCollectionPointsResponse> SyncLocalCollectionPointsAsync(
        SyncCollectionPointsRequest request,
        CancellationToken cancellationToken = default);
}
