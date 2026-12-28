using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    public class MarginMarketSyncResult
    {
        public int DaysWithData { get; set; }
        public int RowsWritten { get; set; }
        public int Requests { get; set; }
        public string? LastDate { get; set; }
        public bool Cancelled { get; set; }
        public string? Error { get; set; }
    }

    public interface IMarginMarketSyncService
    {
        Task<MarginMarketSyncResult> SyncRecentAsync(IProgress<string>? progress, CancellationToken cancellationToken);
    }

    /// <summary>
    /// 一鍵更新的「融資融券」：證交所 (上市) ＋ 櫃買中心 (上櫃)，一天只要 2 個請求。
    /// - 範圍：資料庫最新一筆的隔天 ~ 今天，最多往前 30 天 (還沒有資料補 7 天)；週末略過，由舊到新，一天寫完才算完成
    /// - 證交所當天沒資料 (假日或還沒公布) 就略過該天，下次再試；證交所有資料但櫃買沒有 (櫃買的假日與證交所相同，視為櫃買還沒公布) 就整天不寫入並停止，下次再補
    /// - 請求間隔 Twse:RequestDelayMs；任何錯誤 (被封鎖、格式改版) 立即停止、不重試，已寫入的保留
    /// </summary>
    public class MarginMarketSyncService : IMarginMarketSyncService
    {
        public const int MaxDays = 30;
        public const int FallbackDays = 7;

        private readonly IMarginMarketApiClient _client;
        private readonly IStockMarginRepository _repository;
        private readonly int _delayMs;
        private readonly Func<DateTime> _now;

        public MarginMarketSyncService(IMarginMarketApiClient client, IStockMarginRepository repository, IConfiguration configuration)
            : this(client, repository, int.TryParse(configuration["Twse:RequestDelayMs"], out int ms) ? ms : 2500, () => DateTime.Now) { }

        // 測試用
        public MarginMarketSyncService(IMarginMarketApiClient client, IStockMarginRepository repository, int delayMs, Func<DateTime> now)
        {
            _client = client; _repository = repository; _delayMs = delayMs; _now = now;
        }

        public async Task<MarginMarketSyncResult> SyncRecentAsync(IProgress<string>? progress, CancellationToken cancellationToken)
        {
            var result = new MarginMarketSyncResult();
            var today = _now().Date;
            DateTime from;
            string? last = await _repository.GetLastDateAsync();
            from = last != null && DateTime.TryParse(last, out var d) ? d.Date.AddDays(1) : today.AddDays(-FallbackDays);
            if (from < today.AddDays(-MaxDays)) from = today.AddDays(-MaxDays);

            var days = new List<DateTime>();
            for (var day = from; day <= today; day = day.AddDays(1))
                if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) days.Add(day);

            try
            {
                foreach (var day in days)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string date = day.ToString("yyyy-MM-dd");
                    progress?.Report($"下載 {date} 上市融資融券");
                    await WaitAsync(result, cancellationToken);
                    result.Requests++;
                    var twse = await _client.GetTwseAsync(day, cancellationToken);
                    if (twse.Count == 0) continue;   // 假日或還沒公布

                    progress?.Report($"下載 {date} 上櫃融資融券");
                    await WaitAsync(result, cancellationToken);
                    result.Requests++;
                    var tpex = await _client.GetTpexAsync(day, cancellationToken);
                    if (tpex.Count == 0) break;   // 之後的日子不能先寫 (最新日期會跳過這一天)

                    result.RowsWritten += await _repository.UpsertAsync(twse.Concat(tpex));
                    result.DaysWithData++;
                    result.LastDate = date;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { result.Cancelled = true; }
            catch (Exception ex) { result.Error = ex.Message; }
            return result;
        }

        // 每次請求前等待 (第一次除外)
        private async Task WaitAsync(MarginMarketSyncResult result, CancellationToken cancellationToken)
        {
            if (result.Requests > 0 && _delayMs > 0) await Task.Delay(_delayMs, cancellationToken);
        }
    }
}
