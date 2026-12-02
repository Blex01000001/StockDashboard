using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    public class MarketIndexSyncResult
    {
        public int RowsWritten { get; set; }
        public string? FirstDate { get; set; }   // 這次取回資料的日期範圍
        public string? LastDate { get; set; }
        public bool Cancelled { get; set; }
        public string? Error { get; set; }
    }

    public interface IMarketIndexSyncService
    {
        Task<MarketIndexSyncResult> SyncSoxAsync(CancellationToken cancellationToken);
        Task<MarketIndexSyncResult> SyncTwiiAsync(CancellationToken cancellationToken);
    }

    /// <summary>
    /// 費半 (SOX) 同步：一次請求取回 2020-01-01 起的日線 (使用者指定，原本只抓一年；要讓 2020 年起的事件標記都有費半漲跌幅)，
    /// 寫入 MarketIndexDaily (同日覆蓋，之前存的不會刪)。
    /// 加權指數 (TWII)：一次請求取回 2020-01-01 起的全部日線 (使用者要比對 2020 年起的台股重大事件)，同樣寫入 MarketIndexDaily。
    /// </summary>
    public class MarketIndexSyncService : IMarketIndexSyncService
    {
        // 費半、加權指數都從 2020-01-01 起 (使用者要比對 2020 年起的重大事件)
        public static readonly DateTime SoxFirstDate = new(2020, 1, 1);
        public static readonly DateTime TwiiFirstDate = new(2020, 1, 1);

        private readonly IMarketIndexApiClient _api;
        private readonly IMarketIndexRepository _repository;
        private readonly Func<DateTime> _utcNow;

        public MarketIndexSyncService(IMarketIndexApiClient api, IMarketIndexRepository repository)
            : this(api, repository, () => DateTime.UtcNow) { }

        // 測試用：可指定「現在時間」
        public MarketIndexSyncService(IMarketIndexApiClient api, IMarketIndexRepository repository, Func<DateTime> utcNow)
        {
            _api = api;
            _repository = repository;
            _utcNow = utcNow;
        }

        public Task<MarketIndexSyncResult> SyncSoxAsync(CancellationToken cancellationToken) =>
            SyncAsync(MarketIndexApiClient.SoxCode, MarketIndexApiClient.SoxSymbol, "費半", SoxFirstDate, cancellationToken);

        public Task<MarketIndexSyncResult> SyncTwiiAsync(CancellationToken cancellationToken) =>
            SyncAsync(MarketIndexApiClient.TwiiCode, MarketIndexApiClient.TwiiSymbol, "加權指數", TwiiFirstDate, cancellationToken);

        private async Task<MarketIndexSyncResult> SyncAsync(string code, string symbol, string label, DateTime from, CancellationToken cancellationToken)
        {
            var result = new MarketIndexSyncResult();
            try
            {
                var rows = await _api.GetDailyAsync(code, symbol, from, _utcNow().Date, cancellationToken);
                if (rows.Count == 0)
                {
                    result.Error = $"Yahoo 沒有回傳{label}日線資料";
                    return result;
                }
                result.FirstDate = rows[0].TradeDate;
                result.LastDate = rows[^1].TradeDate;
                result.RowsWritten = await _repository.UpsertAsync(rows);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                result.Cancelled = true;
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
            }
            return result;
        }
    }
}
