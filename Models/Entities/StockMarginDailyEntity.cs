namespace StockDashboard.Models.Entities
{
    /// <summary>
    /// 個股每日融資融券 (對應 StockMarginDaily 表；來源 FinMind TaiwanStockMarginPurchaseShortSale)。單位：張 (千股)。
    /// 融資 = Margin (買進、賣出、現金償還、餘額)；融券 = Short (賣出、買進＝回補、現券償還、餘額)；OffsetLoanAndShort = 資券互抵。
    /// </summary>
    public class StockMarginDailyEntity
    {
        public string StockId { get; set; } = string.Empty;
        public string TradeDate { get; set; } = string.Empty;   // yyyy-MM-dd

        public long? MarginBuy { get; set; }                // 融資買進
        public long? MarginSell { get; set; }               // 融資賣出
        public long? MarginCashRepay { get; set; }          // 融資現金償還
        public long? MarginPrevBalance { get; set; }        // 融資前日餘額
        public long? MarginBalance { get; set; }            // 融資今日餘額
        public long? MarginLimit { get; set; }              // 融資限額

        public long? ShortSell { get; set; }                // 融券賣出
        public long? ShortBuy { get; set; }                 // 融券買進 (回補)
        public long? ShortCashRepay { get; set; }           // 融券現券償還
        public long? ShortPrevBalance { get; set; }         // 融券前日餘額
        public long? ShortBalance { get; set; }             // 融券今日餘額
        public long? ShortLimit { get; set; }               // 融券限額

        public long? OffsetLoanAndShort { get; set; }       // 資券互抵
    }
}
