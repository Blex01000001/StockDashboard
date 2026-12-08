using System.Globalization;
using StockDashboard.Models;
using StockDashboard.Models.Backtest;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    /// <summary>
    /// 股利套利回測設定 (使用者指定)：每年 1~3 月，收盤價 ≤ 平均現金股利 × BuyMultiple 就買、≥ × SellMultiple 就賣；
    /// 預估除息日 (去年除息日的月日) 前 EarlyDays 天一定賣出，除息後當年不再買賣；只做年配股票。
    /// </summary>
    public class DividendArbitrageOptions
    {
        public double BuyMultiple { get; set; } = 22;
        public double SellMultiple { get; set; } = 30;
        public int EarlyDays { get; set; } = 5;
        public int LookbackYears { get; set; } = 5;
        public int MinYears { get; set; } = 3;
        public int LastMonth { get; set; } = 3;
    }

    public interface IDividendArbitrageService
    {
        /// <summary>股利套利回測：股票範圍、日期範圍、券商折扣、資金模擬、樣本切分沿用回測頁的設定，進出場規則用 options (價格一律用未還原的原始價)。</summary>
        Task<BacktestResult> RunAsync(ScanRequest request, BacktestRules rules, DividendArbitrageOptions options);
    }

    public class DividendArbitrageService : IDividendArbitrageService
    {
        private readonly IStockPriceRepository _prices;
        private readonly IStockDividendRepository _dividends;
        private readonly IStockNameRepository _names;

        public DividendArbitrageService(IStockPriceRepository prices, IStockDividendRepository dividends, IStockNameRepository names)
        {
            _prices = prices;
            _dividends = dividends;
            _names = names;
        }

        public async Task<BacktestResult> RunAsync(ScanRequest request, BacktestRules rules, DividendArbitrageOptions options)
        {
            var result = new BacktestResult { SourceText = $"股利套利（≤ {options.BuyMultiple:0.##} 倍買、≥ {options.SellMultiple:0.##} 倍賣，預估除息前 {options.EarlyDays} 天賣出）", Adjusted = "原始價" };
            var ids = request.StockIds.Distinct().ToList();
            var names = await _names.GetStockNamesOrEmptyAsync(ids);
            var candlesByStock = new Dictionary<string, List<StockDataPoint>>();
            foreach (string id in ids)
            {
                var candles = (await _prices.GetAllCandlesAsync(id)).ToList();
                if (candles.Count == 0) { result.StocksWithoutData.Add(id); continue; }
                candlesByStock[id] = candles;

                var dividends = (await _dividends.GetByStockIdAsync(id)).ToList();
                foreach (var trade in DividendArbitrage.Simulate(id, candles, dividends, options, rules, request.DateFrom, request.DateTo, request.RecentDays))
                {
                    trade.StockName = names.TryGetValue(id, out var n) ? n : null;
                    result.Trades.Add(trade);
                }
            }
            result.SignalCount = result.Trades.Count;
            return BacktestService.Finish(result, candlesByStock, rules);
        }
    }

    /// <summary>股利套利的單檔模擬 (純函式，不查資料庫)。</summary>
    public static class DividendArbitrage
    {
        public const string Name = "股利套利";
        public const string NameHeldThroughEx = "股利套利（持有過除息）";

        /// <summary>
        /// 逐年 (只看 1 ~ LastMonth 月) 模擬一檔股票，每年最多一筆交易：
        /// - 平均股利：進場前最近 LookbackYears 個「除息年度」(以除息日所在年分組) 的現金股利平均，至少 MinYears 年；只做年配 (這些年度每年恰一次除息、期間沒有「第N季」)。
        /// - 買進：某日收盤 ≤ 平均 × BuyMultiple → 隔天開盤買 (今年的除息日已過就不買)。
        /// - 賣出：收盤 ≥ 平均 × SellMultiple → 隔天開盤賣；或預估除息日 (去年除息日的月日) 前 EarlyDays 天 (含) 以前最後一個交易日收盤強制賣出。
        /// - 真實除息日只用來判斷「今年是否已除息」(只用已發生的事實) 與持有過除息時補上現金股利 (預估日猜早了的情況，PatternName 會標示)。
        /// 價格要傳未還原的原始日線。
        /// </summary>
        public static List<BacktestTrade> Simulate(string stockId, IReadOnlyList<StockDataPoint> candles, IReadOnlyList<StockDividendEntity> dividends,
            DividendArbitrageOptions opt, BacktestRules rules, string? dateFrom = null, string? dateTo = null, int? recentDays = null)
        {
            var trades = new List<BacktestTrade>();
            var cash = dividends.Where(d => d.CashDividend > 0 && d.CashExDate.Length >= 10)
                .Select(d => (Date: d.CashExDate[..10], d.CashDividend, Quarterly: DividendReport.ParsePeriod(d.Period) is { Quarter: not null }))
                .OrderBy(d => d.Date, StringComparer.Ordinal).ToList();
            if (cash.Count == 0 || candles.Count == 0) return trades;

            string? recentFrom = recentDays is > 0 && candles.Count > 0 ? candles[Math.Max(0, candles.Count - recentDays.Value)].Date : null;
            int firstYear = int.Parse(candles[0].Date[..4]), lastYear = int.Parse(candles[^1].Date[..4]);

            for (int year = firstYear; year <= lastYear; year++)
            {
                // 回看年度的現金股利 (除息日所在年)：必須都是年配
                var past = cash.Where(d => int.Parse(d.Date[..4]) is int y && y < year && y >= year - opt.LookbackYears).ToList();
                var perYear = past.GroupBy(d => int.Parse(d.Date[..4])).ToDictionary(g => g.Key, g => g.ToList());
                if (perYear.Count < opt.MinYears || !perYear.ContainsKey(year - 1)) continue;
                if (past.Any(d => d.Quarterly) || perYear.Values.Any(v => v.Count != 1)) continue;
                double avg = perYear.Values.Average(v => v.Sum(d => d.CashDividend));

                // 預估除息日 = 去年除息日的月日；強制賣出日 = 預估日前 EarlyDays 天 (含) 以前最後一個交易日
                var lastEx = DateTime.ParseExact(perYear[year - 1][0].Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                var est = new DateTime(year, lastEx.Month, Math.Min(lastEx.Day, DateTime.DaysInMonth(year, lastEx.Month)));
                string sellBy = est.AddDays(-opt.EarlyDays).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                int sellIdx = LastIndexOnOrBefore(candles, sellBy);
                if (sellIdx < 0 || candles[sellIdx].Date[..4] != year.ToString(CultureInfo.InvariantCulture)) continue;

                // 今年實際除息日 (只在「已發生」時使用)
                var actual = cash.FirstOrDefault(d => d.Date.StartsWith(year.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
                string? actualEx = actual.Date;

                double buyAt = avg * opt.BuyMultiple, sellAt = avg * opt.SellMultiple;
                string yearStart = $"{year}-01-01", windowEnd = $"{year}-{opt.LastMonth:00}-31";
                for (int i = 0; i < candles.Count - 1; i++)
                {
                    string date = candles[i].Date;
                    if (string.CompareOrdinal(date, yearStart) < 0) continue;
                    if (string.CompareOrdinal(date, windowEnd) > 0) break;
                    if (dateFrom != null && string.CompareOrdinal(date, dateFrom) < 0) continue;
                    if (dateTo != null && string.CompareOrdinal(date, dateTo) > 0) break;
                    if (recentFrom != null && string.CompareOrdinal(date, recentFrom) < 0) continue;
                    if (candles[i].Close <= 0 || candles[i].Close > buyAt) continue;

                    int entry = i + 1;
                    if (entry >= sellIdx || candles[entry].Open <= 0) break;                // 買進日要在強制賣出日之前
                    if (actualEx != null && string.CompareOrdinal(actualEx, candles[entry].Date) <= 0) break;   // 今年已除息：不再買賣

                    trades.Add(Exit(stockId, candles, i, entry, sellIdx, sellAt, actualEx, actual.CashDividend, rules, buyAt));
                    break;   // 每年最多一筆
                }
            }
            return trades;
        }

        private static BacktestTrade Exit(string stockId, IReadOnlyList<StockDataPoint> candles, int signal, int entry, int sellIdx, double sellAt,
            string? actualEx, double dividend, BacktestRules rules, double buyAt)
        {
            double entryPrice = candles[entry].Open;
            int exit = sellIdx;
            double exitPrice = candles[sellIdx].Close;
            var reason = ExitReason.BeforeExDividend;
            for (int d = entry; d < sellIdx; d++)
            {
                if (candles[d].Close < sellAt) continue;
                exit = d + 1;
                exitPrice = candles[exit].Open;
                reason = ExitReason.PriceTarget;
                break;
            }
            // 預估日猜早了：實際除息日落在持有期間內 (進場之後、賣出當日或之前) → 領到現金股利，算進賣出金額
            bool heldThroughEx = actualEx != null && string.CompareOrdinal(actualEx, candles[entry].Date) > 0 && string.CompareOrdinal(actualEx, candles[exit].Date) <= 0;
            if (heldThroughEx) exitPrice += dividend;

            var trade = BacktestService.BuildTrade(stockId, candles, signal, entry, entryPrice, exit, exitPrice, reason, rules);
            trade.PatternName = heldThroughEx ? NameHeldThroughEx : Name;
            trade.Strength = Math.Clamp((buyAt - candles[signal].Close) / buyAt, 0, 1);   // 越便宜 (離買進價越遠) 越優先 (資金模擬同日多檔時)
            return trade;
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
