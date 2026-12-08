using StockDashboard.Models.Backtest;

namespace StockDashboard.Services
{
    /// <summary>
    /// 回測頁的畫面狀態 (Scoped：每個瀏覽器分頁一份，切換頁面再回來時保留輸入與結果)。
    /// 訊號設定 (股票範圍、型態、篩選條件) 沿用 PatternScanState，不在這裡重複保存。
    /// </summary>
    public class BacktestState
    {
        // 策略：pattern = 型態訊號 (原本)、dividend = 股利套利 (每年 1~3 月依平均現金股利的倍數買賣，預估除息前賣出)
        public string Strategy { get; set; } = "pattern";
        public string DivBuyMultiple { get; set; } = "22";
        public string DivSellMultiple { get; set; } = "30";
        public string DivEarlyDays { get; set; } = "5";

        // 進出場規則 (輸入框原文)
        // 出場條件：各自勾選啟用，符合任一個就出場 (數值預設給一組範例，沒勾選時不生效)
        public bool HoldEnabled { get; set; } = true;
        public string HoldDays { get; set; } = "10";
        public bool StopLossEnabled { get; set; }
        public string StopLossPct { get; set; } = "8";
        public bool TakeProfitEnabled { get; set; }
        public string TakeProfitPct { get; set; } = "15";
        public bool TrailingEnabled { get; set; }
        public string TrailingStopPct { get; set; } = "10";
        public bool ExitOnOpposite { get; set; }

        // 資金模擬 (預設關閉)：本金、每筆投入佔總資產 %、最多同時持有檔數、交易單位 (odd = 零股、lot = 整張)
        public bool CapitalEnabled { get; set; }
        public string InitialCapital { get; set; } = "1000000";
        public string PositionPct { get; set; } = "10";
        public string MaxPositions { get; set; } = "10";
        public string LotMode { get; set; } = "odd";

        // 訊號來源：手寫型態 / 模型單獨 / 型態＋模型 (模型在「機器學習」頁訓練、匯出)
        public SignalSource Source { get; set; } = SignalSource.Pattern;
        public string ModelId { get; set; } = string.Empty;
        public string ThresholdText { get; set; } = string.Empty;   // 空白 = 用模型建議的門檻
        public string CooldownDays { get; set; } = "10";             // 模型單獨：同一檔股票訊號後略過幾個交易日
        public bool Compare { get; set; } = true;                    // 用模型時，並排比較手寫型態

        // 樣本切分日 (yyyy-MM-dd；空白 = 不切分)：進場日早於它是樣本內，之後是樣本外
        public string SplitDate { get; set; } = string.Empty;

        // 券商折扣：以「折」輸入 (預設 2 = 兩折，使用者指定；10 = 無折扣)
        public string FeeDiscountText { get; set; } = "2";

        // 交易清單：排序 (date-desc／date-asc／ret-desc／ret-asc) 與分頁
        public string SortKey { get; set; } = "date-desc";
        public int PageIndex { get; set; }

        public string Message { get; set; } = string.Empty;
        public BacktestResult? Result { get; set; }
        public BacktestResult? Baseline { get; set; }   // 並排比較用：同樣規則下的手寫型態結果
    }
}
