using Dapper;
using Microsoft.Data.Sqlite;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Repositories.Implements
{
    /// <summary>StockQuarterIncome (個股單季損益：營收、毛利、營業利益、稅後淨利) 的存取入口。</summary>
    public class StockIncomeRepository : IStockIncomeRepository
    {
        private readonly string _connectionString;

        public StockIncomeRepository(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new ArgumentNullException(nameof(configuration), "系統設定中遺失 DefaultConnection 連線字串。");
        }

        public async Task<int> UpsertAsync(IEnumerable<StockIncomeEntity> rows)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();
            using var transaction = connection.BeginTransaction();
            int affected = await connection.ExecuteAsync(@"
                INSERT INTO StockQuarterIncome (StockId, Year, Quarter, Revenue, GrossProfit, OperatingIncome, NetIncome)
                VALUES (@StockId, @Year, @Quarter, @Revenue, @GrossProfit, @OperatingIncome, @NetIncome)
                ON CONFLICT(StockId, Year, Quarter) DO UPDATE SET
                    Revenue = excluded.Revenue, GrossProfit = excluded.GrossProfit,
                    OperatingIncome = excluded.OperatingIncome, NetIncome = excluded.NetIncome;",
                rows, transaction);
            transaction.Commit();
            return affected;
        }

        public async Task<IEnumerable<StockIncomeEntity>> GetByStockIdAsync(string stockId)
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.QueryAsync<StockIncomeEntity>(
                "SELECT StockId, Year, Quarter, Revenue, GrossProfit, OperatingIncome, NetIncome FROM StockQuarterIncome WHERE StockId = @StockId ORDER BY Year, Quarter",
                new { StockId = stockId });
        }
    }
}
