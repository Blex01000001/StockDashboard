using StockDashboard.Models.Entities;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    public record AnnouncementSyncResult(int Fetched, int Filtered, int Inserted, string? Error, bool Cancelled);

    public interface IAnnouncementSyncService
    {
        Task<AnnouncementSyncResult> SyncTodayAsync(CancellationToken cancellationToken);
    }

    /// <summary>
    /// 每日重大訊息同步：抓證交所 OpenAPI 當日全部上市公司重大訊息，濾掉除權息公告後寫入 StockAnnouncement (重複的略過，冪等)。
    /// 每天跑一次就會累積歷史；錯誤立即停止、不重試。
    /// </summary>
    public class AnnouncementSyncService : IAnnouncementSyncService
    {
        private readonly ITwseAnnouncementApiClient _api;
        private readonly IStockAnnouncementRepository _repository;

        public AnnouncementSyncService(ITwseAnnouncementApiClient api, IStockAnnouncementRepository repository) { _api = api; _repository = repository; }

        public async Task<AnnouncementSyncResult> SyncTodayAsync(CancellationToken cancellationToken)
        {
            try
            {
                var rows = await _api.GetTodayAsync(cancellationToken);
                var keep = rows.Where(r => !AnnouncementFilter.IsExRightsDividend(r.Subject)).ToList();
                cancellationToken.ThrowIfCancellationRequested();
                int inserted = await _repository.InsertNewAsync(keep);
                return new AnnouncementSyncResult(rows.Count, rows.Count - keep.Count, inserted, null, false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return new AnnouncementSyncResult(0, 0, 0, null, true); }
            catch (Exception ex) { return new AnnouncementSyncResult(0, 0, 0, ex.Message, false); }
        }
    }

    public record AnnouncementBackfillResult(string StockId, int YearsTotal, int YearsFetched, int YearsSkipped, int Inserted, int Filtered, string? Error, bool Cancelled);

    public interface IAnnouncementBackfillService
    {
        /// <summary>回補單一股票歷史重大訊息 (起始年到今年，逐年一個請求)；progress 回報 (已處理年數, 總年數)</summary>
        Task<AnnouncementBackfillResult> BackfillAsync(string stockId, IProgress<(int Done, int Total)>? progress, CancellationToken cancellationToken);
    }

    /// <summary>
    /// 單檔歷史重大訊息回補：從 Mops:HistoryStartYear (預設 2002) 到今年逐年請求觀測站，每次間隔 Mops:RequestDelayMs (預設 5000 毫秒)。
    /// 往年資料庫已有資料的年度略過 (可中斷後續傳)；今年一律重抓。除權息公告濾掉。任何錯誤立即停止、不重試，已存的保留。
    /// </summary>
    public class AnnouncementBackfillService : IAnnouncementBackfillService
    {
        private readonly IMopsAnnouncementApiClient _api;
        private readonly IStockAnnouncementRepository _repository;
        private readonly int _delayMs;
        private readonly int _startYear;
        private readonly Func<DateTime> _now;

        public AnnouncementBackfillService(IMopsAnnouncementApiClient api, IStockAnnouncementRepository repository, IConfiguration configuration)
            : this(api, repository,
                int.TryParse(configuration["Mops:RequestDelayMs"], out int ms) ? ms : 5000,
                int.TryParse(configuration["Mops:HistoryStartYear"], out int y) ? y : 2002, () => DateTime.Now) { }

        public AnnouncementBackfillService(IMopsAnnouncementApiClient api, IStockAnnouncementRepository repository, int delayMs, int startYear, Func<DateTime> now)
        {
            _api = api; _repository = repository; _delayMs = delayMs; _startYear = startYear; _now = now;
        }

        public async Task<AnnouncementBackfillResult> BackfillAsync(string stockId, IProgress<(int Done, int Total)>? progress, CancellationToken cancellationToken)
        {
            stockId = stockId?.Trim() ?? "";
            if (stockId.Length == 0 || stockId.Length > 10 || !stockId.All(char.IsAsciiLetterOrDigit))
                return new AnnouncementBackfillResult(stockId, 0, 0, 0, 0, 0, "請輸入正確的股票代號", false);
            int thisYear = _now().Year;
            int total = thisYear - _startYear + 1, fetched = 0, skipped = 0, inserted = 0, filtered = 0, done = 0;
            try
            {
                bool requested = false;
                for (int year = thisYear; year >= _startYear; year--)   // 新到舊：先補最近的，中斷時最有用的先存下來
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (year < thisYear && await _repository.CountByYearAsync(stockId, year) > 0) { skipped++; progress?.Report((++done, total)); continue; }
                    if (requested && _delayMs > 0) await Task.Delay(_delayMs, cancellationToken);
                    var rows = await _api.GetYearAsync(stockId, year, cancellationToken);
                    requested = true;
                    var keep = rows.Where(r => !AnnouncementFilter.IsExRightsDividend(r.Subject)).ToList();
                    filtered += rows.Count - keep.Count;
                    inserted += await _repository.InsertNewAsync(keep);
                    fetched++;
                    progress?.Report((++done, total));
                }
                return new AnnouncementBackfillResult(stockId, total, fetched, skipped, inserted, filtered, null, false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return new AnnouncementBackfillResult(stockId, total, fetched, skipped, inserted, filtered, null, true); }
            catch (Exception ex) { return new AnnouncementBackfillResult(stockId, total, fetched, skipped, inserted, filtered, ex.Message, false); }
        }
    }
}
