namespace StockDashboard.Models.Entities
{
    /// <summary>
    /// 個股單季損益 (對應 SQLite StockQuarterIncome 表；來源 FinMind TaiwanStockFinancialStatements，
    /// 與 EPS 同一個請求：Revenue 營業收入、GrossProfit 營業毛利、OperatingIncome 營業利益、IncomeAfterTaxes 稅後淨利)。
    /// 季別規則同 StockEpsEntity (季底月份 3/6/9/12 = Q1~Q4)；單位元；該科目沒有資料為 null (金融業等沒有毛利)。
    /// </summary>
    public class StockIncomeEntity
    {
        public string StockId { get; set; } = string.Empty;
        public int Year { get; set; }
        public int Quarter { get; set; }
        public double? Revenue { get; set; }
        public double? GrossProfit { get; set; }
        public double? OperatingIncome { get; set; }
        public double? NetIncome { get; set; }
    }
}
