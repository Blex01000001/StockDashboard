namespace StockDashboard.Models.Entities
{
    /// <summary>
    /// 個股股權分散表 (對應 StockHoldingLevel 表；來源 FinMind TaiwanStockHoldingSharesPer，每週公布一次)。
    /// 一列 = 某週某持股分級 (如 "1-999"、"400,001-600,000"、"more than 1,000,001"、"total")。
    /// </summary>
    public class StockHoldingLevelEntity
    {
        public string StockId { get; set; } = string.Empty;
        public string Date { get; set; } = string.Empty;        // yyyy-MM-dd，資料日期 (每週最後一個營業日)
        public string Level { get; set; } = string.Empty;       // 持股分級原文 (HoldingSharesLevel)
        public long? People { get; set; }                       // 人數
        public long? Units { get; set; }                        // 股數
        public double? Percent { get; set; }                    // 占集保庫存數比例 (%)
    }
}
