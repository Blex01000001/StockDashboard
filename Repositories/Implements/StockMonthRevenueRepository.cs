using Dapper;
using Microsoft.Data.Sqlite;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Repositories.Implements
{
    /// <summary>StockMonthRevenue (個股月營收) 的存取入口。</summary>
    public class StockMonthRevenueRepository : IStockMonthRevenueRepository
    {
        private readonly string _connectionString;

        public StockMonthRevenueRepository(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new ArgumentNullException(nameof(configuration), "系統設定中遺失 DefaultConnection 連線字串。");
        }

        public async Task<int> UpsertAsync(IEnumerable<StockMonthRevenueEntity> rows)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();
            using var transaction = connection.BeginTransaction();
            int affected = await connection.ExecuteAsync(@"
                INSERT INTO StockMonthRevenue (StockId, RevenueYear, RevenueMonth, Revenue, ReportDate)
                VALUES (@StockId, @RevenueYear, @RevenueMonth, @Revenue, @ReportDate)
                ON CONFLICT(StockId, RevenueYear, RevenueMonth) DO UPDATE SET Revenue = excluded.Revenue, ReportDate = excluded.ReportDate;",
                rows, transaction);
            transaction.Commit();
            return affected;
        }

        public async Task<IEnumerable<StockMonthRevenueEntity>> GetByStockIdAsync(string stockId)
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.QueryAsync<StockMonthRevenueEntity>(
                "SELECT StockId, RevenueYear, RevenueMonth, Revenue, ReportDate FROM StockMonthRevenue WHERE StockId = @StockId ORDER BY RevenueYear, RevenueMonth",
                new { StockId = stockId });
        }
    }
}
