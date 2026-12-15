using Dapper;
using Microsoft.Data.Sqlite;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Repositories.Implements
{
    /// <summary>StockAnnouncement (重大訊息) 的存取入口。</summary>
    public class StockAnnouncementRepository : IStockAnnouncementRepository
    {
        private readonly string _connectionString;

        public StockAnnouncementRepository(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new ArgumentNullException(nameof(configuration), "系統設定中遺失 DefaultConnection 連線字串。");
        }

        public async Task<int> InsertNewAsync(IEnumerable<StockAnnouncementEntity> rows)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();
            using var transaction = connection.BeginTransaction();
            int inserted = 0;
            foreach (var row in rows)
                inserted += await connection.ExecuteAsync(@"
                    INSERT OR IGNORE INTO StockAnnouncement (StockId, Date, Time, Subject, Content, Source)
                    VALUES (@StockId, @Date, @Time, @Subject, @Content, @Source);", row, transaction);
            transaction.Commit();
            return inserted;
        }

        public async Task<IEnumerable<StockAnnouncementEntity>> GetByStockIdAsync(string stockId)
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.QueryAsync<StockAnnouncementEntity>(
                "SELECT StockId, Date, Time, Subject, Content, Source FROM StockAnnouncement WHERE StockId = @StockId ORDER BY Date DESC, Time DESC",
                new { StockId = stockId });
        }

        public async Task<int> CountByYearAsync(string stockId, int year)
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM StockAnnouncement WHERE StockId = @StockId AND Source = 'mops' AND Date >= @From AND Date < @To",
                new { StockId = stockId, From = $"{year:0000}-01-01", To = $"{year + 1:0000}-01-01" });
        }
    }
}
