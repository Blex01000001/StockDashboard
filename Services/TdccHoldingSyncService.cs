using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    public record TdccHoldingSyncResult(string? DataDate, int RowsWritten, bool AlreadyLatest, string? Error, bool Cancelled);

    public interface ITdccHoldingSyncService
    {
        Task<TdccHoldingSyncResult> SyncAsync(CancellationToken cancellationToken);
    }

    /// <summary>
    /// 集保股權分散表同步：下載最新一週 CSV，資料日期不比資料庫最新日期新就不寫入 (冪等；每天跑只有集保公布新的一週才會寫入)。
    /// 寫入 StockHoldingLevel，與 FinMind 來源共用同一張表 (同股同日同分級覆蓋)。
    /// </summary>
    public class TdccHoldingSyncService : ITdccHoldingSyncService
    {
        private readonly ITdccHoldingApiClient _api;
        private readonly IStockHoldingLevelRepository _repository;

        public TdccHoldingSyncService(ITdccHoldingApiClient api, IStockHoldingLevelRepository repository) { _api = api; _repository = repository; }

        public async Task<TdccHoldingSyncResult> SyncAsync(CancellationToken cancellationToken)
        {
            try
            {
                var rows = await _api.GetLatestAsync(cancellationToken);
                if (rows.Count == 0) return new TdccHoldingSyncResult(null, 0, false, "集保沒有回傳股權分散資料", false);
                string date = rows.Max(r => r.Date)!;
                var latest = await _repository.GetLatestDateAsync();
                if (latest != null && string.CompareOrdinal(date, latest) <= 0) return new TdccHoldingSyncResult(date, 0, true, null, false);
                cancellationToken.ThrowIfCancellationRequested();
                int written = await _repository.UpsertAsync(rows.Where(r => r.Date == date));
                return new TdccHoldingSyncResult(date, written, false, null, false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return new TdccHoldingSyncResult(null, 0, false, null, true); }
            catch (Exception ex) { return new TdccHoldingSyncResult(null, 0, false, ex.Message, false); }
        }
    }
}
