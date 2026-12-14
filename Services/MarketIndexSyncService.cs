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
        public bool SymbolMissing { get; set; }   // 失敗原因只是這個代號查無資料 (來源本身正常)：同一組後面的步驟不必略過
    }

    public interface IMarketIndexSyncService
    {
        Task<MarketIndexSyncResult> SyncSoxAsync(CancellationToken cancellationToken);
        Task<MarketIndexSyncResult> SyncTwiiAsync(CancellationToken cancellationToken);
        Task<MarketIndexSyncResult> SyncOtcAsync(CancellationToken cancellationToken);
        Task<MarketIndexSyncResult> SyncUsdTwdAsync(CancellationToken cancellationToken);
    }

    /// <summary>
    /// 費半 (SOX) 同步：一次請求取回 2020-01-01 起的日線 (使用者指定，原本只抓一年；要讓 2020 年起的事件標記都有費半漲跌幅)，
    /// 寫入 MarketIndexDaily (同日覆蓋，之前存的不會刪)。
    /// 加權指數 (TWII)：資料庫還沒有 1997-07-02 起的歷史時，一次請求取回全部日線 (使用者要求更新歷史)，同樣寫入 MarketIndexDaily；
    /// 歷史完整之後，每次只補「最後一筆往前 30 天」到今天 (日常更新不必重抓十幾年)。費半同理 (起點 2020-01-01)。
    /// </summary>
    public class MarketIndexSyncService : IMarketIndexSyncService
    {
        // 費半從 2020-01-01 起 (使用者要比對 2020 年起的重大事件)；加權指數從 Yahoo ^TWII 最早的日線 1997-07-02 起 (使用者要求更新歷史)
        public static readonly DateTime SoxFirstDate = new(2020, 1, 1);
        public static readonly DateTime TwiiFirstDate = new(1997, 7, 2);
        // 櫃買指數、美元兌台幣 (給 LLM 分析的大環境資料) 與費半同樣從 2020-01-01 起，一次請求
        public static readonly DateTime MacroFirstDate = new(2020, 1, 1);

        // 已經有完整歷史後，之後的同步只往前補這麼多天 (涵蓋 Yahoo 偶爾修正最近幾天的資料)，不必每次下載全部歷史
        public const int IncrementalOverlapDays = 30;
        private const int StartToleranceDays = 10;   // 資料庫最早的日期在起點後這麼多天內 (起點可能不是交易日) 就視為歷史已完整

        private readonly IMarketIndexApiClient _api;
        private readonly IMarketIndexRepository _repository;
        private readonly Func<DateTime> _utcNow;
        private readonly ITpexIndexApiClient? _tpex;

        public MarketIndexSyncService(IMarketIndexApiClient api, IMarketIndexRepository repository, ITpexIndexApiClient tpex)
            : this(api, repository, () => DateTime.UtcNow, tpex) { }

        public MarketIndexSyncService(IMarketIndexApiClient api, IMarketIndexRepository repository)
            : this(api, repository, () => DateTime.UtcNow) { }

        // 測試用：可指定「現在時間」
        public MarketIndexSyncService(IMarketIndexApiClient api, IMarketIndexRepository repository, Func<DateTime> utcNow, ITpexIndexApiClient? tpex = null)
        {
            _api = api;
            _repository = repository;
            _utcNow = utcNow;
            _tpex = tpex;
        }

        public Task<MarketIndexSyncResult> SyncSoxAsync(CancellationToken cancellationToken) =>
            SyncAsync(MarketIndexApiClient.SoxCode, MarketIndexApiClient.SoxSymbol, "費半", SoxFirstDate, cancellationToken);

        public Task<MarketIndexSyncResult> SyncTwiiAsync(CancellationToken cancellationToken) =>
            SyncAsync(MarketIndexApiClient.TwiiCode, MarketIndexApiClient.TwiiSymbol, "加權指數", TwiiFirstDate, cancellationToken);

        /// <summary>櫃買指數：來源是櫃買中心開放資料 (只有近期日收盤，沒有完整歷史)，每次更新把近期寫入 (同日覆蓋)，歷史靠每天更新累積</summary>
        public async Task<MarketIndexSyncResult> SyncOtcAsync(CancellationToken cancellationToken)
        {
            var result = new MarketIndexSyncResult();
            try
            {
                if (_tpex == null) { result.Error = "沒有設定櫃買指數來源"; return result; }
                var rows = await _tpex.GetRecentAsync(cancellationToken);
                if (rows.Count == 0) { result.Error = "櫃買中心沒有回傳櫃買指數資料"; return result; }
                result.FirstDate = rows[0].TradeDate;
                result.LastDate = rows[^1].TradeDate;
                result.RowsWritten = await _repository.UpsertAsync(rows);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { result.Cancelled = true; }
            catch (Exception ex) { result.Error = ex.Message; }
            return result;
        }

        public Task<MarketIndexSyncResult> SyncUsdTwdAsync(CancellationToken cancellationToken) =>
            SyncAsync(MarketIndexApiClient.UsdTwdCode, MarketIndexApiClient.UsdTwdSymbol, "美元兌台幣", MacroFirstDate, cancellationToken);

        private async Task<MarketIndexSyncResult> SyncAsync(string code, string symbol, string label, DateTime from, CancellationToken cancellationToken)
        {
            var result = new MarketIndexSyncResult();
            try
            {
                var rows = await _api.GetDailyAsync(code, symbol, await StartDateAsync(code, from), _utcNow().Date, cancellationToken);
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
                result.SymbolMissing = ex is MarketIndexSymbolException { SymbolMissing: true };
            }
            return result;
        }

        // 這次要從哪天開始下載：資料庫已有從 from 起的完整歷史 → 只補最後一筆往前 30 天；否則 (沒資料、或歷史不夠早，例如舊版只抓過一年) → 從 from 全部重抓
        private async Task<DateTime> StartDateAsync(string code, DateTime from)
        {
            try
            {
                var (first, last, days) = await _repository.GetSummaryAsync(code);
                if (days > 0 && first != null && last != null
                    && DateTime.TryParse(first, out var firstDate) && DateTime.TryParse(last, out var lastDate)
                    && firstDate <= from.AddDays(StartToleranceDays))
                {
                    var start = lastDate.AddDays(-IncrementalOverlapDays);
                    return start < from ? from : start;
                }
            }
            catch (Exception) { /* 舊資料庫沒有這張表等情況：照舊全部下載 */ }
            return from;
        }
    }
}
