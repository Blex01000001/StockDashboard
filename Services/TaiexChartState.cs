namespace StockDashboard.Services
{
    /// <summary>
    /// 加權指數頁的畫面狀態 (Scoped，同技術圖表頁)：切換到其他頁面再回來時，附圖設定與圖表都保留。
    /// </summary>
    public class TaiexChartState
    {
        public ChartDisplaySettings Display { get; } = new();
        public StockChartData? Data { get; set; }

        // K 棒週期 (日／月／年) 與歷史範圍 (最近幾年；0 = 全部)：預設日線、3 年 (版面圖的預設選項)
        public ChartPeriod Period { get; set; } = ChartPeriod.Day;
        public int RangeYears { get; set; } = 3;

        // 歷史範圍選項 (版面圖的分段按鈕：1 年／3 年／5 年／全部)
        public static readonly (int Years, string Label)[] RangeOptions = { (1, "1年"), (3, "3年"), (5, "5年"), (0, "全部") };

        // 要顯示的 K 棒數 (0 = 全部)：年數 × 每年的 K 棒數 (日線約 250 根、月線 12 根、年線 1 根)
        public int CandleCount => RangeYears <= 0 ? 0 : RangeYears * Period switch
        {
            ChartPeriod.Month => 12,
            ChartPeriod.Year => 1,
            _ => 250
        };

        // 看盤終端版面：左側繪圖工具欄的目前工具 (cursor = 十字游標、trend = 趨勢線、hline = 水平線、fib = 費波納契回撤、text = 文字)、
        // 磁鐵吸附、鎖定；價格軸在右側；是否顯示左側工具欄／右側抽屜 (「顯示設定」)
        public string DrawTool { get; set; } = "cursor";
        public bool Magnet { get; set; }
        public bool DrawLocked { get; set; }
        public bool AxisRight { get; set; } = true;
        public bool ShowRail { get; set; } = true;
        public bool ShowDock { get; set; } = true;

        // 實用工具 (使用者要求)：區間測距 (框選兩點)、跳空缺口標記 (最小缺口 %，預設見 GapDetector.DefaultMinPct)
        public ChartToolsSettings Tools { get; } = new();

        // 事件標記開關 (預設開) 與事件 (全部股票的事件，載入時查詢)
        public bool ShowEvents { get; set; } = true;
        public List<StockDashboard.Models.Entities.ChartEventEntity> Events { get; set; } = new();

        // 加權指數頁不適用的附圖勾選 (個股的三大法人，以及重複的加權指數附圖)
        public static readonly string[] HiddenSubCharts = { "inst", "foreign", "trust", "dealer", "twii" };

        public TaiexChartState()
        {
            Display.SubCharts.Remove("volume");   // Yahoo 的指數成交量單位不明，預設不畫；需要再自己勾
        }
    }
}
