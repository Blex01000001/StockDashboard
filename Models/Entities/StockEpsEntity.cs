namespace StockDashboard.Models.Entities
{
    /// <summary>
    /// 個股單季 EPS (對應 SQLite StockQuarterEps 表；來源 FinMind TaiwanStockFinancialStatements 的 type = EPS)。
    /// 季別以財報期間的季底月份決定 (3 月 = Q1、6 月 = Q2、9 月 = Q3、12 月 = Q4)，與股利所屬季度 (「111年第3季」) 對得上。
    /// </summary>
    public class StockEpsEntity
    {
        public string StockId { get; set; } = string.Empty;
        public int Year { get; set; }       // 西元年
        public int Quarter { get; set; }    // 1~4
        public double Eps { get; set; }     // 基本每股盈餘 (元，單季)
    }
}
