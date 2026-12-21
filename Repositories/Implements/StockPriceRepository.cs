using Microsoft.Data.Sqlite;
using StockDashboard.Models;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories.Interfaces;
using Dapper;


namespace StockDashboard.Repositories.Implements
{
    /// <summary>
    /// StockDailyPrice 資料表的唯一存取入口。
    /// 所有頁面 / Service 都應透過此類別讀寫股價，不要在 Razor 元件內直接寫 SQL。
    /// </summary>
    public class StockPriceRepository : IStockPriceRepository, IPriceCoverageRepository, ILatestCloseRepository
    {
        private sealed class LatestClose { public string TradeDate { get; set; } = string.Empty; public double ClosePrice { get; set; } }

        public async Task<Dictionary<string, (string Date, double Close)>> GetLatestClosesAsync(IEnumerable<string> stockIds)
        {
            var result = new Dictionary<string, (string Date, double Close)>();
            using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();
            // 逐檔用 (StockId, TradeDate) 主鍵索引取最新一筆 (比整張表 GROUP BY 快)
            foreach (string id in stockIds.Distinct())
            {
                var row = await connection.QueryFirstOrDefaultAsync<LatestClose>(
                    "SELECT TradeDate, ClosePrice FROM StockDailyPrice WHERE StockId = @id AND ClosePrice IS NOT NULL ORDER BY TradeDate DESC LIMIT 1", new { id });
                if (row != null) result[id] = (row.TradeDate, row.ClosePrice);
            }
            return result;
        }

        private readonly string _connectionString;

        // 明確列出需要的欄位，避免使用 SELECT *，這在大型查詢中能顯著降低記憶體佔用與 I/O 成本
        private const string AllColumns = @"
                    StockId, TradeDate, Volume, Amount,
                    OpenPrice, HighPrice, LowPrice, ClosePrice,
                    PriceChange, TradeCount, Note";

        // 透過建構子注入 IConfiguration，統一從 appsettings.json 讀取組態
        public StockPriceRepository(IConfiguration configuration)
        {
            // 採用 Fail-fast (快速失敗) 原則：若系統找不到連線字串，應立即拋出例外，而非等到查詢時才報錯。
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                ?? throw new ArgumentNullException(nameof(configuration), "系統設定中遺失 DefaultConnection 連線字串。");
        }

        public async Task<IEnumerable<StockDailyPriceEntity>> GetHistoricalPricesAsync(string stockId, string startDate, string endDate)
        {
            // 使用 using var 確保離開作用域時，確實關閉並釋放資料庫連線
            using var connection = new SqliteConnection(_connectionString);

            string sql = $@"
                SELECT {AllColumns}
                FROM StockDailyPrice
                WHERE StockId = @StockId
                  AND TradeDate >= @StartDate
                  AND TradeDate <= @EndDate
                ORDER BY TradeDate ASC";

            return await connection.QueryAsync<StockDailyPriceEntity>(sql, new
            {
                StockId = stockId,
                StartDate = startDate,
                EndDate = endDate
            });
        }

        public async Task<IEnumerable<StockDailyPriceEntity>> GetMultipleHistoricalPricesAsync(IEnumerable<string> stockIds, string startDate, string endDate)
        {
            using var connection = new SqliteConnection(_connectionString);

            // Dapper 針對 IN 語法的支援：它會自動將 @StockIds 展開為參數化查詢 (如 @StockIds1, @StockIds2...)，
            // 避免了 SQL Injection 風險，同時保持語法簡潔。
            string sql = $@"
                SELECT {AllColumns}
                FROM StockDailyPrice
                WHERE StockId IN @StockIds
                  AND TradeDate >= @StartDate
                  AND TradeDate <= @EndDate
                ORDER BY TradeDate ASC";

            return await connection.QueryAsync<StockDailyPriceEntity>(sql, new
            {
                StockIds = stockIds,
                StartDate = startDate,
                EndDate = endDate
            });
        }

        public async Task<IEnumerable<StockDataPoint>> GetAllCandlesAsync(string stockId)
        {
            using var connection = new SqliteConnection(_connectionString);

            // 證交所當日無成交時價格為 "--" (存成 NULL)，這種日子無法畫 K 棒也無法判斷型態，直接略過
            string sql = @"
                SELECT
                    TradeDate AS Date,
                    OpenPrice AS Open,
                    HighPrice AS High,
                    LowPrice AS Low,
                    ClosePrice AS Close,
                    IFNULL(Volume, 0) AS Volume
                FROM StockDailyPrice
                WHERE StockId = @StockId
                  AND OpenPrice IS NOT NULL AND HighPrice IS NOT NULL
                  AND LowPrice IS NOT NULL AND ClosePrice IS NOT NULL
                ORDER BY TradeDate ASC";

            return await connection.QueryAsync<StockDataPoint>(sql, new { StockId = stockId });
        }

        public async Task<int> UpsertPricesAsync(IEnumerable<StockDailyPriceEntity> prices)
        {
            // 使用 SQLite 的 INSERT OR REPLACE 語法：
            // 若 PRIMARY KEY (StockId, TradeDate) 已存在就整筆覆寫，不存在就新增。
            string sql = @"
                INSERT OR REPLACE INTO StockDailyPrice
                (StockId, TradeDate, Volume, Amount, OpenPrice, HighPrice, LowPrice, ClosePrice, PriceChange, TradeCount)
                VALUES
                (@StockId, @TradeDate, @Volume, @Amount, @OpenPrice, @HighPrice, @LowPrice, @ClosePrice, @PriceChange, @TradeCount);";

            using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();

            // 批次寫入包在同一個交易 (Transaction) 中：
            // SQLite 預設每一筆 INSERT 都是獨立交易 (每筆都寫一次硬碟)，包起來後速度可快上數十倍，
            // 且中途失敗會整批還原，不會留下寫一半的資料。
            using var transaction = connection.BeginTransaction();
            int affectedRows = await connection.ExecuteAsync(sql, prices, transaction);
            transaction.Commit();

            return affectedRows;
        }

        public async Task<Dictionary<string, string>> GetMonthLastDatesAsync(string stockId)
        {
            using var connection = new SqliteConnection(_connectionString);
            var rows = await connection.QueryAsync<(string Month, string LastDate)>(
                @"SELECT substr(TradeDate, 1, 7) AS Month, MAX(TradeDate) AS LastDate
                  FROM StockDailyPrice WHERE StockId = @StockId GROUP BY substr(TradeDate, 1, 7)", new { StockId = stockId });
            return rows.ToDictionary(r => r.Month, r => r.LastDate);
        }

        public async Task<List<string>> GetStalledStockIdsAsync(int windowDays, int max, int minTradingDaysBehind = 2)
        {
            using var connection = new SqliteConnection(_connectionString);
            // 資料庫裡最新的幾個交易日 (全市場有任何一檔有資料的日期)；落後幾個交易日以此計算
            var recent = (await connection.QueryAsync<string>(
                "SELECT DISTINCT TradeDate FROM StockDailyPrice ORDER BY TradeDate DESC LIMIT @N",
                new { N = Math.Max(1, minTradingDaysBehind) })).ToList();
            if (recent.Count == 0 || !DateTime.TryParse(recent[0], out var newestDate)) return new List<string>();
            // 只有「最新一天沒成交」的股票 (特別股、反向 ETF 等) 不算停止更新：最後一筆要早於「往前第 N 個交易日」才算
            string cutoff = recent[^1];
            var rows = await connection.QueryAsync<string>(
                @"SELECT StockId FROM StockDailyPrice GROUP BY StockId
                  HAVING MAX(TradeDate) < @Cutoff AND MAX(TradeDate) >= @Earliest
                  ORDER BY MAX(TradeDate) DESC, StockId LIMIT @Max",
                new { Cutoff = cutoff, Earliest = newestDate.AddDays(-windowDays).ToString("yyyy-MM-dd"), Max = max });
            return rows.ToList();
        }

        public async Task<bool> IsHistoryReachedAsync(string stockId)
        {
            using var connection = new SqliteConnection(_connectionString);
            return await connection.ExecuteScalarAsync<long>(
                "SELECT COUNT(*) FROM PriceSyncLog WHERE StockId = @StockId AND HistoryReached = 1", new { StockId = stockId }) > 0;
        }

        public async Task SetHistoryReachedAsync(string stockId)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.ExecuteAsync(@"
                INSERT INTO PriceSyncLog (StockId, HistoryReached, UpdatedAt) VALUES (@StockId, 1, @Now)
                ON CONFLICT(StockId) DO UPDATE SET HistoryReached = 1, UpdatedAt = excluded.UpdatedAt;",
                new { StockId = stockId, Now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") });
        }

        public async Task<Dictionary<string, (bool HasData, DateTime CheckedAt)>> GetMarketDailyCheckedAsync()
        {
            using var connection = new SqliteConnection(_connectionString);
            var rows = await connection.QueryAsync<(string TradeDate, long HasData, string CheckedAt)>(
                "SELECT TradeDate, HasData, CheckedAt FROM DailyMarketSyncLog");
            return rows.ToDictionary(
                r => r.TradeDate,
                r => (r.HasData == 1, DateTime.ParseExact(r.CheckedAt, "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)));
        }

        public async Task LogMarketDailyCheckAsync(string tradeDate, bool hasData, DateTime checkedAt)
        {
            using var connection = new SqliteConnection(_connectionString);
            await connection.ExecuteAsync(@"
                INSERT INTO DailyMarketSyncLog (TradeDate, HasData, CheckedAt) VALUES (@TradeDate, @HasData, @CheckedAt)
                ON CONFLICT(TradeDate) DO UPDATE SET HasData = excluded.HasData, CheckedAt = excluded.CheckedAt;",
                new { TradeDate = tradeDate, HasData = hasData ? 1 : 0, CheckedAt = checkedAt.ToString("yyyy-MM-dd HH:mm:ss") });
        }
    }
}
