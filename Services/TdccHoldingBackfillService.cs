using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    public record TdccBackfillResult(string StockId, int WeeksAvailable, int WeeksWritten, int WeeksSkipped, string? Error, bool Cancelled);

    public interface ITdccHoldingBackfillService
    {
        /// <summary>回補單一股票集保查詢頁上能選的每一週；progress 回報 (已處理週數, 總週數)</summary>
        Task<TdccBackfillResult> BackfillAsync(string stockId, IProgress<(int Done, int Total)>? progress, CancellationToken cancellationToken);
    }

    /// <summary>
    /// 單檔股權分散歷史回補：集保查詢頁約提供近一年每週，一次只能查一週，所以逐週請求 (間隔 Tdcc:RequestDelayMs，預設 3000 毫秒)。
    /// 資料庫已有的日期略過 (可中斷後續傳，也不覆蓋 FinMind／開放資料已存的週)；每週寫完立刻存入；
    /// 任何錯誤立即停止、不重試 (已存入的保留)。
    /// </summary>
    public class TdccHoldingBackfillService : ITdccHoldingBackfillService
    {
        private readonly ITdccQueryApiClient _api;
        private readonly IStockHoldingLevelRepository _repository;
        private readonly int _delayMs;

        public TdccHoldingBackfillService(ITdccQueryApiClient api, IStockHoldingLevelRepository repository, IConfiguration configuration)
            : this(api, repository, int.TryParse(configuration["Tdcc:RequestDelayMs"], out int ms) ? ms : 3000) { }

        public TdccHoldingBackfillService(ITdccQueryApiClient api, IStockHoldingLevelRepository repository, int delayMs)
        {
            _api = api; _repository = repository; _delayMs = delayMs;
        }

        public async Task<TdccBackfillResult> BackfillAsync(string stockId, IProgress<(int Done, int Total)>? progress, CancellationToken cancellationToken)
        {
            stockId = stockId?.Trim() ?? "";
            if (stockId.Length == 0 || stockId.Length > 10 || !stockId.All(char.IsAsciiLetterOrDigit))
                return new TdccBackfillResult(stockId, 0, 0, 0, "請輸入正確的股票代號", false);
            int available = 0, written = 0, skipped = 0;
            try
            {
                var dates = await _api.GetAvailableDatesAsync(stockId, cancellationToken);
                available = dates.Count;
                var have = (await _repository.GetByStockIdAsync(stockId)).Select(r => r.Date).ToHashSet(StringComparer.Ordinal);
                bool requested = true;   // 剛查過日期清單，第一週不必再等
                int done = 0;
                foreach (var date in dates)
                {
                    if (have.Contains(date)) { skipped++; progress?.Report((++done, available)); continue; }
                    if (!requested && _delayMs > 0) await Task.Delay(_delayMs, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    var rows = await _api.GetWeekAsync(stockId, date, cancellationToken);
                    requested = false;
                    await _repository.UpsertAsync(rows);
                    written++;
                    progress?.Report((++done, available));
                }
                return new TdccBackfillResult(stockId, available, written, skipped, null, false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return new TdccBackfillResult(stockId, available, written, skipped, null, true); }
            catch (Exception ex) { return new TdccBackfillResult(stockId, available, written, skipped, ex.Message, false); }
        }
    }
}
