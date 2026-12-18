using Dapper;
using Microsoft.Data.Sqlite;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Repositories.Implements
{
    /// <summary>HoldingTrade (持股交易)、HoldingDividendOverride (股利手動修正) 的存取入口。</summary>
    public class HoldingTradeRepository : IHoldingTradeRepository
    {
        private const string Columns = "Id, StockId, TradeDate, Seq, Side, Shares, Price, Fee, Tax, Note, FeeManual, Margin";
        /// <summary>預設手續費折數倍率：3.7 折</summary>
        public const double DefaultFeeDiscount = 0.37;
        /// <summary>預設融資成數：6 成 (借款 = 成交金額 × 成數)</summary>
        public const double DefaultMarginRatio = 0.6;
        /// <summary>預設融資年利率：4.5%</summary>
        public const double DefaultMarginRate = 0.045;
        private readonly string _connectionString;

        public HoldingTradeRepository(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new ArgumentNullException(nameof(configuration), "系統設定中遺失 DefaultConnection 連線字串。");
        }

        public async Task<IEnumerable<HoldingTradeEntity>> GetByStockIdAsync(string stockId)
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.QueryAsync<HoldingTradeEntity>(
                $"SELECT {Columns} FROM HoldingTrade WHERE StockId = @StockId ORDER BY TradeDate, Seq, Id", new { StockId = stockId });
        }

        public async Task<IEnumerable<HoldingTradeEntity>> GetAllAsync()
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.QueryAsync<HoldingTradeEntity>(
                $"SELECT {Columns} FROM HoldingTrade ORDER BY StockId, TradeDate, Seq, Id");
        }

        public async Task<long> AddAsync(HoldingTradeEntity trade)
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.ExecuteScalarAsync<long>(@"
                INSERT INTO HoldingTrade (StockId, TradeDate, Seq, Side, Shares, Price, Fee, Tax, Note, FeeManual, Margin)
                VALUES (@StockId, @TradeDate,
                        CASE WHEN @Seq > 0 THEN @Seq
                             ELSE COALESCE((SELECT MAX(Seq) FROM HoldingTrade WHERE StockId = @StockId AND TradeDate = @TradeDate), 0) + 1 END,
                        @Side, @Shares, @Price, @Fee, @Tax, @Note, @FeeManual, @Margin);
                SELECT last_insert_rowid();", trade);
        }

        public async Task<bool> UpdateAsync(HoldingTradeEntity trade)
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.ExecuteAsync(@"
                UPDATE HoldingTrade SET TradeDate = @TradeDate,
                    Seq = CASE WHEN @Seq > 0 THEN @Seq
                               ELSE COALESCE((SELECT MAX(Seq) FROM HoldingTrade WHERE StockId = @StockId AND TradeDate = @TradeDate AND Id <> @Id), 0) + 1 END,
                    Side = @Side, Shares = @Shares, Price = @Price, Fee = @Fee, Tax = @Tax, Note = @Note, FeeManual = @FeeManual, Margin = @Margin
                WHERE Id = @Id AND StockId = @StockId", trade) > 0;
        }

        public async Task<double> GetFeeDiscountAsync()
        {
            using var connection = new SqliteConnection(_connectionString);
            string? v = await connection.ExecuteScalarAsync<string?>("SELECT Value FROM HoldingSetting WHERE Key = 'FeeDiscount'");
            return double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && d > 0 && d <= 1
                ? d : DefaultFeeDiscount;
        }

        public async Task SetFeeDiscountAsync(double factor)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.ExecuteAsync("INSERT OR REPLACE INTO HoldingSetting (Key, Value) VALUES ('FeeDiscount', @V)",
                new { V = factor.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        }

        public async Task<double> GetMarginRateAsync()
        {
            using var connection = new SqliteConnection(_connectionString);
            string? v = await connection.ExecuteScalarAsync<string?>("SELECT Value FROM HoldingSetting WHERE Key = 'MarginRate'");
            return double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && d >= 0 && d <= 0.3
                ? d : DefaultMarginRate;
        }

        public async Task SetMarginRateAsync(double rate)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.ExecuteAsync("INSERT OR REPLACE INTO HoldingSetting (Key, Value) VALUES ('MarginRate', @V)",
                new { V = rate.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        }

        public async Task<double> GetMarginRatioAsync()
        {
            using var connection = new SqliteConnection(_connectionString);
            string? v = await connection.ExecuteScalarAsync<string?>("SELECT Value FROM HoldingSetting WHERE Key = 'MarginRatio'");
            return double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && d >= 0 && d <= 1
                ? d : DefaultMarginRatio;
        }

        public async Task SetMarginRatioAsync(double ratio)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.ExecuteAsync("INSERT OR REPLACE INTO HoldingSetting (Key, Value) VALUES ('MarginRatio', @V)",
                new { V = ratio.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        }

        public async Task<bool> DeleteAsync(long id)
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.ExecuteAsync("DELETE FROM HoldingTrade WHERE Id = @Id", new { Id = id }) > 0;
        }

        public async Task<int> ClearAllAsync()
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();
            using var tx = connection.BeginTransaction();
            int n = await connection.ExecuteAsync("DELETE FROM HoldingTrade", transaction: tx);
            await connection.ExecuteAsync("DELETE FROM HoldingDividendOverride", transaction: tx);
            tx.Commit();
            return n;
        }

        public async Task<IEnumerable<HoldingDividendOverrideEntity>> GetOverridesAsync(string stockId)
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.QueryAsync<HoldingDividendOverrideEntity>(
                "SELECT StockId, ExDate, CashAmount FROM HoldingDividendOverride WHERE StockId = @StockId", new { StockId = stockId });
        }

        public async Task SetOverrideAsync(HoldingDividendOverrideEntity row)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.ExecuteAsync(
                "INSERT OR REPLACE INTO HoldingDividendOverride (StockId, ExDate, CashAmount) VALUES (@StockId, @ExDate, @CashAmount)", row);
        }

        public async Task DeleteOverrideAsync(string stockId, string exDate)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.ExecuteAsync(
                "DELETE FROM HoldingDividendOverride WHERE StockId = @StockId AND ExDate = @ExDate", new { StockId = stockId, ExDate = exDate });
        }
    }
}
