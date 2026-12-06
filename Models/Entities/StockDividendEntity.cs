namespace StockDashboard.Models.Entities
{
    /// <summary>
    /// 個股股利 (對應 SQLite StockDividendPolicy 表；來源 FinMind TaiwanStockDividend 股利政策表)。
    /// 一列 = 一次股利決議，例如「111年第3季」；季別 (Period) 是股利所屬期間，不是除息日所在的季。
    /// </summary>
    public class StockDividendEntity
    {
        public string StockId { get; set; } = string.Empty;

        /// <summary>股利所屬期間，來源原文，例如「111年第3季」(民國年)；年配的公司可能沒有「第N季」</summary>
        public string Period { get; set; } = string.Empty;

        /// <summary>現金股利 (元／股)：盈餘配息＋公積配息</summary>
        public double CashDividend { get; set; }

        /// <summary>股票股利 (元／股，面額 10 元；0.5 元 = 每股配 0.05 股)：盈餘配股＋公積配股</summary>
        public double StockDividend { get; set; }

        /// <summary>除息交易日 (yyyy-MM-dd)；沒有或尚未公告為空字串</summary>
        public string CashExDate { get; set; } = string.Empty;

        /// <summary>除權交易日 (yyyy-MM-dd)；沒有或尚未公告為空字串</summary>
        public string StockExDate { get; set; } = string.Empty;
    }
}
