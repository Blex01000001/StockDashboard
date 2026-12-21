using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    public record MarginBackfillResult(int DaysTotal, int DaysWritten, int DaysSkipped, int Holidays, int OtcMissing, int RowsWritten, int Requests, string? OldestDate, string? Error, bool Cancelled);

    public interface IMarginMarketBackfillService
    {
        /// <summary>回補最近 years 年的全市場融資融券 (由新到舊)；progress 回報 (已處理平日數, 總平日數)</summary>
        Task<MarginBackfillResult> BackfillAsync(int years, IProgress<(int Done, int Total)>? progress, CancellationToken cancellationToken);
    }

    /// <summary>
    /// 全市場融資融券歷史回補：證交所與櫃買中心都能指定日期 (2011 年以前未驗證)，逐個平日請求，每個交易日 2 個請求 (假日只問證交所 1 個)。
    /// - 由新到舊；筆數已達 <see cref="CompleteRows"/> 的日期視為抓齊略過 (可中斷後續傳)，不足的 (FinMind 零星資料) 會重抓覆蓋
    /// - 證交所有資料但櫃買沒有的日子略過不寫 (計入 OtcMissing)，不影響其他日子
    /// - 請求間隔 Twse:RequestDelayMs (預設 2500 毫秒)；任何錯誤立即停止、不重試，已寫入的保留
    /// </summary>
    public class MarginMarketBackfillService : IMarginMarketBackfillService
    {
        public const int CompleteRows = 500;

        private readonly IMarginMarketApiClient _client;
        private readonly IStockMarginRepository _repository;
        private readonly int _delayMs;
        private readonly Func<DateTime> _now;

        public MarginMarketBackfillService(IMarginMarketApiClient client, IStockMarginRepository repository, IConfiguration configuration)
            : this(client, repository, int.TryParse(configuration["Twse:RequestDelayMs"], out int ms) ? ms : 2500, () => DateTime.Now) { }

        // 測試用
        public MarginMarketBackfillService(IMarginMarketApiClient client, IStockMarginRepository repository, int delayMs, Func<DateTime> now)
        {
            _client = client; _repository = repository; _delayMs = delayMs; _now = now;
        }

        public async Task<MarginBackfillResult> BackfillAsync(int years, IProgress<(int Done, int Total)>? progress, CancellationToken cancellationToken)
        {
            var today = _now().Date;
            var days = InstitutionalSyncService.Weekdays(today.AddYears(-Math.Max(1, years)), today);   // 由新到舊
            int written = 0, skipped = 0, holidays = 0, otcMissing = 0, rows = 0, requests = 0, done = 0;
            string? oldest = null, error = null;
            bool cancelled = false;
            try
            {
                var complete = await _repository.GetCompleteDatesAsync(CompleteRows);
                foreach (var day in days)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string date = day.ToString("yyyy-MM-dd");
                    if (complete.Contains(date)) { skipped++; progress?.Report((++done, days.Count)); continue; }

                    if (requests > 0 && _delayMs > 0) await Task.Delay(_delayMs, cancellationToken);
                    requests++;
                    var twse = await _client.GetTwseAsync(day, cancellationToken);
                    if (twse.Count == 0) { holidays++; progress?.Report((++done, days.Count)); continue; }

                    if (_delayMs > 0) await Task.Delay(_delayMs, cancellationToken);
                    requests++;
                    var tpex = await _client.GetTpexAsync(day, cancellationToken);
                    if (tpex.Count == 0) { otcMissing++; progress?.Report((++done, days.Count)); continue; }

                    rows += await _repository.UpsertAsync(twse.Concat(tpex));
                    written++;
                    oldest = date;
                    progress?.Report((++done, days.Count));
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { cancelled = true; }
            catch (Exception ex) { error = ex.Message; }
            return new MarginBackfillResult(days.Count, written, skipped, holidays, otcMissing, rows, requests, oldest, error, cancelled);
        }
    }
}
