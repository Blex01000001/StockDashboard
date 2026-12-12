namespace StockDashboard.Models.Entities
{
    /// <summary>
    /// 個股每日本益比、殖利率、股價淨值比 (對應 StockValuationDaily 表；來源 FinMind TaiwanStockPER)。
    /// 虧損公司的本益比 FinMind 回 0，原樣存入 (不轉成 null)。
    /// </summary>
    public class StockValuationDailyEntity
    {
        public string StockId { get; set; } = string.Empty;
        public string TradeDate { get; set; } = string.Empty;   // yyyy-MM-dd
        public double? Per { get; set; }                         // 本益比 (倍)
        public double? Pbr { get; set; }                         // 股價淨值比 (倍)
        public double? DividendYield { get; set; }               // 殖利率 (%)
    }
}
