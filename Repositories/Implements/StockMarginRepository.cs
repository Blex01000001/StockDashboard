using Dapper;
using Microsoft.Data.Sqlite;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Repositories.Implements
{
    /// <summary>StockMarginDaily (每日融資融券) 的存取入口。</summary>
    public class StockMarginRepository : IStockMarginRepository
    {
        private const string Columns = @"StockId, TradeDate, MarginBuy, MarginSell, MarginCashRepay, MarginPrevBalance, MarginBalance, MarginLimit,
                ShortSell, ShortBuy, ShortCashRepay, ShortPrevBalance, ShortBalance, ShortLimit, OffsetLoanAndShort";

        private readonly string _connectionString;

        public StockMarginRepository(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new ArgumentNullException(nameof(configuration), "系統設定中遺失 DefaultConnection 連線字串。");
        }

        public async Task<int> UpsertAsync(IEnumerable<StockMarginDailyEntity> rows)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();
            using var transaction = connection.BeginTransaction();
            int affected = await connection.ExecuteAsync($@"
                INSERT INTO StockMarginDaily ({Columns})
                VALUES (@StockId, @TradeDate, @MarginBuy, @MarginSell, @MarginCashRepay, @MarginPrevBalance, @MarginBalance, @MarginLimit,
                        @ShortSell, @ShortBuy, @ShortCashRepay, @ShortPrevBalance, @ShortBalance, @ShortLimit, @OffsetLoanAndShort)
                ON CONFLICT(StockId, TradeDate) DO UPDATE SET
                    MarginBuy = excluded.MarginBuy, MarginSell = excluded.MarginSell, MarginCashRepay = excluded.MarginCashRepay,
                    MarginPrevBalance = excluded.MarginPrevBalance, MarginBalance = excluded.MarginBalance, MarginLimit = excluded.MarginLimit,
                    ShortSell = excluded.ShortSell, ShortBuy = excluded.ShortBuy, ShortCashRepay = excluded.ShortCashRepay,
                    ShortPrevBalance = excluded.ShortPrevBalance, ShortBalance = excluded.ShortBalance, ShortLimit = excluded.ShortLimit,
                    OffsetLoanAndShort = excluded.OffsetLoanAndShort;",
                rows, transaction);
            transaction.Commit();
            return affected;
        }

        public async Task<IEnumerable<StockMarginDailyEntity>> GetByStockIdAsync(string stockId)
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.QueryAsync<StockMarginDailyEntity>(
                $"SELECT {Columns} FROM StockMarginDaily WHERE StockId = @StockId ORDER BY TradeDate",
                new { StockId = stockId });
        }

        public async Task<string?> GetLastDateAsync()
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.ExecuteScalarAsync<string?>("SELECT MAX(TradeDate) FROM StockMarginDaily");
        }

        public async Task<HashSet<string>> GetCompleteDatesAsync(int minRows)
        {
            using var connection = new SqliteConnection(_connectionString);
            var dates = await connection.QueryAsync<string>(
                "SELECT TradeDate FROM StockMarginDaily GROUP BY TradeDate HAVING COUNT(*) >= @MinRows", new { MinRows = minRows });
            return dates.ToHashSet(StringComparer.Ordinal);
        }
    }
}
