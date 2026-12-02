namespace StockDashboard.Services
{
    /// <summary>
    /// 加權指數頁的畫面狀態 (Scoped，同技術圖表頁)：切換到其他頁面再回來時，附圖設定與圖表都保留。
    /// </summary>
    public class TaiexChartState
    {
        public ChartDisplaySettings Display { get; } = new();
        public StockChartData? Data { get; set; }

        // K 棒週期 (日／月／年) 與顯示筆數 (最近 N 根；0 = 全部)：預設日線、一年
        public ChartPeriod Period { get; set; } = ChartPeriod.Day;
        public int CandleCount { get; set; } = 250;

        // 各週期的顯示筆數選項 (日線同技術圖表頁；月線、年線以年數表示) 與切換週期時的預設
        public static (int Value, string Label)[] CountOptions(ChartPeriod period) => period switch
        {
            ChartPeriod.Month => new[] { (36, "三年"), (60, "五年"), (120, "十年"), (0, "全部") },
            ChartPeriod.Year => new[] { (5, "五年"), (10, "十年"), (0, "全部") },
            _ => StockChartState.CountOptions
        };

        public static int DefaultCount(ChartPeriod period) => period switch
        {
            ChartPeriod.Month => 60,
            ChartPeriod.Year => 0,
            _ => 250
        };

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
