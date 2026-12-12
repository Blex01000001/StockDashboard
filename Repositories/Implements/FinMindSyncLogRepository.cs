using Dapper;
using Microsoft.Data.Sqlite;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Repositories.Implements
{
    /// <summary>FinMindSyncLog (FinMind 個股同步紀錄) 的存取入口；三大法人另有自己的同名方法在 InstitutionalRepository。</summary>
    public class FinMindSyncLogRepository : IFinMindSyncLogRepository
    {
        private readonly string _connectionString;

        public FinMindSyncLogRepository(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new ArgumentNullException(nameof(configuration), "系統設定中遺失 DefaultConnection 連線字串。");
        }

        public async Task LogAsync(string stockId, string dataset, string lastDate, DateTime checkedAt)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.ExecuteAsync(@"
                INSERT INTO FinMindSyncLog (StockId, Dataset, LastDate, CheckedAt)
                VALUES (@StockId, @Dataset, @LastDate, @CheckedAt)
                ON CONFLICT(StockId, Dataset) DO UPDATE SET LastDate = excluded.LastDate, CheckedAt = excluded.CheckedAt;",
                new { StockId = stockId, Dataset = dataset, LastDate = lastDate, CheckedAt = checkedAt.ToString("yyyy-MM-dd HH:mm:ss") });
        }

        public async Task<Dictionary<string, string>> GetSyncedAsync(string dataset)
        {
            using var connection = new SqliteConnection(_connectionString);
            var rows = await connection.QueryAsync<(string StockId, string LastDate)>(
                "SELECT StockId, LastDate FROM FinMindSyncLog WHERE Dataset = @Dataset", new { Dataset = dataset });
            return rows.ToDictionary(r => r.StockId, r => r.LastDate);
        }
    }
}
