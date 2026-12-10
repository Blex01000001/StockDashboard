using Dapper;
using Microsoft.Data.Sqlite;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Repositories.Implements
{
    /// <summary>StockQuarterEps (個股單季 EPS) 的存取入口。</summary>
    public class StockEpsRepository : IStockEpsRepository
    {
        private readonly string _connectionString;

        public StockEpsRepository(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new ArgumentNullException(nameof(configuration), "系統設定中遺失 DefaultConnection 連線字串。");
        }

        public async Task<IEnumerable<StockEpsEntity>> GetAllAsync()
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.QueryAsync<StockEpsEntity>("SELECT StockId, Year, Quarter, Eps FROM StockQuarterEps ORDER BY StockId, Year, Quarter");
        }

        public async Task<int> UpsertAsync(IEnumerable<StockEpsEntity> rows)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();
            using var transaction = connection.BeginTransaction();
            int affected = await connection.ExecuteAsync(@"
                INSERT INTO StockQuarterEps (StockId, Year, Quarter, Eps)
                VALUES (@StockId, @Year, @Quarter, @Eps)
                ON CONFLICT(StockId, Year, Quarter) DO UPDATE SET Eps = excluded.Eps;",
                rows, transaction);
            transaction.Commit();
            return affected;
        }

        public async Task<IEnumerable<StockEpsEntity>> GetByStockIdAsync(string stockId)
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.QueryAsync<StockEpsEntity>(
                "SELECT StockId, Year, Quarter, Eps FROM StockQuarterEps WHERE StockId = @StockId ORDER BY Year, Quarter",
                new { StockId = stockId });
        }
    }
}
