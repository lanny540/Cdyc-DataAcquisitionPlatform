using DAP.Core.Domain.Entities;

namespace DAP.Infrastructure.DataAccess.Repositories;

/// <summary>
/// 定义采集点写模型仓储。
/// </summary>
public interface ICollectionPointRepository
{
    /// <summary>
    /// 根据标识获取采集点。
    /// </summary>
    /// <param name="id">采集点标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>采集点实体。</returns>
    Task<CollectionPoint?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// 根据编码获取采集点。
    /// </summary>
    /// <param name="code">采集点编码。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>采集点实体。</returns>
    Task<CollectionPoint?> GetByCodeAsync(string code, CancellationToken cancellationToken = default);

    /// <summary>
    /// 根据编码集合批量获取采集点，供批量同步等一次处理多个点的场景使用，
    /// 避免「循环内逐点查询」的 N+1 往返。
    /// </summary>
    /// <param name="codes">采集点编码集合（已归一化的大写形式）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>编码到实体的映射；库中不存在的编码不出现在结果里。</returns>
    Task<IReadOnlyDictionary<string, CollectionPoint>> GetByCodesAsync(
        IReadOnlyCollection<string> codes,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 添加采集点。
    /// </summary>
    /// <param name="collectionPoint">采集点实体。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>表示异步操作的任务。</returns>
    Task AddAsync(CollectionPoint collectionPoint, CancellationToken cancellationToken = default);

    /// <summary>
    /// 删除采集点。
    /// </summary>
    /// <param name="collectionPoint">采集点实体。</param>
    void Remove(CollectionPoint collectionPoint);
}
