using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    public enum DailyStepStatus { Done, Failed, Skipped, Cancelled }

    /// <summary>一鍵更新的其中一步 (日線、三大法人、加權指數、費半) 的結果</summary>
    public record DailyStepResult(string Name, DailyStepStatus Status, string Summary);

    public record DailyUpdateProgress(string Step, string Message);

    public class DailyUpdateResult
    {
        public List<DailyStepResult> Steps { get; } = new();
        public bool Cancelled { get; set; }
        public bool HasError => Steps.Any(s => s.Status == DailyStepStatus.Failed);
    }

    public interface IDailyUpdateService
    {
        Task<DailyUpdateResult> RunAsync(IProgress<DailyUpdateProgress>? progress, CancellationToken cancellationToken);
    }

    /// <summary>
    /// 一鍵更新到今天：依序同步 ①全市場日線 ②三大法人 (證交所，其後接全市場融資融券：證交所＋櫃買中心) ③加權指數 ④費半 ⑤Brent 原油 (Yahoo) ⑥上櫃日線 ⑦集保股權分散 (免費 CSV，每週一次) ⑧重大訊息 (證交所 OpenAPI 當日) ⑨財報與籌碼 (FinMind：除權除息、月營收、資產負債表、現金流量表、本益比、股權分散表；月資料每月、季資料每季只更新一次)。
    /// - 證交所兩步 (日線→三大法人) 與 Yahoo 三步 (加權指數→費半→原油) 各自是一組：組內任何一步出錯就略過同組後面的步驟
    ///   (同一個來源，多半是同一個原因被封鎖，不重試)；另一組不受影響，照常執行
    /// - 上櫃日線：自動找「最近停止更新」的股票 (最後一天落後資料庫最新日期、60 天內、最多 30 檔；多半是上櫃) 用 FinMind 補到今天
    /// - 日線：從最後一個有資料的日期補到今天 (MarketDailySyncService.SyncRecentAsync)
    /// - 三大法人：從最後一個有資料的日期補到今天，最多往前補 30 天 (證交所逐日全市場只適合補最近；更早請用 FinMind)
    /// - 指數：加權指數 (1997 年起)、費半 (2020 年起)；歷史還沒補齊時一次請求取回全部，之後只補最近 30 天 (同日覆蓋)
    /// </summary>
    public class DailyUpdateService : IDailyUpdateService
    {
        public const int InstitutionalMaxDays = 30;      // 三大法人最多往前補幾天
        public const int InstitutionalFallbackDays = 7;  // 還沒有任何三大法人資料時補幾天

        private readonly IMarketDailySyncService _market;
        private readonly IInstitutionalSyncService _institutional;
        private readonly IInstitutionalRepository _institutionalRepository;
        private readonly IMarketIndexSyncService _index;
        private readonly IFinMindPriceSyncService? _otcPrice;
        private readonly IYahooOilSyncService? _oil;
        private readonly IFinMindDailyUpdateService? _finMindData;
        private readonly ITdccHoldingSyncService? _tdcc;
        private readonly IAnnouncementSyncService? _announcements;
        private readonly IMarginMarketSyncService? _margin;
        private readonly Func<DateTime> _now;

        public DailyUpdateService(IMarketDailySyncService market, IInstitutionalSyncService institutional, IInstitutionalRepository institutionalRepository, IMarketIndexSyncService index, IFinMindPriceSyncService otcPrice,
            IYahooOilSyncService? oil = null, IFinMindDailyUpdateService? finMindData = null, ITdccHoldingSyncService? tdcc = null, IAnnouncementSyncService? announcements = null, IMarginMarketSyncService? margin = null)
            : this(market, institutional, institutionalRepository, index, () => DateTime.Now, otcPrice, oil, finMindData, tdcc, announcements, margin) { }

        // 測試用：可指定「現在時間」；不給 otcPrice 就沒有「上櫃日線」這一步
        public DailyUpdateService(IMarketDailySyncService market, IInstitutionalSyncService institutional, IInstitutionalRepository institutionalRepository, IMarketIndexSyncService index, Func<DateTime> now, IFinMindPriceSyncService? otcPrice = null,
            IYahooOilSyncService? oil = null, IFinMindDailyUpdateService? finMindData = null, ITdccHoldingSyncService? tdcc = null, IAnnouncementSyncService? announcements = null, IMarginMarketSyncService? margin = null)
        {
            _margin = margin;
            _tdcc = tdcc;
            _announcements = announcements;
            _otcPrice = otcPrice;
            _oil = oil;
            _finMindData = finMindData;
            _market = market;
            _institutional = institutional;
            _institutionalRepository = institutionalRepository;
            _index = index;
            _now = now;
        }

        public async Task<DailyUpdateResult> RunAsync(IProgress<DailyUpdateProgress>? progress, CancellationToken cancellationToken)
        {
            var result = new DailyUpdateResult();
            bool twseFailed = false, yahooFailed = false, finMindFailed = false;

            async Task Step(string name, bool skipBecause, string skipReason, Action onFailed, Func<IProgress<string>, Task<DailyStepResult>> run)
            {
                if (result.Cancelled || cancellationToken.IsCancellationRequested)
                {
                    result.Cancelled = true;
                    result.Steps.Add(new DailyStepResult(name, DailyStepStatus.Skipped, "已停止，未執行"));
                    return;
                }
                if (skipBecause)
                {
                    result.Steps.Add(new DailyStepResult(name, DailyStepStatus.Skipped, skipReason));
                    return;
                }
                progress?.Report(new DailyUpdateProgress(name, "開始..."));
                DailyStepResult step;
                try
                {
                    step = await run(new CallbackProgress<string>(m => progress?.Report(new DailyUpdateProgress(name, m))));
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    step = new DailyStepResult(name, DailyStepStatus.Cancelled, "已停止");
                }
                catch (Exception ex)
                {
                    step = new DailyStepResult(name, DailyStepStatus.Failed, ex.Message);
                }
                if (step.Status == DailyStepStatus.Cancelled) result.Cancelled = true;
                if (step.Status == DailyStepStatus.Failed) onFailed();   // 回報錯誤或丟例外都一樣：同一組後面的步驟略過
                result.Steps.Add(step);
            }

            await Step("全市場日線", false, "", () => twseFailed = true, async report =>
            {
                var r = await _market.SyncRecentAsync(new CallbackProgress<MarketDailySyncProgress>(p => report.Report($"{p.Message}（第 {p.Done}/{p.Total} 個平日）")), cancellationToken);
                var step = r.Error != null ? new DailyStepResult("全市場日線", DailyStepStatus.Failed, $"中斷：{r.Error}")
                    : r.Cancelled ? new DailyStepResult("全市場日線", DailyStepStatus.Cancelled, "已停止")
                    : new DailyStepResult("全市場日線", DailyStepStatus.Done, r.Requests == 0 ? "已是最新" : $"新抓到 {r.DaysWithData} 個交易日、寫入 {r.RowsWritten} 筆（請求 {r.Requests} 次）");
                return step;
            });

            await Step("三大法人", twseFailed, "證交所上一步出錯，略過 (同一個來源，多半是被封鎖，請稍後再試)", () => twseFailed = true, async report =>
            {
                var (from, to, clipped) = await InstitutionalRangeAsync();
                var r = await _institutional.SyncAsync(from, to, new CallbackProgress<InstitutionalSyncProgress>(p => report.Report($"{p.Message}（{p.Done}/{p.Total}）")), cancellationToken);
                string note = clipped ? $"；距上次超過 {InstitutionalMaxDays} 天，只補最近 {InstitutionalMaxDays} 天，更早的請用 FinMind 同步" : "";
                var step = r.Error != null ? new DailyStepResult("三大法人", DailyStepStatus.Failed, $"中斷：{r.Error}")
                    : r.Cancelled ? new DailyStepResult("三大法人", DailyStepStatus.Cancelled, "已停止")
                    : new DailyStepResult("三大法人", DailyStepStatus.Done, (r.Requests == 0 ? "已是最新" : $"新抓到 {r.DaysWithData} 個交易日、寫入 {r.RowsWritten} 筆（請求 {r.Requests} 次）") + note);
                return step;
            });

            // 全市場融資融券 (證交所＋櫃買中心，一天 2 個請求，取代 FinMind 逐檔下載)：與證交所同一組，上一步出錯就略過
            if (_margin != null)
            {
                await Step("融資融券", twseFailed, "證交所上一步出錯，略過 (同一個來源，多半是被封鎖，請稍後再試)", () => twseFailed = true, async report =>
                {
                    var r = await _margin.SyncRecentAsync(report, cancellationToken);
                    return r.Error != null ? new DailyStepResult("融資融券", DailyStepStatus.Failed, $"中斷：{r.Error}")
                        : r.Cancelled ? new DailyStepResult("融資融券", DailyStepStatus.Cancelled, "已停止")
                        : new DailyStepResult("融資融券", DailyStepStatus.Done, r.Requests == 0 ? "已是最新" : r.DaysWithData == 0 ? $"沒有新的交易日資料（請求 {r.Requests} 次）" : $"新抓到 {r.DaysWithData} 個交易日（到 {r.LastDate}）、寫入 {r.RowsWritten} 筆（請求 {r.Requests} 次）");
                });
            }

            // Yahoo 只有「被擋、連不上、請求過多」才讓同一組後面的步驟略過；單一代號查無資料不影響其他
            bool symbolMissing = false;
            DailyStepResult YahooStep(string name, MarketIndexSyncResult r) { symbolMissing = r.SymbolMissing; return ToStep(name, r); }
            void YahooFailed() { if (!symbolMissing) yahooFailed = true; symbolMissing = false; }

            await Step("加權指數", false, "", YahooFailed, async report =>
            {
                report.Report("更新加權指數日線 (歷史未補齊時一次下載 1997 年起)...");
                var step = YahooStep("加權指數", await _index.SyncTwiiAsync(cancellationToken));
                return step;
            });

            await Step("費半", yahooFailed, "Yahoo 上一步出錯，略過 (同一個來源，請稍後再試)", YahooFailed, async report =>
            {
                report.Report("更新費半日線 (歷史未補齊時一次下載 2020 年起)...");
                var step = YahooStep("費半", await _index.SyncSoxAsync(cancellationToken));
                return step;
            });

            // 給「給 LLM 分析」的大環境資料：櫃買指數來自櫃買中心 (Yahoo 的 ^TWOII 已下架)，自成一組，不影響也不受 Yahoo 影響
            await Step("櫃買指數", false, "", () => { }, async report =>
            {
                report.Report("更新櫃買指數 (櫃買中心開放資料，近期日收盤)...");
                return ToStep("櫃買指數", await _index.SyncOtcAsync(cancellationToken));
            });

            await Step("美元兌台幣", yahooFailed, "Yahoo 上一步出錯，略過 (同一個來源，請稍後再試)", YahooFailed, async report =>
            {
                report.Report("更新美元兌台幣日線 (歷史未補齊時一次下載 2020 年起)...");
                return YahooStep("美元兌台幣", await _index.SyncUsdTwdAsync(cancellationToken));
            });

            // Brent 原油期貨 (Yahoo BZ=F)：與加權指數、費半同一組；一次請求取回全部日線 (同日覆蓋)
            if (_oil != null)
            {
                await Step("Brent 原油", yahooFailed, "Yahoo 上一步出錯，略過 (同一個來源，請稍後再試)", () => yahooFailed = true, async report =>
                {
                    report.Report("更新 Brent 原油期貨 (BZ=F)...");
                    var r = await _oil.SyncAsync(cancellationToken);
                    return r.Error != null ? new DailyStepResult("Brent 原油", DailyStepStatus.Failed, r.Error)
                        : r.Cancelled ? new DailyStepResult("Brent 原油", DailyStepStatus.Cancelled, "已停止")
                        : new DailyStepResult("Brent 原油", DailyStepStatus.Done, $"寫入 {r.RowsWritten} 筆（{r.FirstDate} ~ {r.LastDate}）");
                });
            }

            // 集保股權分散表 (免費開放資料 CSV，全市場最新一週)：自成一組，失敗不影響其他步驟；資料日期沒有比資料庫新就不寫入 (每週公布一次)
            if (_tdcc != null)
            {
                await Step("集保股權分散", false, "", () => { }, async report =>
                {
                    report.Report("檢查集保結算所最新一週股權分散表...");
                    var r = await _tdcc.SyncAsync(cancellationToken);
                    return r.Error != null ? new DailyStepResult("集保股權分散", DailyStepStatus.Failed, r.Error)
                        : r.Cancelled ? new DailyStepResult("集保股權分散", DailyStepStatus.Cancelled, "已停止")
                        : new DailyStepResult("集保股權分散", DailyStepStatus.Done, r.AlreadyLatest ? $"已是最新（集保最新資料日期 {r.DataDate}）" : $"新的一週 {r.DataDate}，寫入 {r.RowsWritten} 筆");
                });
            }

            // 上市公司重大訊息 (證交所 OpenAPI 當日資料，除權息公告濾掉)：自成一組，失敗不影響其他步驟；每天跑才會累積歷史
            if (_announcements != null)
            {
                await Step("重大訊息", false, "", () => { }, async report =>
                {
                    report.Report("更新證交所當日重大訊息...");
                    var r = await _announcements.SyncTodayAsync(cancellationToken);
                    return r.Error != null ? new DailyStepResult("重大訊息", DailyStepStatus.Failed, r.Error)
                        : r.Cancelled ? new DailyStepResult("重大訊息", DailyStepStatus.Cancelled, "已停止")
                        : new DailyStepResult("重大訊息", DailyStepStatus.Done, $"當日 {r.Fetched} 則，濾掉除權息 {r.Filtered} 則，新增 {r.Inserted} 則");
                });
            }

            // FinMind 自成一組：補證交所全市場日線沒有的上櫃股票 (最近停止更新的股票)，失敗不影響其他步驟
            if (_otcPrice != null)
            {
                await Step("上櫃日線", finMindFailed, "", () => finMindFailed = true, async report =>
                {
                    var r = await _otcPrice.SyncStalledAsync(new CallbackProgress<FinMindPriceSyncProgress>(p => report.Report($"{p.Message}（{p.Done}/{p.Total}）")), cancellationToken);
                    return r.Error != null ? new DailyStepResult("上櫃日線", DailyStepStatus.Failed, $"中斷：{r.Error}")
                        : r.Cancelled ? new DailyStepResult("上櫃日線", DailyStepStatus.Cancelled, "已停止")
                        : new DailyStepResult("上櫃日線", DailyStepStatus.Done, r.Requests == 0 ? "沒有需要補的股票" : $"補了 {r.StocksDone - r.StocksWithoutData} 檔、寫入 {r.RowsWritten} 筆（請求 {r.Requests} 次）");
                });
            }

            // FinMind 財報與籌碼 (除權除息、月營收、資產負債表、現金流量表、本益比、股權分散表)：
            // 月資料每月、季資料每季只更新一次，其餘 7 天內同步過的略過；同一組，上櫃日線出錯 (多半是額度) 就略過
            if (_finMindData != null)
            {
                await Step("FinMind 財報與籌碼", finMindFailed, "FinMind 上一步出錯，略過 (同一個來源，多半是額度用完，請稍後再試)", () => finMindFailed = true, async report =>
                {
                    var r = await _finMindData.RunAsync(report, cancellationToken);
                    string detail = r.Details.Count == 0 ? "都已是最新（月資料每月、季資料每季只更新一次）" : string.Join("、", r.Details) + $"（請求 {r.Requests} 次）";
                    return r.Cancelled ? new DailyStepResult("FinMind 財報與籌碼", DailyStepStatus.Cancelled, "已停止（已完成的已存入，下次接著做）")
                        : r.Error != null ? new DailyStepResult("FinMind 財報與籌碼", DailyStepStatus.Failed, $"中斷：{r.Error}（已完成的已存入，下次接著做）；{detail}")
                        : new DailyStepResult("FinMind 財報與籌碼", DailyStepStatus.Done, detail);
                });
            }

            return result;
        }

        private static DailyStepResult ToStep(string name, MarketIndexSyncResult r) =>
            r.Error != null ? new DailyStepResult(name, DailyStepStatus.Failed, r.Error)
            : r.Cancelled ? new DailyStepResult(name, DailyStepStatus.Cancelled, "已停止")
            : new DailyStepResult(name, DailyStepStatus.Done, $"寫入 {r.RowsWritten} 筆（{r.FirstDate} ~ {r.LastDate}）");

        // 三大法人要補的範圍：最後一個有資料的日期 ~ 今天，最多往前 30 天；還沒有資料補最近 7 天
        private async Task<(DateTime From, DateTime To, bool Clipped)> InstitutionalRangeAsync()
        {
            var to = _now().Date;
            DateTime? last = null;
            try
            {
                var summary = await _institutionalRepository.GetSummaryAsync();
                if (summary.LastDate != null && DateTime.TryParse(summary.LastDate, out var d)) last = d;
            }
            catch (Exception) { /* 舊資料庫沒有這張表時當成沒有資料 */ }

            var earliest = to.AddDays(-InstitutionalMaxDays);
            var from = last ?? to.AddDays(-InstitutionalFallbackDays);
            bool clipped = last != null && last.Value < earliest;
            return (from < earliest ? earliest : from, to, clipped);
        }

        private sealed class CallbackProgress<T> : IProgress<T>
        {
            private readonly Action<T> _action;
            public CallbackProgress(Action<T> action) => _action = action;
            public void Report(T value) => _action(value);
        }
    }
}
