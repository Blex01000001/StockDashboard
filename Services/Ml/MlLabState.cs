using StockDashboard.Models.Ml;

namespace StockDashboard.Services.Ml
{
    /// <summary>「機器學習」頁的畫面狀態 (Scoped：切換頁面再回來時保留輸入；匯出進行中的進度也放這裡)。股票範圍、日期、型態等訊號設定沿用 PatternScanState。</summary>
    public class MlLabState
    {
        // 匯出設定 (輸入框原文)
        public string DatasetName { get; set; } = "features";
        public SampleMode Mode { get; set; } = SampleMode.AllDays;
        public string Stride { get; set; } = "3";
        public string HoldDays { get; set; } = "10";
        public string FeeDiscountText { get; set; } = "2";

        // 匯出進度與結果
        public bool IsExporting { get; set; }
        public int ProgressDone { get; set; }
        public int ProgressTotal { get; set; }
        public string ProgressText { get; set; } = string.Empty;
        public FeatureExportResult? LastResult { get; set; }
        public string Message { get; set; } = string.Empty;
        public CancellationTokenSource? Cancel { get; set; }
    }
}
