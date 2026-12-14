using Dapper;
using Microsoft.Data.Sqlite;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Repositories.Implements
{
    /// <summary>AutoUpdateLog (開站自動更新的最後成功日期) 的存取入口。</summary>
    public class AutoUpdateLogRepository : IAutoUpdateLogRepository
    {
        private readonly string _connectionString;

        public AutoUpdateLogRepository(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new ArgumentNullException(nameof(configuration), "系統設定中遺失 DefaultConnection 連線字串。");
        }

        public async Task<string?> GetLastSuccessDateAsync(string name)
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.ExecuteScalarAsync<string?>(
                "SELECT LastSuccessDate FROM AutoUpdateLog WHERE Name = @name", new { name });
        }

        public async Task SetLastSuccessDateAsync(string name, string date)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.ExecuteAsync(@"
                INSERT INTO AutoUpdateLog (Name, LastSuccessDate, UpdatedAt)
                VALUES (@name, @date, datetime('now', 'localtime'))
                ON CONFLICT(Name) DO UPDATE SET LastSuccessDate = excluded.LastSuccessDate, UpdatedAt = excluded.UpdatedAt",
                new { name, date });
        }
    }
}
