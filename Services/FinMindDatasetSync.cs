using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    /// <summary>一個 FinMind 個股資料集的同步 (每檔股票一個請求，進度記在 FinMindSyncLog)；「全部回補」依序呼叫每一個。</summary>
    public interface IFinMindDatasetSync
    {
        string Dataset { get; }
        string Label { get; }                  // 畫面顯示名稱
        int RequestsPerStock { get; }
        /// <summary>幾天內同步過就視為最新、回補時略過</summary>
        int FreshDays { get; }
        /// <summary>同步日期 &gt;= 這個日期就視為最新 (預設今天往前 FreshDays 天；月／季資料改用發布日曆，一個月／一季只更新一次)</summary>
        DateTime FreshSince(DateTime today) => today.Date.AddDays(-FreshDays);
        Task<List<string>> GetPendingAsync(IReadOnlyList<string> stockIds);
        Task<FinMindSyncResult> SyncAsync(IReadOnlyList<string> stockIds, bool fullReload, IProgress<FinMindSyncProgress>? progress, CancellationToken cancellationToken);
    }

    /// <summary>
    /// 單一資料集同步的共用流程：第一次從 EarliestDate 抓到今天，之後從上次同步日往前 OverlapDays 天開始 (補上事後修正或晚公布的資料)；
    /// 請求間隔沿用 FinMind:RequestDelayMs (回補可用 FinMindToken.DelayOverrideMs 覆蓋)；
    /// 封鎖 / 達上限 → Blocked；會員等級不足 → LevelDenied；其他錯誤也停止，已完成的股票都已寫入。
    /// </summary>
    public abstract class FinMindDatasetSyncBase : IFinMindDatasetSync
    {
        private readonly IFinMindSyncLogRepository _log;
        private readonly int _delayMs;
        private readonly Func<DateTime> _now;

        protected FinMindDatasetSyncBase(IFinMindSyncLogRepository log, IConfiguration configuration)
            : this(log, int.TryParse(configuration["FinMind:RequestDelayMs"], out int ms) ? ms : 2000, () => DateTime.Now) { }

        // 測試用：可指定請求間隔與「現在時間」
        protected FinMindDatasetSyncBase(IFinMindSyncLogRepository log, int delayMs, Func<DateTime> now)
        {
            _log = log;
            _delayMs = delayMs;
            _now = now;
        }

        public abstract string Dataset { get; }
        public abstract string Label { get; }
        public virtual int RequestsPerStock => 1;
        /// <summary>true = 「全部回補／一鍵更新」略過 ETF (00 開頭)：該資料集對 ETF 沒有意義 (例如本益比、股價淨值比)</summary>
        protected virtual bool SkipEtf => false;
        public abstract int FreshDays { get; }
        public virtual DateTime FreshSince(DateTime today) => today.Date.AddDays(-FreshDays);
        protected abstract DateTime EarliestDate { get; }
        protected DateTime Now => _now();
        protected abstract int OverlapDays { get; }

        /// <summary>下載並寫入，回傳寫入筆數</summary>
        protected abstract Task<int> FetchAndSaveAsync(string stockId, DateTime from, DateTime to, CancellationToken cancellationToken);

        public DateTime StartDate(string? lastSynced, bool fullReload)
        {
            if (fullReload || lastSynced == null || !DateTime.TryParse(lastSynced, out var last)) return EarliestDate;
            var start = last.Date.AddDays(-OverlapDays);
            return start < EarliestDate ? EarliestDate : start;
        }

        public async Task<List<string>> GetPendingAsync(IReadOnlyList<string> stockIds)
        {
            string from = FreshSince(_now()).ToString("yyyy-MM-dd");
            var synced = await _log.GetSyncedAsync(Dataset);
            return stockIds.Where(id => !(SkipEtf && id.StartsWith("00", StringComparison.Ordinal)))
                .Where(id => !(synced.TryGetValue(id, out var last) && string.CompareOrdinal(last, from) >= 0)).ToList();
        }

        public async Task<FinMindSyncResult> SyncAsync(IReadOnlyList<string> stockIds, bool fullReload, IProgress<FinMindSyncProgress>? progress, CancellationToken cancellationToken)
        {
            var result = new FinMindSyncResult();
            var today = _now().Date;
            var synced = await _log.GetSyncedAsync(Dataset);

            for (int i = 0; i < stockIds.Count; i++)
            {
                string stockId = stockIds[i];
                if (cancellationToken.IsCancellationRequested) { result.Cancelled = true; return result; }

                synced.TryGetValue(stockId, out var last);
                var from = StartDate(last, fullReload);
                progress?.Report(new FinMindSyncProgress(i, stockIds.Count, stockId, $"下載 {stockId} {Label}（{from:yyyy-MM-dd} 起）"));

                if (result.Requests > 0 && _delayMs > 0)
                {
                    try { await Task.Delay(FinMindToken.DelayMs(_delayMs), cancellationToken); }
                    catch (OperationCanceledException) { result.Cancelled = true; return result; }
                }

                try
                {
                    result.Requests++;
                    result.RowsWritten += await FetchAndSaveAsync(stockId, from, today, cancellationToken);
                    await _log.LogAsync(stockId, Dataset, today.ToString("yyyy-MM-dd"), _now());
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
                catch (FinMindLevelException ex)
                {
                    result.LevelDenied = true;
                    result.Error = $"{Label}：{ex.Message}";
                    return result;
                }
                catch (Exception ex)
                {
                    result.Error = $"{stockId} {Label}：{ex.Message}";
                    return result;
                }

                result.StocksDone++;
                progress?.Report(new FinMindSyncProgress(i + 1, stockIds.Count, stockId, $"完成 {stockId}"));
            }
            return result;
        }
    }
}
