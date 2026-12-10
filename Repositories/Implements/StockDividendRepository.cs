using Dapper;
using Microsoft.Data.Sqlite;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Repositories.Implements
{
    /// <summary>StockDividendPolicy (個股股利) 的存取入口。</summary>
    public class StockDividendRepository : IStockDividendRepository
    {
        private readonly string _connectionString;

        public StockDividendRepository(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new ArgumentNullException(nameof(configuration), "系統設定中遺失 DefaultConnection 連線字串。");
        }

        public async Task<int> UpsertAsync(IEnumerable<StockDividendEntity> rows)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();
            using var transaction = connection.BeginTransaction();
            int affected = await connection.ExecuteAsync(@"
                INSERT INTO StockDividendPolicy (StockId, Period, CashDividend, StockDividend, CashExDate, StockExDate)
                VALUES (@StockId, @Period, @CashDividend, @StockDividend, @CashExDate, @StockExDate)
                ON CONFLICT(StockId, Period) DO UPDATE SET
                    CashDividend = excluded.CashDividend, StockDividend = excluded.StockDividend,
                    CashExDate = excluded.CashExDate, StockExDate = excluded.StockExDate;",
                rows, transaction);
            transaction.Commit();
            return affected;
        }

        public async Task<IEnumerable<StockDividendEntity>> GetAllAsync()
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.QueryAsync<StockDividendEntity>(
                "SELECT StockId, Period, CashDividend, StockDividend, CashExDate, StockExDate FROM StockDividendPolicy ORDER BY StockId, Period");
        }

        public async Task<IEnumerable<StockDividendEntity>> GetByStockIdAsync(string stockId)
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.QueryAsync<StockDividendEntity>(
                @"SELECT StockId, Period, CashDividend, StockDividend, CashExDate, StockExDate
                  FROM StockDividendPolicy WHERE StockId = @StockId ORDER BY Period",
                new { StockId = stockId });
        }
    }
}
