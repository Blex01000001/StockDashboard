using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    public record FinMindPriceSyncProgress(int Done, int Total, string StockId, string Message);

    public class FinMindPriceSyncResult
    {
        public int StocksDone { get; set; }
        public int StocksUpToDate { get; set; }    // 資料庫已經是最新，沒有發請求的檔數
        public int StocksWithoutData { get; set; } // 請求了但 FinMind 沒有新資料 (含代號不存在)
        public int RowsWritten { get; set; }
        public int Requests { get; set; }
        public bool Cancelled { get; set; }
        public bool Blocked { get; set; }
        public string? Error { get; set; }
    }

    public interface IFinMindPriceSyncService
    {
        Task<FinMindPriceSyncResult> SyncAsync(IReadOnlyList<string> stockIds, IProgress<FinMindPriceSyncProgress>? progress, CancellationToken cancellationToken);

        // 一鍵更新用：自動找「最近停止更新」的股票 (多半是上櫃) 補到今天；找不到就不發請求
        Task<FinMindPriceSyncResult> SyncStalledAsync(IProgress<FinMindPriceSyncProgress>? progress, CancellationToken cancellationToken);
    }

    /// <summary>
    /// FinMind 日線補資料 (主要給證交所查不到的上櫃股票)：每檔 1 個請求，
    /// 只補資料庫「最後一天之後」的日期，不覆蓋既有 (證交所) 資料；資料庫沒有該檔時從 1994-10-01 抓起。
    /// 請求間隔 FinMind:RequestDelayMs；被封鎖或達上限立即停止，已完成的檔都已寫入。
    /// </summary>
    public class FinMindPriceSyncService : IFinMindPriceSyncService
    {
        private readonly IFinMindPriceApiClient _api;
        // 一鍵更新：落後在最新日期往前幾天內的才補、一次最多幾檔 (避免已下市很久的股票每天白跑)
        public const int StalledWindowDays = 60;
        public const int StalledMaxStocks = 30;

        private readonly IStockPriceRepository _prices;
        private readonly IPriceCoverageRepository _coverage;
        private readonly int _delayMs;
        private readonly Func<DateTime> _today;
        private readonly IFinMindSyncLogRepository? _log;
        // 「最近停止更新」每檔當天查過一次就不再查 (停牌／FinMind 尚無當日資料的股票，否則每次開網站都重抓)
        public const string LogDataset = "TaiwanStockPrice";

        public FinMindPriceSyncService(IFinMindPriceApiClient api, IStockPriceRepository prices, IPriceCoverageRepository coverage, IConfiguration configuration, IFinMindSyncLogRepository log)
            : this(api, prices, coverage, int.TryParse(configuration["FinMind:RequestDelayMs"], out int ms) ? ms : 2000, () => DateTime.Today, log) { }

        // 測試用：可指定請求間隔與「今天」
        public FinMindPriceSyncService(IFinMindPriceApiClient api, IStockPriceRepository prices, IPriceCoverageRepository coverage, int delayMs, Func<DateTime> today, IFinMindSyncLogRepository? log = null)
        {
            _log = log;
            _api = api;
            _prices = prices;
            _coverage = coverage;
            _delayMs = delayMs;
            _today = today;
        }

        public async Task<FinMindPriceSyncResult> SyncStalledAsync(IProgress<FinMindPriceSyncProgress>? progress, CancellationToken cancellationToken)
        {
            var ids = await _coverage.GetStalledStockIdsAsync(StalledWindowDays, StalledMaxStocks);
            if (_log != null && ids.Count > 0)
            {
                string todayText = _today().ToString("yyyy-MM-dd");
                var checkedLog = await _log.GetSyncedAsync(LogDataset);
                ids = ids.Where(id => !(checkedLog.TryGetValue(id, out var d) && string.CompareOrdinal(d, todayText) >= 0)).ToList();
            }
            return ids.Count == 0 ? new FinMindPriceSyncResult() : await SyncAsync(ids, progress, cancellationToken);
        }

        /// <summary>這次要從哪一天開始抓：資料庫最後一天的隔天；沒有資料則為 FinMind 最早日期</summary>
        public static DateTime StartDate(string? lastDate) =>
            DateTime.TryParse(lastDate, out var last) ? last.Date.AddDays(1) : FinMindPriceApiClient.EarliestDate;

        public async Task<FinMindPriceSyncResult> SyncAsync(IReadOnlyList<string> stockIds, IProgress<FinMindPriceSyncProgress>? progress, CancellationToken cancellationToken)
        {
            var result = new FinMindPriceSyncResult();
            var today = _today().Date;

            for (int i = 0; i < stockIds.Count; i++)
            {
                if (cancellationToken.IsCancellationRequested) { result.Cancelled = true; return result; }
                string stockId = stockIds[i];

                try
                {
                    var months = await _coverage.GetMonthLastDatesAsync(stockId);
                    string? last = months.Count == 0 ? null : months.Values.Max(StringComparer.Ordinal);
                    var from = StartDate(last);
                    if (from > today) { result.StocksUpToDate++; result.StocksDone++; continue; }

                    progress?.Report(new FinMindPriceSyncProgress(i, stockIds.Count, stockId, $"下載 {stockId} 日線（{from:yyyy-MM-dd} 起）"));
                    if (result.Requests > 0 && _delayMs > 0) await Task.Delay(FinMindToken.DelayMs(_delayMs), cancellationToken);

                    result.Requests++;
                    var rows = await _api.GetDailyPricesAsync(stockId, from, today, cancellationToken);
                    if (rows.Count == 0) result.StocksWithoutData++;
                    else result.RowsWritten += await _prices.UpsertPricesAsync(rows);
                    if (_log != null) await _log.LogAsync(stockId, LogDataset, today.ToString("yyyy-MM-dd"), DateTime.Now);
                    result.StocksDone++;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    result.Cancelled = true;
                    return result;
                }
                catch (FinMindBlockedException ex)
                {
                    result.Blocked = true;
                    result.Error = ex.Message;
                    return result;
                }
                catch (Exception ex)
                {
                    result.Error = $"{stockId}：{ex.Message}";
                    return result;
                }
            }
            return result;
        }
    }
}
