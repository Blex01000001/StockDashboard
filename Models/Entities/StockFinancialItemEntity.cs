namespace StockDashboard.Models.Entities
{
    /// <summary>
    /// 財報的一個科目 (對應 StockBalanceSheet／StockCashFlow 表；來源 FinMind TaiwanStockBalanceSheet／TaiwanStockCashFlowsStatement)。
    /// Date 是財報期間的季底 (03-31、06-30、09-30、12-31)；Type 是 FinMind 的英文科目代號 (如 TotalAssets)，OriginName 是中文原名。
    /// 資產負債表是該季底的存量；現金流量表在 FinMind 是年初累計到該季 (Q2 = 上半年合計)，要單季請自行相減。
    /// </summary>
    public class StockFinancialItemEntity
    {
        public string StockId { get; set; } = string.Empty;
        public string Date { get; set; } = string.Empty;       // yyyy-MM-dd
        public string Type { get; set; } = string.Empty;
        public double Value { get; set; }                      // 元 (比率類科目為 %)
        public string OriginName { get; set; } = string.Empty;
    }
}
