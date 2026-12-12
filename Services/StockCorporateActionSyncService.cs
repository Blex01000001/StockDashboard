using StockDashboard.Models.Entities;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    /// <summary>除權息資料來源。實際的 API Client (目前是 FinMind) 實作此介面，回傳與來源無關的事件。</summary>
    public interface IStockCorporateActionApiClient
    {
        // 取得單一股票的除權息事件 (整段歷史，由呼叫端決定要寫入哪些)
        Task<List<StockCorporateActionEntity>> GetActionsAsync(string stockId, CancellationToken cancellationToken = default);
    }

    /// <summary>同步進度 (Done = 已完成幾檔)</summary>
    public record StockCorporateActionSyncProgress(int Done, int Total, string StockId, string Message);

    public class StockCorporateActionSyncResult
    {
        public int StocksSkipped { get; set; }        // 因為 90 天內已同步過而略過的檔數 (也算在 StocksDone)
        public int StocksDone { get; set; }           // 完成的股票數 (含沒有事件的)
        public int StocksWithoutEvents { get; set; }  // 其中來源沒有任何除權息資料的檔數
        public int RowsWritten { get; set; }
        public int DividendRowsWritten { get; set; }  // 股利政策表寫入的筆數
        public int EpsRowsWritten { get; set; }       // 單季 EPS 寫入的筆數
        public int IncomeRowsWritten { get; set; }    // 單季損益 (營收、毛利、營業利益、淨利) 寫入的筆數
        public int Requests { get; set; }
        public bool Cancelled { get; set; }
        public bool Blocked { get; set; }             // FinMind 封鎖 IP 或達請求上限
        public string? Error { get; set; }
    }

    public interface IStockCorporateActionSyncService
    {
        /// <param name="forceReload">true = 忽略同步紀錄，全部重抓；預設略過 <see cref="StockCorporateActionSyncService.ExpireDays"/> 天內已同步過的股票</param>
        Task<StockCorporateActionSyncResult> SyncAsync(IReadOnlyList<string> stockIds, IProgress<StockCorporateActionSyncProgress>? progress, CancellationToken cancellationToken, bool forceReload = false);
    }

    /// <summary>
    /// 除權息同步：逐檔取回整段歷史，寫入 StockExRightEvent (同日覆蓋，舊資料不刪)；
    /// 有提供股利來源時，每檔再多一個請求取回股利政策表 (現金／股票股利)，寫入 StockDividendPolicy；
    /// 有提供 EPS 來源時再多一個請求取回單季 EPS，寫入 StockQuarterEps。
    /// - 每次請求間隔 FinMind:RequestDelayMs (預設 2000 毫秒)
    /// - 封鎖 / 達上限 (FinMindBlockedException) 或任何錯誤立即停止，已完成的股票都已寫入
    /// - 從未除權息的股票沒有資料是正常的，不算錯誤
    /// </summary>
    public class StockCorporateActionSyncService : IStockCorporateActionSyncService
    {
        private readonly IStockCorporateActionApiClient _api;
        private readonly IStockCorporateActionRepository _repository;
        private readonly IStockDividendApiClient? _dividendApi;
        private readonly IStockDividendRepository? _dividendRepository;
        private readonly IStockEpsApiClient? _epsApi;
        private readonly IStockEpsRepository? _epsRepository;
        private readonly IStockIncomeRepository? _incomeRepository;
        private readonly int _delayMs;

        /// <summary>同步紀錄多久以內算「已同步」(使用者指定 90 天)：超過就重抓，才抓得到新公告的股利與新一季 EPS</summary>
        public const int ExpireDays = 90;

        public StockCorporateActionSyncService(IStockCorporateActionApiClient api, IStockCorporateActionRepository repository, IConfiguration configuration,
            IStockDividendApiClient? dividendApi = null, IStockDividendRepository? dividendRepository = null,
            IStockEpsApiClient? epsApi = null, IStockEpsRepository? epsRepository = null, IStockIncomeRepository? incomeRepository = null)
            : this(api, repository, int.TryParse(configuration["FinMind:RequestDelayMs"], out int ms) ? ms : 2000, dividendApi, dividendRepository, epsApi, epsRepository, incomeRepository) { }

        // 測試用：可指定請求間隔
        public StockCorporateActionSyncService(IStockCorporateActionApiClient api, IStockCorporateActionRepository repository, int delayMs,
            IStockDividendApiClient? dividendApi = null, IStockDividendRepository? dividendRepository = null,
            IStockEpsApiClient? epsApi = null, IStockEpsRepository? epsRepository = null, IStockIncomeRepository? incomeRepository = null)
        {
            _epsApi = epsApi;
            _epsRepository = epsRepository;
            _incomeRepository = incomeRepository;
            _api = api;
            _repository = repository;
            _delayMs = delayMs;
            _dividendApi = dividendApi;
            _dividendRepository = dividendRepository;
        }

        public async Task<StockCorporateActionSyncResult> SyncAsync(IReadOnlyList<string> stockIds, IProgress<StockCorporateActionSyncProgress>? progress, CancellationToken cancellationToken, bool forceReload = false)
        {
            var result = new StockCorporateActionSyncResult();
            // 同步紀錄讀不到 (例如資料表不存在) 只當作沒有紀錄，不影響同步
            Dictionary<string, DateTime> synced;
            try { synced = forceReload ? new() : await _repository.GetSyncedAtAsync(); }
            catch { synced = new(); }
            for (int i = 0; i < stockIds.Count; i++)
            {
                string stockId = stockIds[i];
                if (cancellationToken.IsCancellationRequested) { result.Cancelled = true; return result; }
                if (synced.TryGetValue(stockId, out var at) && (DateTime.Now - at).TotalDays < ExpireDays)
                {
                    result.StocksSkipped++;
                    result.StocksDone++;
                    progress?.Report(new StockCorporateActionSyncProgress(i + 1, stockIds.Count, stockId, $"略過 {stockId}（{ExpireDays} 天內已同步）"));
                    continue;
                }
                progress?.Report(new StockCorporateActionSyncProgress(i, stockIds.Count, stockId, $"下載 {stockId} 除權息"));

                try
                {
                    await DelayBeforeRequestAsync(result, cancellationToken);
                    result.Requests++;
                    // 壞資料 (前收盤或參考價 <= 0、沒有日期) 不寫入；代號一律以要求的為準
                    var rows = (await _api.GetActionsAsync(stockId, cancellationToken))
                        .Where(a => a.PreClose > 0 && a.RefPrice > 0 && !string.IsNullOrEmpty(a.ExDate))
                        .Select(a => new StockCorporateActionEntity { StockId = stockId, ExDate = a.ExDate, PreClose = a.PreClose, RefPrice = a.RefPrice })
                        .ToList();
                    if (rows.Count > 0) result.RowsWritten += await _repository.UpsertAsync(rows);
                    else result.StocksWithoutEvents++;

                    // 股利 (現金／股票股利)：寫入失敗與封鎖的處理同上；沒有資料不算錯誤
                    if (_dividendApi != null && _dividendRepository != null)
                    {
                        await DelayBeforeRequestAsync(result, cancellationToken);
                        result.Requests++;
                        var dividends = (await _dividendApi.GetDividendsAsync(stockId, cancellationToken))
                            .Where(d => !string.IsNullOrWhiteSpace(d.Period) && (d.CashDividend > 0 || d.StockDividend > 0))
                            .Select(d => new StockDividendEntity { StockId = stockId, Period = d.Period, CashDividend = d.CashDividend, StockDividend = d.StockDividend, CashExDate = d.CashExDate ?? "", StockExDate = d.StockExDate ?? "" })
                            .ToList();
                        if (dividends.Count > 0) result.DividendRowsWritten += await _dividendRepository.UpsertAsync(dividends);
                    }

                    // 單季 EPS (與單季損益同一個請求)：同上；只留季別合理的列。損益寫入失敗不影響 EPS (已先寫入)
                    if (_epsApi != null && _epsRepository != null)
                    {
                        await DelayBeforeRequestAsync(result, cancellationToken);
                        result.Requests++;
                        var (epsRaw, incomeRaw) = await _epsApi.GetStatementsAsync(stockId, cancellationToken);
                        var eps = epsRaw
                            .Where(e => e.Quarter is >= 1 and <= 4 && e.Year > 1900)
                            .Select(e => new StockEpsEntity { StockId = stockId, Year = e.Year, Quarter = e.Quarter, Eps = e.Eps })
                            .ToList();
                        if (eps.Count > 0) result.EpsRowsWritten += await _epsRepository.UpsertAsync(eps);

                        if (_incomeRepository != null)
                        {
                            var income = incomeRaw
                                .Where(e => e.Quarter is >= 1 and <= 4 && e.Year > 1900)
                                .Select(e => new StockIncomeEntity { StockId = stockId, Year = e.Year, Quarter = e.Quarter, Revenue = e.Revenue, GrossProfit = e.GrossProfit, OperatingIncome = e.OperatingIncome, NetIncome = e.NetIncome })
                                .ToList();
                            if (income.Count > 0) result.IncomeRowsWritten += await _incomeRepository.UpsertAsync(income);
                        }
                    }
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

                // 三個請求都成功才記錄 (中途被擋就不記，下次重做這一檔)；記錄失敗不影響同步
                try { await _repository.LogSyncedAsync(stockId, DateTime.Now); } catch { }
                result.StocksDone++;
                progress?.Report(new StockCorporateActionSyncProgress(i + 1, stockIds.Count, stockId, $"完成 {stockId}"));
            }
            return result;
        }

        // 每次請求前等間隔 (第一個請求不等)；等待中被取消時丟出取消例外，由呼叫端的 catch 處理
        private async Task DelayBeforeRequestAsync(StockCorporateActionSyncResult result, CancellationToken cancellationToken)
        {
            if (result.Requests > 0 && _delayMs > 0) await Task.Delay(FinMindToken.DelayMs(_delayMs), cancellationToken);
        }
    }
}
