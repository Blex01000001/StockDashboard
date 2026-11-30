using Dapper;
using Microsoft.Data.Sqlite;

namespace StockDashboard.Repositories
{
    /// <summary>
    /// 程式啟動時確保資料表存在 (CREATE TABLE IF NOT EXISTS)。
    /// 已存在的資料表與資料完全不會被修改；全新環境則會自動建立空的資料表。
    /// </summary>
    public static class DatabaseInitializer
    {
        private const string CreateTablesSql = @"
            CREATE TABLE IF NOT EXISTS StockDailyPrice (
                StockId     TEXT NOT NULL,
                TradeDate   TEXT NOT NULL,      -- yyyy-MM-dd
                Volume      INTEGER,            -- 成交股數
                Amount      INTEGER,            -- 成交金額
                OpenPrice   REAL,
                HighPrice   REAL,
                LowPrice    REAL,
                ClosePrice  REAL,
                PriceChange REAL,               -- 漲跌價差
                TradeCount  INTEGER,            -- 成交筆數
                Note        TEXT,
                PRIMARY KEY (StockId, TradeDate)
            );

            -- 依產業批次同步日線的進度：HistoryReached = 1 表示已追溯到該股票的上市日 (之後不必再往前查)
            CREATE TABLE IF NOT EXISTS PriceSyncLog (
                StockId        TEXT PRIMARY KEY,
                HistoryReached INTEGER NOT NULL DEFAULT 0,
                UpdatedAt      TEXT
            );

            -- 證交所同步的股票代號清單 (含 ETF)。
            -- 注意：StockList 是使用者既有的「上市公司基本資料」表 (中文欄位)，本程式只讀取、不建立也不修改。
            -- 個股每日三大法人 (T86 買賣超 + MI_QFIIS 外資持股)，單位：股
            CREATE TABLE IF NOT EXISTS InstitutionalDaily (
                StockId           TEXT NOT NULL,
                TradeDate         TEXT NOT NULL,      -- yyyy-MM-dd
                ForeignNet        INTEGER,            -- 外陸資買賣超 (不含外資自營商)
                ForeignDealerNet  INTEGER,            -- 外資自營商買賣超
                TrustNet          INTEGER,            -- 投信買賣超
                DealerNet         INTEGER,            -- 自營商買賣超
                TotalNet          INTEGER,            -- 三大法人買賣超
                IssuedShares      INTEGER,            -- 發行股數
                ForeignShares     INTEGER,            -- 外資及陸資持有股數
                ForeignHoldingPct REAL,               -- 外資及陸資持股比率 (%)
                PRIMARY KEY (StockId, TradeDate)
            );

            -- 三大法人同步紀錄：哪一天、哪個來源已查過 (含非交易日)，避免重複請求證交所
            CREATE TABLE IF NOT EXISTS InstitutionalSyncLog (
                TradeDate TEXT NOT NULL,              -- yyyy-MM-dd
                Source    TEXT NOT NULL,              -- T86 / MI_QFIIS
                HasData   INTEGER NOT NULL,           -- 1 = 有資料，0 = 當天無資料 (假日或尚未公布)
                CheckedAt TEXT NOT NULL,              -- yyyy-MM-dd HH:mm:ss
                PRIMARY KEY (TradeDate, Source)
            );

            -- FinMind 個股同步紀錄：每檔股票、每個資料集最後同步到哪一天 (下次只補之後的資料)
            CREATE TABLE IF NOT EXISTS FinMindSyncLog (
                StockId   TEXT NOT NULL,
                Dataset   TEXT NOT NULL,              -- TaiwanStockInstitutionalInvestorsBuySell / TaiwanStockShareholding
                LastDate  TEXT NOT NULL,              -- yyyy-MM-dd，請求的結束日
                CheckedAt TEXT NOT NULL,              -- yyyy-MM-dd HH:mm:ss
                PRIMARY KEY (StockId, Dataset)
            );

            -- 每日原油價格 (oilpriceapi.com Brent，當日均價，美元 / 桶)
            CREATE TABLE IF NOT EXISTS OilPriceDaily (
                Code      TEXT NOT NULL,              -- 例如 BRENT_CRUDE_USD
                TradeDate TEXT NOT NULL,              -- yyyy-MM-dd (UTC 日期)
                Price     REAL NOT NULL,
                PRIMARY KEY (Code, TradeDate)
            );

            -- 每日指數 K 線 (Yahoo Finance，例如費城半導體指數 SOX)；TradeDate 是該指數所在市場的交易日 (美股為美東日期)
            CREATE TABLE IF NOT EXISTS MarketIndexDaily (
                Code      TEXT NOT NULL,              -- 例如 SOX
                TradeDate TEXT NOT NULL,              -- yyyy-MM-dd
                Open      REAL NOT NULL,
                High      REAL NOT NULL,
                Low       REAL NOT NULL,
                Close     REAL NOT NULL,
                Volume    INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (Code, TradeDate)
            );

            -- 除權息事件 (還原股價用)；還原係數 = RefPrice / PreClose
            -- 表名不用 StockCorporateAction：使用者的 stock.db 已有同名但欄位不同的表，IF NOT EXISTS 會略過建立
            CREATE TABLE IF NOT EXISTS StockExRightEvent (
                StockId  TEXT NOT NULL,
                ExDate   TEXT NOT NULL,               -- yyyy-MM-dd，除權息交易日
                PreClose REAL NOT NULL,               -- 除權息前一交易日收盤價
                RefPrice REAL NOT NULL,               -- 除權息參考價
                PRIMARY KEY (StockId, ExDate)
            );

            -- 圖表事件標記 (K 線圖與多檔比較圖上的垂直虛線)；StockId 為空 = 全部股票都顯示
            CREATE TABLE IF NOT EXISTS ChartEvent (
                Id        INTEGER PRIMARY KEY AUTOINCREMENT,
                EventDate TEXT NOT NULL,              -- yyyy-MM-dd，不是交易日時畫圖對齊到下一個交易日
                Title     TEXT NOT NULL,              -- 圖上顯示的簡短標題
                Note      TEXT,                       -- 完整說明
                StockId   TEXT                        -- 空 = 全部股票
            );

            CREATE TABLE IF NOT EXISTS StockNameList (
                StockId   TEXT NOT NULL PRIMARY KEY,
                StockName TEXT NOT NULL,
                Market    TEXT NOT NULL DEFAULT 'TWSE',  -- TWSE = 上市；預留 TPEx = 上櫃
                UpdatedAt TEXT NOT NULL                  -- yyyy-MM-dd HH:mm:ss
            );";

        // 使用者指定的預設事件 (全部股票都顯示)
        private const string SeedChartEventsSql = @"
            INSERT INTO ChartEvent (EventDate, Title, Note, StockId) VALUES
                ('2025-04-07', '對等關稅 32%', '川普宣布對台灣課徵高達 32% 的對等關稅', NULL),
                ('2026-02-28', '美國打擊伊朗', '美國打擊伊朗', NULL),
                ('2026-11-12', '黃仁勳辭職', '黃仁勳宣布辭職', NULL);";

        public static async Task InitializeAsync(IConfiguration configuration, ILogger logger)
        {
            string? connectionString = configuration.GetConnectionString("DefaultConnection");
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                logger.LogError("appsettings.json 中找不到 ConnectionStrings:DefaultConnection，資料庫功能將無法使用。");
                return;
            }

            try
            {
                using var connection = new SqliteConnection(connectionString);
                await connection.OpenAsync();

                // ChartEvent 只在「第一次建立」時寫入預設事件 (之後使用者刪光也不會再補回來)
                bool chartEventExisted = await connection.ExecuteScalarAsync<long>(
                    "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'ChartEvent'") > 0;
                await connection.ExecuteAsync(CreateTablesSql);
                if (!chartEventExisted) await connection.ExecuteAsync(SeedChartEventsSql);

                // 印出實際使用的資料庫檔案，方便確認連到的是哪一個 stock.db
                logger.LogInformation("SQLite 資料庫：{DataSource}", connection.DataSource);
            }
            catch (Exception ex)
            {
                // 資料庫有問題時仍讓網站啟動，錯誤會顯示在各頁面的訊息中
                logger.LogError(ex, "初始化 SQLite 資料庫失敗");
            }
        }
    }
}
