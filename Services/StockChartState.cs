namespace StockDashboard.Services
{
    /// <summary>
    /// 技術圖表頁的畫面狀態 (Scoped，同型態掃描頁)：切換到其他頁面再回來時，代號、附圖設定與圖表都保留。
    /// </summary>
    public class StockChartState
    {
        public string TargetStockId { get; set; } = "2330";
        public ChartDisplaySettings Display { get; } = NewDisplay();

        // 看盤終端的兩個頁面預設多顯示 MA120 (使用者指定；型態掃描維持 5／10／20／60)
        private static ChartDisplaySettings NewDisplay()
        {
            var d = new ChartDisplaySettings();
            d.VisibleMovingAverages.Add(120);
            return d;
        }
        public StockChartData? Data { get; set; }

        // 用還原股價 (預設原始價)；從型態掃描小卡開啟時依該次掃描決定
        public bool Adjusted { get; set; }

        // 看盤終端版面 (繪圖工具、價格軸、工具欄／抽屜顯示、實用工具)
        public TerminalState Terminal { get; } = new();

        // K 棒週期 (日／月／年；與 Adjusted 組合成「日／月／年／還原日／還原月／還原年」六個按鈕)
        public ChartPeriod Period { get; set; } = ChartPeriod.Day;

        // 事件標記 (ChartEvent)：開關預設開啟；Events 是適用於目前股票的事件 (載入圖表時查詢，畫圖時才對齊到交易日)
        public bool ShowEvents { get; set; } = false;
        public List<StockDashboard.Models.Entities.ChartEventEntity> Events { get; set; } = new();

        // 除權息資訊：K 線上的「息／權」標記 (開關預設開啟) 與歷史表資料 (載入圖表時查詢；Dividends = 股利政策，ExEvents = 除權息事件，算殖利率要用前收盤)
        public bool ShowDividends { get; set; } = true;
        public List<StockDashboard.Models.Entities.StockDividendEntity> Dividends { get; set; } = new();
        public List<StockDashboard.Models.Entities.StockCorporateActionEntity> ExEvents { get; set; } = new();
        public List<StockDashboard.Models.Entities.StockMonthRevenueEntity> MonthRevenues { get; set; } = new();   // 月營收 (個股詳細的月營收 tab)
        public List<StockDashboard.Models.Entities.StockIncomeEntity> Incomes { get; set; } = new();               // 單季損益 (個股詳細的三率 tab)
        public List<StockDashboard.Models.Entities.StockFinancialItemEntity> BalanceItems { get; set; } = new();   // 資產負債表科目 (資產負債表 tab)
        public List<StockDashboard.Models.Entities.StockFinancialItemEntity> CashFlowItems { get; set; } = new();  // 現金流量表科目 (現金流量表 tab，年初累計)
        public List<StockDashboard.Models.Entities.StockEpsEntity> Eps { get; set; } = new();   // 單季 EPS (除權息表的 EPS、現金配發率用)

        // K 線下方「個股詳細」面板：目前的 tab (dividend = 股利政策、eps = 盈餘、revenue = 月營收、margin = 三率、balance = 資產負債表、cashflow = 現金流量表)；
        // K 線上畫哪一組估價線 (高／合理／低價)：null = 不畫、dividend = 股利法、pe = 本益比法、peHist = 歷史本益比區間法、yieldHist = 歷史殖利率區間法 (一次只能畫一組；預設不畫)
        public List<StockDashboard.Models.Entities.StockHoldingLevelEntity> Holdings { get; set; } = new();   // 股權分散表 (股權分散 tab)
        public string DetailTab { get; set; } = "dividend";
        public string? ValuationLines { get; set; }

        // 股利法的平均年數 (5 或 10 年；預設 5)；歷史殖利率區間法的回看年數與平均股利年數也用這個
        public int DividendAvgYears { get; set; } = 5;

        // 歷史本益比區間法的回看年數 (5 或 10 年；預設 5)
        public int PeHistoryYears { get; set; } = 5;

        // 歷史區間法用的原始 (未還原) 日收盤價，由舊到新；載入圖表時查詢 (近 11 年)
        public List<(string Date, double Close)> RawCloses { get; set; } = new();

        // 顯示筆數 (最近 N 根；0 = 全部)，預設一年
        public static readonly (int Value, string Label)[] CountOptions = { (120, "半年"), (250, "一年"), (750, "三年"), (0, "全部") };
        public int CandleCount { get; set; } = 250;

        // 各週期的歷史區間選項 (日線：半年／一年／三年／全部，月線、年線以年數表示) 與切換週期時的預設
        public static (int Value, string Label)[] CountOptionsFor(ChartPeriod period) => period switch
        {
            ChartPeriod.Month => new[] { (36, "三年"), (60, "五年"), (120, "十年"), (0, "全部") },
            ChartPeriod.Year => new[] { (5, "五年"), (10, "十年"), (0, "全部") },
            _ => CountOptions
        };

        public static int DefaultCount(ChartPeriod period) => period switch
        {
            ChartPeriod.Month => 60,
            ChartPeriod.Year => 0,
            _ => 250
        };

        // 從型態掃描小卡跳過來時標示的日期 (圖上畫線並縮放到附近)；手動查詢其他股票時清除
        public string? FocusDate { get; set; }
    }
}
