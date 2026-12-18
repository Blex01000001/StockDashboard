namespace StockDashboard.Models.Entities
{
    /// <summary>
    /// 持股損益的一筆交易 (對應 SQLite HoldingTrade 表)。
    /// Side：B = 買進、S = 賣出 (加上 Margin = 融資買進／融資賣出)、O = 期初庫存 (查不到舊交易時，用起始日的股數與每股成本代替；Price = 每股成本、不收手續費)。
    /// </summary>
    public class HoldingTradeEntity
    {
        public long Id { get; set; }
        public string StockId { get; set; } = string.Empty;

        /// <summary>yyyy-MM-dd</summary>
        public string TradeDate { get; set; } = string.Empty;

        /// <summary>同一天多筆交易的順序 (小的先)；順序會影響賣出時的平均成本</summary>
        public int Seq { get; set; }

        public string Side { get; set; } = "B";
        public long Shares { get; set; }
        public double Price { get; set; }
        public double Fee { get; set; }
        public double Tax { get; set; }
        public string? Note { get; set; }

        /// <summary>true = 手續費是手動填的實際金額；false = 依手續費折數自動計算 (顯示時由 Service 換算，Fee 欄不採用)</summary>
        public bool FeeManual { get; set; }

        /// <summary>true = 融資交易 (Side 仍是 B／S：融資買進、融資賣出)；融資買進的 <see cref="Loan"/> 是借款，融資賣出會依比例還款</summary>
        public bool Margin { get; set; }

        /// <summary>融資買進的借款金額 (元)；其他交易為 0</summary>
        public double Loan { get; set; }
    }

    /// <summary>手動修正的現金股利總額 (例如被扣二代健保)；沒有修正就用 持股 × 每股股利 自動計算</summary>
    public class HoldingDividendOverrideEntity
    {
        public string StockId { get; set; } = string.Empty;
        public string ExDate { get; set; } = string.Empty;
        public double CashAmount { get; set; }
    }
}
