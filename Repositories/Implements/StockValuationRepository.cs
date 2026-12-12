using Dapper;
using Microsoft.Data.Sqlite;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Repositories.Implements
{
    /// <summary>StockValuationDaily (每日本益比、殖利率、股價淨值比) 的存取入口。</summary>
    public class StockValuationRepository : IStockValuationRepository
    {
        private readonly string _connectionString;

        public StockValuationRepository(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new ArgumentNullException(nameof(configuration), "系統設定中遺失 DefaultConnection 連線字串。");
        }

        public async Task<int> UpsertAsync(IEnumerable<StockValuationDailyEntity> rows)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();
            using var transaction = connection.BeginTransaction();
            int affected = await connection.ExecuteAsync(@"
                INSERT INTO StockValuationDaily (StockId, TradeDate, Per, Pbr, DividendYield)
                VALUES (@StockId, @TradeDate, @Per, @Pbr, @DividendYield)
                ON CONFLICT(StockId, TradeDate) DO UPDATE SET Per = excluded.Per, Pbr = excluded.Pbr, DividendYield = excluded.DividendYield;",
                rows, transaction);
            transaction.Commit();
            return affected;
        }

        public async Task<IEnumerable<StockValuationDailyEntity>> GetByStockIdAsync(string stockId)
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.QueryAsync<StockValuationDailyEntity>(
                "SELECT StockId, TradeDate, Per, Pbr, DividendYield FROM StockValuationDaily WHERE StockId = @StockId ORDER BY TradeDate",
                new { StockId = stockId });
        }
    }
}
