using System.Globalization;
using StockDashboard.Models;
using StockDashboard.Models.Backtest;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    /// <summary>潛力回測的「報酬」要用潛力掃描哪一欄：N 年平均現金股利報酬 (預計報酬)，或近四季估算報酬</summary>
    public enum ValueReturnMode { AvgDividend, EstimatedTtm }

    /// <summary>
    /// 潛力回測設定 (使用者指定)：每年 Q4 固定進場；買進倍數／賣出倍數／N 年平均同潛力掃描；
    /// 預估除息前 EarlyDays 天收盤賣出；報酬算法；本益比 PeMin ≤ PE ≤ PeMax；MinReturnPct ≤ 報酬 ≤ MaxReturnPct。null = 不限。
    /// </summary>
    public class ValueBacktestOptions
    {
        public double BuyMultiple { get; set; } = 22;
        public double SellMultiple { get; set; } = 30;
        public int Years { get; set; } = ValueScanner.AvgYears;
        public int EarlyDays { get; set; } = 5;
        public ValueReturnMode ReturnMode { get; set; } = ValueReturnMode.AvgDividend;
        public double? PeMin { get; set; }
        public double? PeMax { get; set; }
        public double? MinReturnPct { get; set; }
        public double? MaxReturnPct { get; set; }
        /// <summary>訊號日 (Q4 進場日) 的範圍 yyyy-MM-dd；null = 不限</summary>
        public string? DateFrom { get; set; }
        public string? DateTo { get; set; }
    }

    public interface IValueBacktestService
    {
        /// <param name="industryCode">"all" = 全部、產業代碼、空白 = 用 customIds (同潛力掃描)</param>
        Task<BacktestResult> RunAsync(string industryCode, string customIds, ValueBacktestOptions options, BacktestRules rules);
    }

    /// <summary>潛力掃描的回測：載入 EPS、股利、日線 (原始價)，逐檔交給 <see cref="ValueBacktest"/> 模擬，再用回測共用的統計與資金模擬。</summary>
    public class ValueBacktestService : IValueBacktestService
    {
        private readonly IValueScanService _scan;
        private readonly IStockEpsRepository _eps;
        private readonly IStockDividendRepository _dividends;
        private readonly IStockPriceRepository _prices;
        private readonly IStockNameRepository _names;

        public ValueBacktestService(IValueScanService scan, IStockEpsRepository eps, IStockDividendRepository dividends, IStockPriceRepository prices, IStockNameRepository names)
        {
            _scan = scan;
            _eps = eps;
            _dividends = dividends;
            _prices = prices;
            _names = names;
        }

        public async Task<BacktestResult> RunAsync(string industryCode, string customIds, ValueBacktestOptions options, BacktestRules rules)
        {
            var ids = await _scan.ResolveIdsAsync(industryCode, customIds);
            var idSet = ids.ToHashSet(StringComparer.Ordinal);
            var eps = (await _eps.GetAllAsync()).Where(e => idSet.Contains(e.StockId)).GroupBy(e => e.StockId).ToDictionary(g => g.Key, g => g.ToList());
            var dividends = (await _dividends.GetAllAsync()).Where(d => idSet.Contains(d.StockId)).GroupBy(d => d.StockId).ToDictionary(g => g.Key, g => g.ToList());
            var names = await _names.GetStockNamesOrEmptyAsync(eps.Keys);

            var result = new BacktestResult { SourceText = SourceText(options), Adjusted = "原始價" };
            var candlesByStock = new Dictionary<string, List<StockDataPoint>>();
            foreach (string id in ids)
            {
                // 沒有 EPS 或股利的股票不可能有訊號，不必讀日線
                if (!eps.TryGetValue(id, out var e) || !dividends.TryGetValue(id, out var d)) continue;
                var candles = (await _prices.GetAllCandlesAsync(id)).ToList();
                if (candles.Count == 0) { result.StocksWithoutData.Add(id); continue; }
                candlesByStock[id] = candles;
                foreach (var trade in ValueBacktest.Simulate(id, candles, e, d, options, rules))
                {
                    trade.StockName = names.TryGetValue(id, out var n) ? n : null;
                    result.Trades.Add(trade);
                }
            }
            result.SignalCount = result.Trades.Count;
            return BacktestService.Finish(result, candlesByStock, rules);
        }

        private static string SourceText(ValueBacktestOptions o) =>
            $"潛力掃描 Q4 進場（買 ≤ {o.BuyMultiple:0.##} 倍、賣 ≥ {o.SellMultiple:0.##} 倍、{o.Years} 年平均、預估除息前 {o.EarlyDays} 天賣出）";
    }

    /// <summary>潛力回測的單檔模擬 (純函式，不查資料庫)。價格一律用未還原的原始日線。</summary>
    public static class ValueBacktest
    {
        public const string Name = "潛力掃描";

        /// <summary>
        /// Q4 進場日 = 當年 11/15 (含) 之後第一個交易日。台灣公開發行公司第三季財報申報期限是 11/14 (季底後 45 天)，
        /// 所以這天起 Q3 EPS 一定已公布，「近四季 EPS = 前一年 Q4 + 今年 Q1~Q3」才不會偷看未來。
        /// </summary>
        public const string EntryMonthDay = "11-15";

        /// <summary>進場日 (訊號日) 當下已公布的 EPS：今年 Q1~Q3 與更早 (今年 Q4 要到隔年才公布)</summary>
        public static List<StockEpsEntity> VisibleEps(IEnumerable<StockEpsEntity> eps, int year) =>
            eps.Where(e => e.Year < year || (e.Year == year && e.Quarter <= 3)).ToList();

        /// <summary>
        /// 進場日當下已知的股利政策：所屬年度 ≤ 去年 (去年的盈餘分派在今年 3 月前就決議)。
        /// 今年所屬的季配股利 (如今年 Q1 在 5 月決議的) 在 Q4 進場時雖可能已公告，但最後一季尚未到齊，為了「年度完整」一律不用。
        /// </summary>
        public static List<StockDividendEntity> VisibleDividends(IEnumerable<StockDividendEntity> dividends, int year) =>
            dividends.Where(d => DividendReport.ParsePeriod(d.Period) is { } p && p.Year <= year - 1).ToList();

        /// <summary>
        /// 預估下一次除息日：進場日前一年內 (含進場日) 已發生的現金除息日各加一年，取最早的 (一定在進場日之後)。
        /// 只用「已發生」的除息日，不看未來；找不到 (一年內沒除過息) 回傳 null。
        /// </summary>
        public static DateTime? EstimateNextExDate(IEnumerable<StockDividendEntity> dividends, string signalDate)
        {
            var signal = DateTime.ParseExact(signalDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            DateTime? best = null;
            foreach (var d in dividends)
            {
                if (d.CashDividend <= 0 || d.CashExDate.Length < 10) continue;
                if (!DateTime.TryParseExact(d.CashExDate[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var ex)) continue;
                if (ex > signal || ex <= signal.AddYears(-1)) continue;
                var next = ex.AddYears(1);
                if (best == null || next < best) best = next;
            }
            return best;
        }

        /// <summary>
        /// 逐年模擬一檔股票 (每年最多一筆)：
        /// 1. 訊號日 = Q4 進場日 (見 <see cref="EntryMonthDay"/>)，收盤後用「當時已公布」的 EPS／股利交給 <see cref="ValueScanner.Build"/> 算潛力掃描的一列。
        /// 2. 進場條件：收盤 ≤ 買進倍數價、本益比在範圍內、報酬 (依報酬算法) &gt; 門檻；符合 → 隔天開盤買。
        /// 3. 出場：持有期間收盤 ≥ 賣出倍數價 → 隔天開盤賣；否則預估除息日前 EarlyDays 天 (含) 以前最後一個交易日收盤賣出；資料用完還沒到 → 未平倉。
        ///    預估除息日只由進場日前的歷史除息日推得；若實際除息日落在持有期間，賣出金額加上該次現金股利 (已實現的現金)。
        /// </summary>
        public static List<BacktestTrade> Simulate(string stockId, IReadOnlyList<StockDataPoint> candles, IReadOnlyList<StockEpsEntity> eps,
            IReadOnlyList<StockDividendEntity> dividends, ValueBacktestOptions opt, BacktestRules rules)
        {
            var trades = new List<BacktestTrade>();
            if (candles.Count == 0 || eps.Count == 0 || dividends.Count == 0) return trades;
            int firstYear = int.Parse(candles[0].Date[..4]), lastYear = int.Parse(candles[^1].Date[..4]);
            var scanOptions = new ValueScanOptions(opt.BuyMultiple, opt.SellMultiple, opt.Years);

            for (int year = firstYear; year <= lastYear; year++)
            {
                string entryFrom = $"{year}-{EntryMonthDay}";
                int signal = FirstIndexOnOrAfter(candles, entryFrom);
                if (signal < 0 || candles[signal].Date[..4] != year.ToString(CultureInfo.InvariantCulture)) continue;
                string signalDate = candles[signal].Date;
                if (opt.DateFrom != null && string.CompareOrdinal(signalDate, opt.DateFrom) < 0) continue;
                if (opt.DateTo != null && string.CompareOrdinal(signalDate, opt.DateTo) > 0) continue;

                var (row, _) = ValueScanner.Build(stockId, null, VisibleEps(eps, year), VisibleDividends(dividends, year), candles[signal].Close, signalDate, scanOptions);
                if (row == null || !row.Cheap) continue;
                if (opt.PeMin != null || opt.PeMax != null)
                {
                    if (row.Pe is not double pe) continue;
                    if (opt.PeMin != null && pe < opt.PeMin) continue;
                    if (opt.PeMax != null && pe > opt.PeMax) continue;
                }
                double? ret = opt.ReturnMode == ValueReturnMode.AvgDividend ? row.ExpectedReturnPct : row.EstReturnPct;
                if (ret == null) continue;
                if (opt.MinReturnPct != null && ret < opt.MinReturnPct) continue;
                if (opt.MaxReturnPct != null && ret > opt.MaxReturnPct) continue;

                if (EstimateNextExDate(dividends, signalDate) is not { } estEx) continue;
                string sellBy = estEx.AddDays(-opt.EarlyDays).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                // 預估賣出日在資料範圍之外 = 還沒到，持有到資料結束 (未平倉)
                int sellIdx = string.CompareOrdinal(sellBy, candles[^1].Date) > 0 ? -1 : LastIndexOnOrBefore(candles, sellBy);
                int entry = signal + 1;
                if (entry >= candles.Count || candles[entry].Open <= 0) continue;
                if (sellIdx >= 0 && sellIdx <= entry) continue;   // 預估賣出日離進場太近 (進場隔天以前)，不做

                trades.Add(Exit(stockId, candles, dividends, signal, entry, sellIdx, row, ret.Value, rules));
            }
            return trades;
        }

        private static BacktestTrade Exit(string stockId, IReadOnlyList<StockDataPoint> candles, IReadOnlyList<StockDividendEntity> dividends,
            int signal, int entry, int sellIdx, ValueScanRow row, double returnPct, BacktestRules rules)
        {
            int lastScan = sellIdx >= 0 ? sellIdx : candles.Count - 1;   // 這天以前 (不含) 檢查收盤是否達賣出價
            int exit = lastScan;
            double exitPrice = candles[lastScan].Close;
            var reason = sellIdx >= 0 ? ExitReason.BeforeExDividend : ExitReason.Open;
            for (int d = entry; d < lastScan; d++)
            {
                if (candles[d].Close < row.SellPrice) continue;
                exit = d + 1;
                exitPrice = candles[exit].Open;
                reason = ExitReason.PriceTarget;
                break;
            }

            // 持有期間 (進場日之後、出場日當天或之前) 實際除息的現金股利，算進賣出金額
            string entryDate = candles[entry].Date, exitDate = candles[exit].Date;
            exitPrice += dividends.Where(x => x.CashDividend > 0 && x.CashExDate.Length >= 10
                && string.CompareOrdinal(x.CashExDate[..10], entryDate) > 0 && string.CompareOrdinal(x.CashExDate[..10], exitDate) <= 0).Sum(x => x.CashDividend);

            var trade = BacktestService.BuildTrade(stockId, candles, signal, entry, candles[entry].Open, exit, exitPrice, reason, rules);
            trade.PatternName = $"{Name}（預計 {returnPct:+0;-0}%｜PE {(row.Pe is double pe ? pe.ToString("0.0", CultureInfo.InvariantCulture) : "-")}）";
            trade.Strength = returnPct;   // 資金模擬同日訊號太多時依這個值由高到低先買 = 所選報酬算法的報酬 % (不設上限，才不會多檔同分又退回依代號排序)
            return trade;
        }

        private static int FirstIndexOnOrAfter(IReadOnlyList<StockDataPoint> candles, string date)
        {
            int lo = 0, hi = candles.Count - 1, ans = -1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (string.CompareOrdinal(candles[mid].Date, date) >= 0) { ans = mid; hi = mid - 1; } else lo = mid + 1;
            }
            return ans;
        }

        private static int LastIndexOnOrBefore(IReadOnlyList<StockDataPoint> candles, string date)
        {
            int lo = 0, hi = candles.Count - 1, ans = -1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (string.CompareOrdinal(candles[mid].Date, date) <= 0) { ans = mid; lo = mid + 1; } else hi = mid - 1;
            }
            return ans;
        }
    }
}
