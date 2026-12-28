namespace StockDashboard.Repositories.Interfaces
{
    /// <summary>
    /// 日線「已抓到哪裡」的記錄，供依產業批次同步與逐日全市場同步續跑用。
    /// 由 StockPriceRepository 實作 (StockDailyPrice 的唯一讀寫入口)。
    /// </summary>
    public interface IPriceCoverageRepository
    {
        // 某檔股票每個月份 ("yyyy-MM") 在資料庫裡的最後一個交易日 (yyyy-MM-dd)；沒資料的月份不會出現
        Task<Dictionary<string, string>> GetMonthLastDatesAsync(string stockId);

        // 是否已經追溯到該股票的上市日 (往前連續多個月沒有資料)
        // 「最近停止更新」的股票：最後一天落後資料庫最新日期至少 minTradingDaysBehind 個交易日 (預設 2：只有最新一天沒成交的不算)、但在最新日期往前 windowDays 天內，最近停的排前面，最多 max 檔
        // (上櫃股票不在證交所全市場日線裡，最後一天會落後；停牌或剛下市的也會出現)
        Task<List<string>> GetStalledStockIdsAsync(int windowDays, int max, int minTradingDaysBehind = 2);

        Task<bool> IsHistoryReachedAsync(string stockId);

        Task SetHistoryReachedAsync(string stockId);

        // ── 逐日全市場日線同步 (MI_INDEX) 的紀錄：哪一天查過、有沒有資料 (含非交易日)，續跑與補缺用 ──
        Task<Dictionary<string, (bool HasData, DateTime CheckedAt)>> GetMarketDailyCheckedAsync();

        Task LogMarketDailyCheckAsync(string tradeDate, bool hasData, DateTime checkedAt);
    }
}
