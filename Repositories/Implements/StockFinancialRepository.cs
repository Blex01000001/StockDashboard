using Dapper;
using Microsoft.Data.Sqlite;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Repositories.Implements
{
    /// <summary>StockBalanceSheet (資產負債表) 與 StockCashFlow (現金流量表) 的存取入口。</summary>
    public class StockFinancialRepository : IStockFinancialRepository
    {
        private readonly string _connectionString;

        public StockFinancialRepository(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new ArgumentNullException(nameof(configuration), "系統設定中遺失 DefaultConnection 連線字串。");
        }

        public Task<int> UpsertBalanceSheetAsync(IEnumerable<StockFinancialItemEntity> rows) => UpsertAsync("StockBalanceSheet", rows);
        public Task<int> UpsertCashFlowAsync(IEnumerable<StockFinancialItemEntity> rows) => UpsertAsync("StockCashFlow", rows);
        public Task<IEnumerable<StockFinancialItemEntity>> GetBalanceSheetAsync(string stockId) => GetAsync("StockBalanceSheet", stockId);
        public Task<IEnumerable<StockFinancialItemEntity>> GetCashFlowAsync(string stockId) => GetAsync("StockCashFlow", stockId);

        // table 只由上面固定的兩個名稱傳入，不是使用者輸入
        private async Task<int> UpsertAsync(string table, IEnumerable<StockFinancialItemEntity> rows)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();
            using var transaction = connection.BeginTransaction();
            int affected = await connection.ExecuteAsync($@"
                INSERT INTO {table} (StockId, Date, Type, Value, OriginName)
                VALUES (@StockId, @Date, @Type, @Value, @OriginName)
                ON CONFLICT(StockId, Date, Type) DO UPDATE SET Value = excluded.Value, OriginName = excluded.OriginName;",
                rows, transaction);
            transaction.Commit();
            return affected;
        }

        private async Task<IEnumerable<StockFinancialItemEntity>> GetAsync(string table, string stockId)
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.QueryAsync<StockFinancialItemEntity>(
                $"SELECT StockId, Date, Type, Value, OriginName FROM {table} WHERE StockId = @StockId ORDER BY Date, Type",
                new { StockId = stockId });
        }
    }
}
