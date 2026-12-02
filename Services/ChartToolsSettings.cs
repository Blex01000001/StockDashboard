namespace StockDashboard.Services
{
    /// <summary>
    /// 圖表「實用工具」的設定 (加權指數頁、技術圖表頁各一份，放在各自的畫面狀態裡)：
    /// 區間測距、跳空缺口標記、最小缺口 %。
    /// </summary>
    public class ChartToolsSettings
    {
        public bool RulerOn { get; set; }
        public bool ShowGaps { get; set; }
        public double GapMinPct { get; set; } = GapDetector.DefaultMinPct;
    }
}
