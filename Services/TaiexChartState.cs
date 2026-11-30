namespace StockDashboard.Services
{
    /// <summary>
    /// 加權指數頁的畫面狀態 (Scoped，同技術圖表頁)：切換到其他頁面再回來時，附圖設定與圖表都保留。
    /// </summary>
    public class TaiexChartState
    {
        public ChartDisplaySettings Display { get; } = new();
        public StockChartData? Data { get; set; }

        // 顯示筆數 (最近 N 根；0 = 全部)，同技術圖表頁，預設一年
        public int CandleCount { get; set; } = 250;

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
