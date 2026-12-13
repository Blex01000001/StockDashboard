using Dapper;
using Microsoft.Data.Sqlite;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Repositories.Implements
{
    /// <summary>StockExRightEvent (除權息事件) 的存取入口。</summary>
    public class StockCorporateActionRepository : IStockCorporateActionRepository
    {
        private readonly string _connectionString;

        public StockCorporateActionRepository(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new ArgumentNullException(nameof(configuration), "系統設定中遺失 DefaultConnection 連線字串。");
        }

        public async Task<Dictionary<string, DateTime>> GetSyncedAtAsync()
        {
            using var connection = new SqliteConnection(_connectionString);
            var rows = await connection.QueryAsync<(string StockId, string CheckedAt)>(
                "SELECT StockId, CheckedAt FROM FinMindSyncLog WHERE Dataset = @Dataset", new { Dataset = IStockCorporateActionRepository.SyncDataset });
            return rows.ToDictionary(r => r.StockId, r => DateTime.ParseExact(r.CheckedAt, "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
        }

        public async Task<DateTime?> GetReloadCutoffAsync()
        {
            using var connection = new SqliteConnection(_connectionString);
            string? at = await connection.ExecuteScalarAsync<string?>(
                "SELECT CheckedAt FROM FinMindSyncLog WHERE StockId = @StockId AND Dataset = @Dataset",
                new { StockId = IStockCorporateActionRepository.ReloadMarkerStockId, Dataset = IStockCorporateActionRepository.ReloadDataset });
            return at == null ? null : DateTime.ParseExact(at, "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        }

        public async Task SetReloadCutoffAsync(DateTime? cutoff)
        {
            using var connection = new SqliteConnection(_connectionString);
            var key = new { StockId = IStockCorporateActionRepository.ReloadMarkerStockId, Dataset = IStockCorporateActionRepository.ReloadDataset };
            if (cutoff == null)
            {
                await connection.ExecuteAsync("DELETE FROM FinMindSyncLog WHERE StockId = @StockId AND Dataset = @Dataset", key);
                return;
            }
            await connection.ExecuteAsync(@"
                INSERT INTO FinMindSyncLog (StockId, Dataset, LastDate, CheckedAt)
                VALUES (@StockId, @Dataset, @LastDate, @CheckedAt)
                ON CONFLICT(StockId, Dataset) DO UPDATE SET LastDate = excluded.LastDate, CheckedAt = excluded.CheckedAt;",
                new { key.StockId, key.Dataset, LastDate = cutoff.Value.ToString("yyyy-MM-dd"), CheckedAt = cutoff.Value.ToString("yyyy-MM-dd HH:mm:ss") });
        }

        public async Task LogSyncedAsync(string stockId, DateTime syncedAt)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.ExecuteAsync(@"
                INSERT INTO FinMindSyncLog (StockId, Dataset, LastDate, CheckedAt)
                VALUES (@StockId, @Dataset, @LastDate, @CheckedAt)
                ON CONFLICT(StockId, Dataset) DO UPDATE SET LastDate = excluded.LastDate, CheckedAt = excluded.CheckedAt;",
                new { StockId = stockId, Dataset = IStockCorporateActionRepository.SyncDataset, LastDate = syncedAt.ToString("yyyy-MM-dd"), CheckedAt = syncedAt.ToString("yyyy-MM-dd HH:mm:ss") });
        }

        public async Task<int> UpsertAsync(IEnumerable<StockCorporateActionEntity> rows)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();
            using var transaction = connection.BeginTransaction();
            int affected = await connection.ExecuteAsync(@"
                INSERT INTO StockExRightEvent (StockId, ExDate, PreClose, RefPrice)
                VALUES (@StockId, @ExDate, @PreClose, @RefPrice)
                ON CONFLICT(StockId, ExDate) DO UPDATE SET
                    PreClose = excluded.PreClose, RefPrice = excluded.RefPrice;",
                rows, transaction);
            transaction.Commit();
            return affected;
        }

        public async Task<IEnumerable<StockCorporateActionEntity>> GetByStockIdAsync(string stockId)
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.QueryAsync<StockCorporateActionEntity>(
                "SELECT StockId, ExDate, PreClose, RefPrice FROM StockExRightEvent WHERE StockId = @StockId ORDER BY ExDate",
                new { StockId = stockId });
        }

        public async Task<(int Stocks, int Events)> GetSummaryAsync()
        {
            using var connection = new SqliteConnection(_connectionString);
            var row = await connection.QuerySingleAsync<SummaryRow>(
                "SELECT COUNT(DISTINCT StockId) AS Stocks, COUNT(*) AS Events FROM StockExRightEvent");
            return ((int)row.Stocks, (int)row.Events);
        }

        private sealed class SummaryRow
        {
            public long Stocks { get; set; }
            public long Events { get; set; }
        }
    }
}
