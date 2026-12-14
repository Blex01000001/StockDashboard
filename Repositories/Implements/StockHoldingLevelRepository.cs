using Dapper;
using Microsoft.Data.Sqlite;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Repositories.Implements
{
    /// <summary>StockHoldingLevel (股權分散表) 的存取入口。</summary>
    public class StockHoldingLevelRepository : IStockHoldingLevelRepository
    {
        private readonly string _connectionString;

        public StockHoldingLevelRepository(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new ArgumentNullException(nameof(configuration), "系統設定中遺失 DefaultConnection 連線字串。");
        }

        public async Task<int> UpsertAsync(IEnumerable<StockHoldingLevelEntity> rows)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();
            using var transaction = connection.BeginTransaction();
            int affected = await connection.ExecuteAsync(@"
                INSERT INTO StockHoldingLevel (StockId, Date, Level, People, Units, Percent)
                VALUES (@StockId, @Date, @Level, @People, @Units, @Percent)
                ON CONFLICT(StockId, Date, Level) DO UPDATE SET People = excluded.People, Units = excluded.Units, Percent = excluded.Percent;",
                rows, transaction);
            transaction.Commit();
            return affected;
        }

        public async Task<string?> GetLatestDateAsync()
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.ExecuteScalarAsync<string?>("SELECT MAX(Date) FROM StockHoldingLevel");
        }

        public async Task<IEnumerable<StockHoldingLevelEntity>> GetByStockIdAsync(string stockId)
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.QueryAsync<StockHoldingLevelEntity>(
                "SELECT StockId, Date, Level, People, Units, Percent FROM StockHoldingLevel WHERE StockId = @StockId ORDER BY Date, Level",
                new { StockId = stockId });
        }
    }
}
