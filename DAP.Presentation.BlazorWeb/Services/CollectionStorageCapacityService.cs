using System.Data;
using System.Data.Common;
using DAP.Core.Domain.Services;
using DAP.Core.Shared.Contracts;
using DAP.Infrastructure.DataAccess.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace DAP.Presentation.BlazorWeb.Services;

/// <summary>只读采集明细体积和 PostgreSQL 统计信息，不执行分区、清理或维护。</summary>
public sealed class CollectionStorageCapacityService(
    DataAcquisitionPlatformDbContext db, CollectionDataAccessService access)
{
    public async Task<CollectionStorageCapacityDto> ReadAsync(CancellationToken cancellationToken = default)
    {
        await access.EnsurePlatformAdminAsync(cancellationToken);
        if (!db.Database.IsNpgsql())
        {
            throw new CollectionDataRejectedException("采集存储容量查询仅支持 PostgreSQL。");
        }

        DbConnection connection = db.Database.GetDbConnection();
        bool openedHere = connection.State != ConnectionState.Open;
        if (openedHere)
        {
            await db.Database.OpenConnectionAsync(cancellationToken);
        }

        try
        {
            await using DbCommand command = connection.CreateCommand();
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = """
                SELECT pg_table_size(c.oid), pg_indexes_size(c.oid), pg_total_relation_size(c.oid),
                       COALESCE(s.n_live_tup, 0), COALESCE(s.n_dead_tup, 0),
                       GREATEST(s.last_analyze, s.last_autoanalyze)
                FROM pg_class c
                LEFT JOIN pg_stat_user_tables s ON s.relid = c.oid
                WHERE c.oid = to_regclass('collection_data_records')
                """;
            await using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                throw new CollectionDataRejectedException("未找到采集明细表，请检查数据库迁移状态。");
            }

            return new CollectionStorageCapacityDto(DateTimeOffset.UtcNow, reader.GetInt64(0), reader.GetInt64(1),
                reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4),
                reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5));
        }
        finally
        {
            if (openedHere)
            {
                await db.Database.CloseConnectionAsync();
            }
        }
    }
}
