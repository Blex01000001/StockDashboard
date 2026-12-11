namespace StockDashboard.Services
{
    /// <summary>潛力掃描頁的畫面狀態 (Scoped：切換頁面再回來時保留輸入與結果)</summary>
    public class ValueScanState
    {
        public string Scope { get; set; } = "all";            // all = 全部、custom = 自訂代號、其他 = 產業代碼
        public string CustomIds { get; set; } = string.Empty;
        public string BuyMultiple { get; set; } = "22";
        public string SellMultiple { get; set; } = "30";
        public string Years { get; set; } = "5";              // N 年平均
        public bool OnlyEpsHolds { get; set; }        // 近四季 EPS ≥ N 年平均 EPS (預設不勾)
        public bool OnlyCheap { get; set; }          // 收盤 ≤ 買進價 (22 倍)
        public string SortKey { get; set; } = "return";       // 欄位鍵
        public bool SortDesc { get; set; } = true;
        public int PageIndex { get; set; }
        public string Message { get; set; } = string.Empty;
        public ValueScanResult? Result { get; set; }
    }
}
