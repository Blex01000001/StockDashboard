namespace StockDashboard.Models.Entities
{
    /// <summary>
    /// 圖表上的事件標記 (對應 SQLite ChartEvent 表格)，例如「對等關稅」。
    /// StockId 為空 = 全部股票都顯示；有值 = 只在該股票的圖上顯示。
    /// </summary>
    public class ChartEventEntity
    {
        public long Id { get; set; }
        public string EventDate { get; set; } = string.Empty;   // yyyy-MM-dd (可以不是交易日，畫圖時對齊到下一個交易日)
        public string Title { get; set; } = string.Empty;       // 圖上顯示的簡短標題
        public string? Note { get; set; }                        // 完整說明 (滑過圖表時顯示)
        public string? StockId { get; set; }                     // 空 = 全部股票
    }

    /// <summary>已對齊到圖表交易日的事件標記 (傳給 JS 繪圖)</summary>
    public class ChartEventMarker
    {
        public string Date { get; set; } = string.Empty;        // 對齊後的交易日 (圖上畫線的位置)
        public string EventDate { get; set; } = string.Empty;   // 事件原本的日期
        public string Title { get; set; } = string.Empty;
        public string? Note { get; set; }

        // 該交易日加權指數的漲跌幅 (%，小數 1 位；收盤對前一個加權指數交易日)；沒有加權指數資料或沒有前一日為 null
        public double? TwiiChangePct { get; set; }

        // 事件日當天費半的漲跌幅 (%，小數 1 位)：事件日 (不是美股交易日時取其後第一個美股交易日) 的收盤對前一個美股交易日；
        // SoxDate = 取用的美股交易日。沒有費半資料 (尚未同步或早於 2020 年) 或沒有前一日為 null
        public double? SoxChangePct { get; set; }
        public string? SoxDate { get; set; }
    }
}
