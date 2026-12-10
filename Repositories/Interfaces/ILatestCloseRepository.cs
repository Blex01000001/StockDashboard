namespace StockDashboard.Repositories.Interfaces
{
    /// <summary>每檔股票最近一個交易日的原始 (未還原) 收盤價。由 StockPriceRepository 實作。</summary>
    public interface ILatestCloseRepository
    {
        /// <summary>代號 → (日期, 收盤價)；沒有收盤價資料的股票不在結果中</summary>
        Task<Dictionary<string, (string Date, double Close)>> GetLatestClosesAsync(IEnumerable<string> stockIds);
    }
}
