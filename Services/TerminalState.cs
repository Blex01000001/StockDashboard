namespace StockDashboard.Services
{
    /// <summary>
    /// 看盤終端版面 (加權指數頁、技術圖表頁共用) 的畫面狀態：左側繪圖工具欄的目前工具、磁鐵、鎖定，價格軸左右，是否顯示左側工具欄／右側抽屜，
    /// 以及實用工具 (區間測距、跳空缺口)。各頁各一份，放在各自的畫面狀態裡。
    /// </summary>
    public class TerminalState
    {
        // cursor = 十字游標、trend = 趨勢線、hline = 水平線、fib = 費波納契回撤、text = 文字
        public string DrawTool { get; set; } = "cursor";
        public bool Magnet { get; set; }
        public bool DrawLocked { get; set; }
        public bool AxisRight { get; set; } = true;
        public bool ShowRail { get; set; } = true;
        public bool ShowDock { get; set; } = false;
        public ChartToolsSettings Tools { get; } = new();
    }
}
