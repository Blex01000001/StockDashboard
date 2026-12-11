using StockDashboard.Models.Backtest;

namespace StockDashboard.Services
{
    /// <summary>潛力回測頁的畫面狀態 (Scoped：切換頁面再回來時保留輸入與結果)</summary>
    public class ValueBacktestState
    {
        public string Scope { get; set; } = "all";            // all = 全部、custom = 自訂代號、其他 = 產業代碼
        public string CustomIds { get; set; } = string.Empty;
        public string BuyMultiple { get; set; } = "22";
        public string SellMultiple { get; set; } = "30";
        public string Years { get; set; } = "5";              // N 年平均
        public string EarlyDays { get; set; } = "5";          // 預估除息前 N 日賣出
        public string ReturnMode { get; set; } = "avg";       // avg = N 年平均現金股利報酬、est = 近四季估算報酬
        public string PeMin { get; set; } = string.Empty;     // 空白 = 不限
        public string PeMax { get; set; } = string.Empty;
        public string MinReturn { get; set; } = string.Empty; // N% ≤ 報酬 ≤ M% (空白 = 不限)
        public string MaxReturn { get; set; } = string.Empty;
        public string DateFrom { get; set; } = string.Empty;  // Q4 進場日的範圍 (空白 = 不限)
        public string DateTo { get; set; } = string.Empty;

        // 資金模擬 (預設啟用，使用者指定)
        public bool CapitalEnabled { get; set; } = true;
        public string InitialCapital { get; set; } = "1000000";
        public string Sizing { get; set; } = "pct";           // pct = 固定資產 %、amount = 固定金額、shares = 固定股數
        public string PositionAmount { get; set; } = "100000";
        public string PositionShares { get; set; } = "1000";
        public string PositionPct { get; set; } = "10";
        public string MaxPositions { get; set; } = "10";
        public string LotMode { get; set; } = "odd";

        public string SplitDate { get; set; } = string.Empty;
        public string FeeDiscountText { get; set; } = "2";

        public string SortKey { get; set; } = "date-desc";
        public int PageIndex { get; set; }

        public string Message { get; set; } = string.Empty;
        public BacktestResult? Result { get; set; }
    }
}
