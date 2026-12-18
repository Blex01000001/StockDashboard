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

            -- 逐日全市場日線同步 (MI_INDEX) 的紀錄：哪一天查過、有沒有資料 (含非交易日)；續跑與補缺用，不必重複請求證交所
            CREATE TABLE IF NOT EXISTS DailyMarketSyncLog (
                TradeDate TEXT NOT NULL PRIMARY KEY,  -- yyyy-MM-dd
                HasData   INTEGER NOT NULL,           -- 1 = 有資料，0 = 當天無資料 (假日或尚未公布)
                CheckedAt TEXT NOT NULL               -- yyyy-MM-dd HH:mm:ss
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
            -- 資料更新頁的摘要 (最早／最晚／交易日數) 只掃這個索引，不必掃整張數百萬筆的表
            CREATE INDEX IF NOT EXISTS IX_InstitutionalDaily_TradeDate ON InstitutionalDaily (TradeDate);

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

            -- 個股股利 (除權息資訊：標記與歷史表用)；一列 = 一次股利決議 (如「111年第3季」)
            CREATE TABLE IF NOT EXISTS StockDividendPolicy (
                StockId       TEXT NOT NULL,
                Period        TEXT NOT NULL,          -- 股利所屬期間原文，例如 111年第3季 (民國年)
                CashDividend  REAL NOT NULL,          -- 現金股利 (元/股)
                StockDividend REAL NOT NULL,          -- 股票股利 (元/股，面額 10 元)
                CashExDate    TEXT NOT NULL,          -- yyyy-MM-dd，除息交易日；沒有為空字串
                StockExDate   TEXT NOT NULL,          -- yyyy-MM-dd，除權交易日；沒有為空字串
                PRIMARY KEY (StockId, Period)
            );

            -- 個股單季 EPS (除權息表的 EPS 與現金配發率用)；Year = 西元年、Quarter = 1~4 (財報期間的季底月份 3/6/9/12)
            CREATE TABLE IF NOT EXISTS StockQuarterEps (
                StockId TEXT NOT NULL,
                Year    INTEGER NOT NULL,
                Quarter INTEGER NOT NULL,
                Eps     REAL NOT NULL,                -- 基本每股盈餘 (單季)
                PRIMARY KEY (StockId, Year, Quarter)
            );

            -- 個股單季損益 (FinMind TaiwanStockFinancialStatements，與 EPS 同一個請求；三率 = 毛利／營業利益／淨利 ÷ 營收，畫面端計算)
            CREATE TABLE IF NOT EXISTS StockQuarterIncome (
                StockId         TEXT NOT NULL,
                Year            INTEGER NOT NULL,
                Quarter         INTEGER NOT NULL,
                Revenue         REAL,                 -- 營業收入 (元，單季)
                GrossProfit     REAL,                 -- 營業毛利
                OperatingIncome REAL,                 -- 營業利益
                NetIncome       REAL,                 -- 稅後淨利 (IncomeAfterTaxes)
                PRIMARY KEY (StockId, Year, Quarter)
            );

            -- 個股月營收 (FinMind TaiwanStockMonthRevenue)；鍵 = 營收所屬年月
            CREATE TABLE IF NOT EXISTS StockMonthRevenue (
                StockId      TEXT NOT NULL,
                RevenueYear  INTEGER NOT NULL,        -- 西元年
                RevenueMonth INTEGER NOT NULL,        -- 1~12
                Revenue      INTEGER NOT NULL,        -- 當月營收 (元)
                ReportDate   TEXT NOT NULL,           -- yyyy-MM-dd，FinMind 的 date (公布當月 1 日)
                PRIMARY KEY (StockId, RevenueYear, RevenueMonth)
            );

            -- 個股資產負債表 (FinMind TaiwanStockBalanceSheet)；一科目一列，季底存量
            CREATE TABLE IF NOT EXISTS StockBalanceSheet (
                StockId    TEXT NOT NULL,
                Date       TEXT NOT NULL,             -- yyyy-MM-dd，財報期間的季底
                Type       TEXT NOT NULL,             -- FinMind 英文科目代號 (如 TotalAssets)
                Value      REAL NOT NULL,
                OriginName TEXT NOT NULL DEFAULT '',  -- 中文科目原名
                PRIMARY KEY (StockId, Date, Type)
            );

            -- 個股現金流量表 (FinMind TaiwanStockCashFlowsStatement)；一科目一列，數字為年初累計
            CREATE TABLE IF NOT EXISTS StockCashFlow (
                StockId    TEXT NOT NULL,
                Date       TEXT NOT NULL,             -- yyyy-MM-dd，財報期間的季底
                Type       TEXT NOT NULL,             -- FinMind 英文科目代號 (如 TotalAssets)
                Value      REAL NOT NULL,
                OriginName TEXT NOT NULL DEFAULT '',  -- 中文科目原名
                PRIMARY KEY (StockId, Date, Type)
            );

            -- 個股每日本益比、殖利率、股價淨值比 (FinMind TaiwanStockPER)；虧損公司本益比為 0
            CREATE TABLE IF NOT EXISTS StockValuationDaily (
                StockId       TEXT NOT NULL,
                TradeDate     TEXT NOT NULL,          -- yyyy-MM-dd
                Per           REAL,                   -- 本益比 (倍)
                Pbr           REAL,                   -- 股價淨值比 (倍)
                DividendYield REAL,                   -- 殖利率 (%)
                PRIMARY KEY (StockId, TradeDate)
            );

            -- 個股每日融資融券 (FinMind TaiwanStockMarginPurchaseShortSale)，單位：張
            CREATE TABLE IF NOT EXISTS StockMarginDaily (
                StockId            TEXT NOT NULL,
                TradeDate          TEXT NOT NULL,     -- yyyy-MM-dd
                MarginBuy          INTEGER,           -- 融資買進
                MarginSell         INTEGER,           -- 融資賣出
                MarginCashRepay    INTEGER,           -- 融資現金償還
                MarginPrevBalance  INTEGER,           -- 融資前日餘額
                MarginBalance      INTEGER,           -- 融資今日餘額
                MarginLimit        INTEGER,           -- 融資限額
                ShortSell          INTEGER,           -- 融券賣出
                ShortBuy           INTEGER,           -- 融券買進 (回補)
                ShortCashRepay     INTEGER,           -- 融券現券償還
                ShortPrevBalance   INTEGER,           -- 融券前日餘額
                ShortBalance       INTEGER,           -- 融券今日餘額
                ShortLimit         INTEGER,           -- 融券限額
                OffsetLoanAndShort INTEGER,           -- 資券互抵
                PRIMARY KEY (StockId, TradeDate)
            );

            -- 個股股權分散表 (FinMind TaiwanStockHoldingSharesPer，每週)；一列 = 某週某持股分級
            CREATE TABLE IF NOT EXISTS StockHoldingLevel (
                StockId TEXT NOT NULL,
                Date    TEXT NOT NULL,                -- yyyy-MM-dd
                Level   TEXT NOT NULL,                -- 持股分級原文，如 1-999、more than 1,000,001、total
                People  INTEGER,                      -- 人數
                Units   INTEGER,                      -- 股數
                Percent REAL,                         -- 占集保庫存數比例 (%)
                PRIMARY KEY (StockId, Date, Level)
            );

            -- 上市公司重大訊息 (證交所 OpenAPI 每日＋觀測站歷史回補)；除權息公告寫入前已濾掉
            CREATE TABLE IF NOT EXISTS StockAnnouncement (
                StockId TEXT NOT NULL,
                Date    TEXT NOT NULL,                -- yyyy-MM-dd，發言日期
                Time    TEXT NOT NULL,                -- HH:mm:ss，發言時間 (查不到時為空字串)
                Subject TEXT NOT NULL,                -- 主旨
                Content TEXT,                         -- 說明全文 (歷史回補可能沒有)
                Source  TEXT NOT NULL,                -- twse / mops
                PRIMARY KEY (StockId, Date, Time, Subject)
            );

            -- 圖表事件標記 (K 線圖與多檔比較圖上的垂直虛線)；StockId 為空 = 全部股票都顯示
            CREATE TABLE IF NOT EXISTS ChartEvent (
                Id        INTEGER PRIMARY KEY AUTOINCREMENT,
                EventDate TEXT NOT NULL,              -- yyyy-MM-dd，不是交易日時畫圖對齊到下一個交易日
                Title     TEXT NOT NULL,              -- 圖上顯示的簡短標題
                Note      TEXT,                       -- 完整說明
                StockId   TEXT                        -- 空 = 全部股票
            );

            -- 持股損益的交易紀錄：Side = B 買進／S 賣出／O 期初庫存 (Price = 每股成本)；Seq = 同一天的順序
            CREATE TABLE IF NOT EXISTS HoldingTrade (
                Id        INTEGER PRIMARY KEY AUTOINCREMENT,
                StockId   TEXT NOT NULL,
                TradeDate TEXT NOT NULL,              -- yyyy-MM-dd
                Seq       INTEGER NOT NULL DEFAULT 1,
                Side      TEXT NOT NULL,
                Shares    INTEGER NOT NULL,
                Price     REAL NOT NULL,
                Fee       REAL NOT NULL DEFAULT 0,
                Tax       REAL NOT NULL DEFAULT 0,
                Note      TEXT,
                FeeManual INTEGER NOT NULL DEFAULT 0,  -- 1 = 手續費是手動填的實際金額；0 = 依設定的折數自動計算 (Fee 欄只是當時的值)
                Margin    INTEGER NOT NULL DEFAULT 0,  -- 1 = 融資交易 (Side 仍是 B／S)
                Loan      REAL NOT NULL DEFAULT 0      -- 融資買進的借款金額
            );
            CREATE INDEX IF NOT EXISTS IX_HoldingTrade_Stock ON HoldingTrade (StockId, TradeDate);

            -- 持股損益的設定 (目前只有 FeeDiscount：券商手續費折數換算的倍率，0.37 = 3.7 折)
            CREATE TABLE IF NOT EXISTS HoldingSetting (
                Key   TEXT PRIMARY KEY,
                Value TEXT NOT NULL
            );

            -- 持股損益的股利手動修正 (現金股利總額，例如被扣二代健保)；沒有修正的除息日用 持股 × 每股股利 自動計算
            CREATE TABLE IF NOT EXISTS HoldingDividendOverride (
                StockId    TEXT NOT NULL,
                ExDate     TEXT NOT NULL,
                CashAmount REAL NOT NULL,
                PRIMARY KEY (StockId, ExDate)
            );

            -- LLM 對話紀錄：一段對話 = 一份報告 (第一則訊息是資料＋提示詞、第二則是報告) ＋ 之後的追問；CacheKey 相同的報告直接重用
            CREATE TABLE IF NOT EXISTS LlmConversation (
                Id          INTEGER PRIMARY KEY AUTOINCREMENT,
                StockId     TEXT NOT NULL,
                StockName   TEXT,
                Provider    TEXT NOT NULL,
                Model       TEXT NOT NULL,
                TemplateKey TEXT NOT NULL,
                RangeLabel  TEXT NOT NULL,
                CacheKey    TEXT NOT NULL,
                CreatedAt   TEXT NOT NULL,            -- yyyy-MM-dd HH:mm:ss
                UpdatedAt   TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_LlmConversation_CacheKey ON LlmConversation (CacheKey);

            CREATE TABLE IF NOT EXISTS LlmMessage (
                Id             INTEGER PRIMARY KEY AUTOINCREMENT,
                ConversationId INTEGER NOT NULL,
                Role           TEXT NOT NULL,         -- user／assistant
                Content        TEXT NOT NULL,
                Model          TEXT,
                PromptTokens   INTEGER,
                OutputTokens   INTEGER,
                CreatedAt      TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_LlmMessage_ConversationId ON LlmMessage (ConversationId);

            -- 使用者修改過的 LLM 提示詞 (每個範本一筆；刪除 = 恢復預設)
            CREATE TABLE IF NOT EXISTS LlmPromptOverride (
                TemplateKey TEXT NOT NULL PRIMARY KEY,
                Body        TEXT NOT NULL,
                UpdatedAt   TEXT NOT NULL             -- yyyy-MM-dd HH:mm:ss
            );

            -- 預設資料 (種子) 的套用紀錄：每一批只寫入一次，使用者刪掉後不會被補回來
            CREATE TABLE IF NOT EXISTS AppSeedLog (
                SeedName  TEXT NOT NULL PRIMARY KEY,
                AppliedAt TEXT NOT NULL               -- yyyy-MM-dd HH:mm:ss
            );

            -- 開站自動更新的最後成功日期 (台北時間 yyyy-MM-dd)：同一天多次開站只更新一次，上次失敗則再試
            CREATE TABLE IF NOT EXISTS AutoUpdateLog (
                Name            TEXT NOT NULL PRIMARY KEY,
                LastSuccessDate TEXT NOT NULL,        -- yyyy-MM-dd
                UpdatedAt       TEXT NOT NULL         -- yyyy-MM-dd HH:mm:ss
            );

            CREATE TABLE IF NOT EXISTS StockNameList (
                StockId   TEXT NOT NULL PRIMARY KEY,
                StockName TEXT NOT NULL,
                Market    TEXT NOT NULL DEFAULT 'TWSE',  -- TWSE = 上市；預留 TPEx = 上櫃
                UpdatedAt TEXT NOT NULL                  -- yyyy-MM-dd HH:mm:ss
            );";

        // 預設事件 (使用者指定，全部股票都顯示)。每一批只套用一次 (記在 AppSeedLog)：
        // v1 = 最早的三筆；v2 = 之後增加的重大事件。已存在同日期同標題的事件不會重複寫入。
        // 2025-04-07 的對等關稅已在 v1，v2 不再重複加。
        private const string SeedChartEventsV1Sql = @"
            INSERT INTO ChartEvent (EventDate, Title, Note, StockId)
            SELECT EventDate, Title, Note, NULL FROM (
                SELECT '2025-04-07' AS EventDate, '對等關稅 32%' AS Title, '川普宣布對台灣課徵高達 32% 的對等關稅' AS Note
                UNION ALL SELECT '2026-02-28', '美國打擊伊朗', '美國打擊伊朗'
                UNION ALL SELECT '2026-11-12', '黃仁勳辭職', '黃仁勳宣布辭職') s
            WHERE NOT EXISTS (SELECT 1 FROM ChartEvent c WHERE c.EventDate = s.EventDate AND c.Title = s.Title);";

        private const string SeedChartEventsV2Sql = @"
            INSERT INTO ChartEvent (EventDate, Title, Note, StockId)
            SELECT EventDate, Title, Note, NULL FROM (
                SELECT '2020-03-12' AS EventDate, 'WHO宣布疫情大流行' AS Title, '新冠疫情全球擴散，WHO 宣布大流行' AS Note
                UNION ALL SELECT '2021-05-12', '雙北三級警戒', '本土疫情升溫，雙北疫情升級至三級警戒'
                UNION ALL SELECT '2022-02-24', '俄烏戰爭爆發', '俄烏戰爭爆發'
                UNION ALL SELECT '2025-04-10', '暫緩關稅90天', '美國宣布暫緩對等關稅 90 天') s
            WHERE NOT EXISTS (SELECT 1 FROM ChartEvent c WHERE c.EventDate = s.EventDate AND c.Title = s.Title);";

        // 套用一批種子：已套用過就略過；套用後記錄 (使用者之後刪掉事件也不會再補回來)
        private static async Task ApplySeedAsync(SqliteConnection connection, string name, string sql)
        {
            bool applied = await connection.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM AppSeedLog WHERE SeedName = @name", new { name }) > 0;
            if (applied) return;
            await connection.ExecuteAsync(sql);
            await MarkSeedAppliedAsync(connection, name);
        }

        private static Task MarkSeedAppliedAsync(SqliteConnection connection, string name) =>
            connection.ExecuteAsync("INSERT OR IGNORE INTO AppSeedLog (SeedName, AppliedAt) VALUES (@name, datetime('now', 'localtime'))", new { name });

        // 舊的 HoldingTrade 沒有 Margin／Loan 欄 (融資交易)：補上
        private static async Task MigrateHoldingTradeMarginAsync(SqliteConnection connection)
        {
            foreach (var (col, def) in new[] { ("Margin", "INTEGER NOT NULL DEFAULT 0"), ("Loan", "REAL NOT NULL DEFAULT 0") })
            {
                bool has = await connection.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM pragma_table_info('HoldingTrade') WHERE name = @C", new { C = col }) > 0;
                if (!has) await connection.ExecuteAsync($"ALTER TABLE HoldingTrade ADD COLUMN {col} {def}");
            }
        }

        // 舊的 HoldingTrade 沒有 FeeManual 欄：補上，並把「手續費不等於預設算法 (0.1425%、最低 20)」的舊紀錄標成手動 (保留原金額)，其餘視為自動 (之後依折數計算)
        private static async Task MigrateHoldingTradeFeeManualAsync(SqliteConnection connection)
        {
            bool has = await connection.ExecuteScalarAsync<long>(
                "SELECT COUNT(*) FROM pragma_table_info('HoldingTrade') WHERE name = 'FeeManual'") > 0;
            if (has) return;
            await connection.ExecuteAsync("ALTER TABLE HoldingTrade ADD COLUMN FeeManual INTEGER NOT NULL DEFAULT 0");
            await connection.ExecuteAsync(@"UPDATE HoldingTrade SET FeeManual = 1
                WHERE Side <> 'O' AND ABS(Fee - MAX(20, Shares * Price * 0.001425)) > 0.5   -- 差 0.5 以內視為預設值 (四捨五入方式不同)");
        }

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

                // 預設事件：ChartEvent 表在這次之前就存在 (舊資料庫) 代表 v1 早已寫過，只標記不重寫；之後使用者刪掉也不會補回來
                bool chartEventExisted = await connection.ExecuteScalarAsync<long>(
                    "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'ChartEvent'") > 0;
                await connection.ExecuteAsync(CreateTablesSql);
                await MigrateHoldingTradeFeeManualAsync(connection);
                await MigrateHoldingTradeMarginAsync(connection);
                if (chartEventExisted) await MarkSeedAppliedAsync(connection, "ChartEvent.v1");
                else await ApplySeedAsync(connection, "ChartEvent.v1", SeedChartEventsV1Sql);
                await ApplySeedAsync(connection, "ChartEvent.v2", SeedChartEventsV2Sql);
                // 手續費折數預設由 2 折改為 3.7 折 (依使用者實際成交資料)：清掉先前存的 2 折設定一次，之後使用者自己改的會保留
                await ApplySeedAsync(connection, "HoldingFeeDiscount.v37", "DELETE FROM HoldingSetting WHERE Key = 'FeeDiscount';");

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
