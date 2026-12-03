using Dapper;
using Microsoft.Data.Sqlite;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Repositories.Implements
{
    /// <summary>ChartEvent (圖表事件標記) 的存取入口。</summary>
    public class ChartEventRepository : IChartEventRepository
    {
        private readonly string _connectionString;

        public ChartEventRepository(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new ArgumentNullException(nameof(configuration), "系統設定中遺失 DefaultConnection 連線字串。");
        }

        public async Task<IEnumerable<ChartEventEntity>> GetAllAsync()
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.QueryAsync<ChartEventEntity>(
                "SELECT Id, EventDate, Title, Note, StockId FROM ChartEvent ORDER BY EventDate, Id");
        }

        public async Task<IEnumerable<ChartEventEntity>> GetForStocksAsync(IEnumerable<string> stockIds)
        {
            var ids = stockIds.ToList();
            using var connection = new SqliteConnection(_connectionString);
            return await connection.QueryAsync<ChartEventEntity>(@"
                SELECT Id, EventDate, Title, Note, StockId FROM ChartEvent
                WHERE StockId IS NULL OR StockId = '' OR StockId IN @Ids
                ORDER BY EventDate, Id", new { Ids = ids });
        }

        public async Task<long> AddAsync(ChartEventEntity entity)
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.ExecuteScalarAsync<long>(@"
                INSERT INTO ChartEvent (EventDate, Title, Note, StockId) VALUES (@EventDate, @Title, @Note, @StockId);
                SELECT last_insert_rowid();", entity);
        }

        public async Task<bool> UpdateAsync(ChartEventEntity entity)
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.ExecuteAsync(
                "UPDATE ChartEvent SET EventDate = @EventDate, Title = @Title, Note = @Note, StockId = @StockId WHERE Id = @Id", entity) > 0;
        }

        public async Task<bool> DeleteAsync(long id)
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.ExecuteAsync("DELETE FROM ChartEvent WHERE Id = @Id", new { Id = id }) > 0;
        }
    }

    public static class ChartEventRepositoryExtensions
    {
        /// <summary>事件標記只是附加顯示：查詢失敗回傳空清單，不可讓圖表本身失敗。</summary>
        public static async Task<List<ChartEventEntity>> GetForStocksOrEmptyAsync(this IChartEventRepository repository, IEnumerable<string> stockIds)
        {
            try { return (await repository.GetForStocksAsync(stockIds)).ToList(); }
            catch (Exception) { return new List<ChartEventEntity>(); }
        }
    }
}
