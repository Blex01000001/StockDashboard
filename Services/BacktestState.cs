using StockDashboard.Models.Backtest;

namespace StockDashboard.Services
{
    /// <summary>
    /// 回測頁的畫面狀態 (Scoped：每個瀏覽器分頁一份，切換頁面再回來時保留輸入與結果)。
    /// 訊號設定 (股票範圍、型態、篩選條件) 沿用 PatternScanState，不在這裡重複保存。
    /// </summary>
    public class BacktestState
    {
        // 進出場規則 (輸入框原文)：持有天數、停損 %、停利 % (空白 = 不設)
        public string HoldDays { get; set; } = "10";
        public string StopLossPct { get; set; } = string.Empty;
        public string TakeProfitPct { get; set; } = string.Empty;
        public bool ExitOnOpposite { get; set; }

        // 券商折扣：以「折」輸入 (預設 2 = 兩折，使用者指定；10 = 無折扣)
        public string FeeDiscountText { get; set; } = "2";

        // 交易清單：排序 (date-desc／date-asc／ret-desc／ret-asc) 與分頁
        public string SortKey { get; set; } = "date-desc";
        public int PageIndex { get; set; }

        public string Message { get; set; } = string.Empty;
        public BacktestResult? Result { get; set; }
    }
}
