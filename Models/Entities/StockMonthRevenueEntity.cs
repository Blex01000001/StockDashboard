namespace StockDashboard.Models.Entities
{
    /// <summary>
    /// 個股月營收 (對應 SQLite StockMonthRevenue 表；來源 FinMind TaiwanStockMonthRevenue)。
    /// 以「營收所屬年月」(revenue_year／revenue_month) 為鍵；ReportDate 是 FinMind 的 date (公布當月的 1 日)。
    /// </summary>
    public class StockMonthRevenueEntity
    {
        public string StockId { get; set; } = string.Empty;
        public int RevenueYear { get; set; }      // 西元年
        public int RevenueMonth { get; set; }     // 1~12
        public long Revenue { get; set; }         // 當月營收 (元)
        public string ReportDate { get; set; } = string.Empty;   // yyyy-MM-dd
    }
}
