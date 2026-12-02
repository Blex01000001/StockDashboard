using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    /// <summary>同步進度 (資料更新頁顯示用)</summary>
    public record MarketDailySyncProgress(int Done, int Total, string Date, string Message, int Requests, int RowsWritten);

    public class MarketDailySyncResult
    {
        public int DaysWithData { get; set; }      // 這次新抓到資料的交易日數
        public int RowsWritten { get; set; }       // 寫入的日線筆數
        public int Requests { get; set; }          // 向證交所發出的請求數
        public int SkippedDays { get; set; }       // 因為已查過而略過的平日數
        public int DaysTotal { get; set; }         // 這次範圍內的平日數
        public bool Cancelled { get; set; }
        public string? Error { get; set; }         // 中途失敗的原因 (例如被證交所暫時封鎖)
    }

    public interface IMarketDailySyncService
    {
        // from ~ to (含) 的平日，由新到舊逐日同步
        Task<MarketDailySyncResult> SyncAsync(DateTime from, DateTime to, IProgress<MarketDailySyncProgress>? progress, CancellationToken cancellationToken);

        // 回補：2004-02-11 到今天 (已查過的日子略過，可續跑)
        Task<MarketDailySyncResult> BackfillAsync(IProgress<MarketDailySyncProgress>? progress, CancellationToken cancellationToken);

        // 更新到今天：從「最後一個有資料的日期」補到今天 (還沒有任何資料時只補最近 30 天)
        Task<MarketDailySyncResult> SyncRecentAsync(IProgress<MarketDailySyncProgress>? progress, CancellationToken cancellationToken);
    }

    /// <summary>
    /// 逐日全市場日線同步：證交所 MI_INDEX 一個請求 = 某一天所有上市證券，所以 2004 年起約 5,600 個交易日、約 5 小時 (間隔 3 秒)，
    /// 比逐檔逐月 (約 20 萬個請求) 快幾十倍，也包含已下市的股票。
    /// - 由新到舊，週末直接略過；每完成一天就寫入 (中途停止也不會白抓)，同一天同代號覆蓋
    /// - 每個日期記錄在 DailyMarketSyncLog：查過有資料 → 不再查；查過沒資料 (假日) 若是在那天之後才查的也不再查，
    ///   當天查的 (可能尚未公布) 下次還會查 (規則同三大法人 InstitutionalSyncService.NeedsCheck)
    /// - 收盤行情約下午 3 點後才公布：今天 15:00 前不查今天
    /// - 遇到任何錯誤 (HTTP 錯誤、非 JSON、格式改版) 立即停止，不重試、不當成沒資料；請求間隔 Twse:BatchRequestDelayMs (預設 3000 毫秒)
    /// </summary>
    public class MarketDailySyncService : IMarketDailySyncService
    {
        public static readonly DateTime FirstDate = new(2004, 2, 11);   // 證交所收盤行情最早的日期 (使用者指定 2004 年起)
        public const int PublishHour = 15;                               // 今天這個鐘點之後才查
        public const int RecentFallbackDays = 30;                        // 還沒有任何資料時「更新到今天」往前補幾天

        private readonly ITwseApiClient _twse;
        private readonly IStockPriceRepository _prices;
        private readonly IPriceCoverageRepository _coverage;
        private readonly int _delayMs;
        private readonly Func<DateTime> _now;

        public MarketDailySyncService(ITwseApiClient twse, IStockPriceRepository prices, IPriceCoverageRepository coverage, IConfiguration configuration)
            : this(twse, prices, coverage, int.TryParse(configuration["Twse:BatchRequestDelayMs"], out int ms) ? ms : 3000, () => DateTime.Now) { }

        // 測試用：可指定請求間隔與「現在時間」
        public MarketDailySyncService(ITwseApiClient twse, IStockPriceRepository prices, IPriceCoverageRepository coverage, int delayMs, Func<DateTime> now)
        {
            _twse = twse;
            _prices = prices;
            _coverage = coverage;
            _delayMs = delayMs;
            _now = now;
        }

        /// <summary>要查到哪一天：今天已過 15:00 查到今天，否則查到昨天</summary>
        public static DateTime LastQueryableDay(DateTime now) => now.TimeOfDay >= TimeSpan.FromHours(PublishHour) ? now.Date : now.Date.AddDays(-1);

        public Task<MarketDailySyncResult> BackfillAsync(IProgress<MarketDailySyncProgress>? progress, CancellationToken cancellationToken) =>
            SyncAsync(FirstDate, _now().Date, progress, cancellationToken);

        public async Task<MarketDailySyncResult> SyncRecentAsync(IProgress<MarketDailySyncProgress>? progress, CancellationToken cancellationToken)
        {
            var checkedDates = await _coverage.GetMarketDailyCheckedAsync();
            string? last = checkedDates.Where(kv => kv.Value.HasData).Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal).LastOrDefault();
            var from = last != null && DateTime.TryParse(last, out var lastDay) ? lastDay : _now().Date.AddDays(-RecentFallbackDays);
            return await SyncAsync(from, _now().Date, progress, cancellationToken);
        }

        public async Task<MarketDailySyncResult> SyncAsync(DateTime from, DateTime to, IProgress<MarketDailySyncProgress>? progress, CancellationToken cancellationToken)
        {
            var result = new MarketDailySyncResult();
            var now = _now();
            var lastDay = LastQueryableDay(now);
            if (to.Date > lastDay) to = lastDay;
            if (from.Date < FirstDate) from = FirstDate;

            var days = InstitutionalSyncService.Weekdays(from, to);
            result.DaysTotal = days.Count;
            var checkedDates = await _coverage.GetMarketDailyCheckedAsync();

            void Report(int done, string date, string message) =>
                progress?.Report(new MarketDailySyncProgress(done, days.Count, date, message, result.Requests, result.RowsWritten));

            for (int i = 0; i < days.Count; i++)
            {
                var day = days[i];
                string date = day.ToString("yyyy-MM-dd");

                if (cancellationToken.IsCancellationRequested) { result.Cancelled = true; return result; }
                if (!InstitutionalSyncService.NeedsCheck(day, checkedDates))
                {
                    result.SkippedDays++;
                    continue;
                }

                Report(i, date, $"下載 {date} 全部上市股票的收盤行情");

                // 每次請求前等待 (第一次除外)，避免被證交所封鎖
                if (result.Requests > 0 && _delayMs > 0)
                {
                    try { await Task.Delay(_delayMs, cancellationToken); }
                    catch (OperationCanceledException) { result.Cancelled = true; return result; }
                }

                try
                {
                    result.Requests++;
                    var rows = await _twse.GetMarketDailyAsync(day, cancellationToken);
                    if (rows.Count > 0)
                    {
                        result.RowsWritten += await _prices.UpsertPricesAsync(rows);
                        result.DaysWithData++;
                    }
                    await _coverage.LogMarketDailyCheckAsync(date, rows.Count > 0, _now());
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    result.Cancelled = true;
                    return result;
                }
                catch (Exception ex)
                {
                    // 多半是被封鎖或網路問題 (也可能是格式改版)：立即停止，已完成的日期都已寫入
                    result.Error = $"{date}：{ex.Message}";
                    return result;
                }

                Report(i + 1, date, $"完成 {date}");
            }
            return result;
        }
    }
}
