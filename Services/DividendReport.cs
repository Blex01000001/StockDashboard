using System.Text.RegularExpressions;
using StockDashboard.Models.Entities;

namespace StockDashboard.Services
{
    /// <summary>
    /// 歷史表的一行 (年度合計或單季)：Label = "2024" 或 "Q4"；ExDate／PreClose 只有單季有 (除息日與前一交易日收盤，hover 說明用)；
    /// Eps 沒有 EPS 資料為 null；PayoutPct = 現金股利 ÷ EPS (%)；Yield = 殖利率 (小數，0.012 = 1.2%；除息前收盤不明為 null)
    /// </summary>
    public record DividendLine(string Label, string? ExDate, double? PreClose, double? Eps, double Cash, double Stock, double? PayoutPct, double? Yield);

    /// <summary>歷史表的一年：Quarterly = 有依季別發放 (季配，可展開 Quarters，由 Q4 到 Q1)；否則 (年配、半年配) 只有合計</summary>
    public record DividendYearRow(int Year, bool Quarterly, DividendLine Total, IReadOnlyList<DividendLine> Quarters);

    /// <summary>
    /// 股利法估價區間：AvgCash = 近 Years 年 (所屬年度 FirstYear~LastYear) 的平均年現金股利 (元／股)；
    /// High／Fair／Low = AvgCash × 32／20／16 (等於殖利率 3.125%／5%／6.25% 的價位)
    /// </summary>
    public record DividendPriceRange(int Years, int FirstYear, int LastYear, double AvgCash, double High, double Fair, double Low);

    /// <summary>K 線上的除權息標記：Date = 對齊到圖上那根 K 棒的日期；Cash／Stock = 該根 K 棒內除息／除權的金額 (元／股)</summary>
    public record DividendMarker(string Date, double Cash, double Stock);

    /// <summary>
    /// 個股除權息資訊的計算 (純函式，不查資料庫)：
    /// - 歷史表：每次股利依「股利所屬期間」(如 111年第3季，民國年轉西元) 歸到該年，有「第N季」的可展開成單季 (Q4→Q1)；
    ///   沒有「第N季」的 (年配、半年配) 只計入該年合計。
    /// - 現金配發率 = 現金股利 ÷ EPS (單季對單季 EPS、全年對四季 EPS 合計)，沒有 EPS 資料為 null。
    /// - 殖利率：現金股利 ÷ 該次除息日的前一交易日收盤 (StockExRightEvent.PreClose，原始價)；找不到對應的除息事件為 null。
    ///   全年合計的殖利率 = 各次殖利率加總，任何一次現金股利算不出殖利率時合計也是 null (不低估)。
    /// </summary>
    public static class DividendReport
    {
        private static readonly Regex PeriodPattern = new(@"^\s*(\d+)\s*年(?:\s*第\s*([1-4])\s*季)?", RegexOptions.Compiled);

        /// <summary>解析「111年第3季」→ (2022, 3)；「111年」→ (2022, null)；無法解析 → null</summary>
        public static (int Year, int? Quarter)? ParsePeriod(string period)
        {
            var m = PeriodPattern.Match(period ?? "");
            if (!m.Success) return null;
            int year = int.Parse(m.Groups[1].Value) + 1911;
            return (year, m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : null);
        }

        /// <param name="eps">單季 EPS (key = 西元年、季別)；沒有資料可傳 null (EPS 與配發率顯示「—」)</param>
        /// <returns>由新到舊的年度列</returns>
        public static List<DividendYearRow> BuildTable(IEnumerable<StockDividendEntity> dividends, IEnumerable<StockCorporateActionEntity> exEvents,
            IReadOnlyDictionary<(int Year, int Quarter), double>? eps = null)
        {
            var preClose = exEvents.GroupBy(e => e.ExDate).ToDictionary(g => g.Key, g => g.Last().PreClose);
            var parsed = dividends
                .Select(d => (Dividend: d, Period: ParsePeriod(d.Period)))
                .Where(x => x.Period != null)
                .Select(x => (x.Dividend, Year: x.Period!.Value.Year, Quarter: x.Period.Value.Quarter))
                .ToList();

            return parsed.GroupBy(x => x.Year).OrderByDescending(g => g.Key).Select(g =>
            {
                var quarters = new List<DividendLine>();
                for (int q = 4; q >= 1; q--)
                {
                    var items = g.Where(x => x.Quarter == q).Select(x => x.Dividend).ToList();
                    if (items.Count == 0) continue;
                    double? qEps = eps != null && eps.TryGetValue((g.Key, q), out double v) ? v : null;
                    quarters.Add(Line($"Q{q}", items, preClose, qEps, withDetail: true));
                }
                // 全年 EPS：四季都有資料才算 (缺季會低估)
                double? yearEps = eps != null && Enumerable.Range(1, 4).All(q => eps.ContainsKey((g.Key, q))) ? Enumerable.Range(1, 4).Sum(q => eps[(g.Key, q)]) : null;
                var total = Line(g.Key.ToString(), g.Select(x => x.Dividend).ToList(), preClose, yearEps, withDetail: false);
                return new DividendYearRow(g.Key, quarters.Count > 0, total, quarters);
            }).ToList();
        }

        private static DividendLine Line(string label, List<StockDividendEntity> items, Dictionary<string, double> preClose, double? eps, bool withDetail)
        {
            double cash = items.Sum(d => d.CashDividend), stock = items.Sum(d => d.StockDividend);
            double? yield = 0;
            foreach (var d in items.Where(d => d.CashDividend > 0))
            {
                if (!preClose.TryGetValue(d.CashExDate, out double pre) || pre <= 0) { yield = null; break; }
                yield += d.CashDividend / pre;
            }
            if (cash <= 0) yield = null;

            string? exDate = null; double? pre0 = null;
            if (withDetail)
            {
                exDate = items.Select(d => d.CashExDate).Where(d => !string.IsNullOrEmpty(d)).OrderBy(d => d, StringComparer.Ordinal).LastOrDefault();
                if (exDate != null && preClose.TryGetValue(exDate, out double p)) pre0 = p;
            }
            double? payout = eps is > 0 && cash > 0 ? cash / eps * 100 : null;
            return new DividendLine(label, exDate, pre0, eps, cash, stock, payout, yield);
        }

        public const double HighMultiple = 32, FairMultiple = 20, LowMultiple = 16;

        /// <summary>
        /// 股利法估價：取最近 years 個「有股利的所屬年度」，每年現金股利加總後平均，再乘 32 (高價)、20 (合理價)、16 (低價)。
        /// 最新那一年若是季配但還沒配滿四季 (尚未發完) 就不計入，避免拉低平均；只有股票股利的年度現金股利為 0，仍計入。
        /// 沒有任何可用年度回傳 null；不足 years 年時用現有的年數 (Years 欄位會告知)。
        /// </summary>
        public static DividendPriceRange? BuildPriceRange(IEnumerable<StockDividendEntity> dividends, int years = 5)
        {
            var parsed = dividends
                .Select(d => (Dividend: d, Period: ParsePeriod(d.Period)))
                .Where(x => x.Period != null)
                .Select(x => (x.Dividend, Year: x.Period!.Value.Year, Quarter: x.Period.Value.Quarter))
                .ToList();
            var perYear = parsed.GroupBy(x => x.Year).OrderByDescending(g => g.Key)
                .Select(g => (Year: g.Key, Cash: g.Sum(x => x.Dividend.CashDividend),
                              Incomplete: g.Any(x => x.Quarter != null) && g.Where(x => x.Quarter != null).Select(x => x.Quarter).Distinct().Count() < 4))
                .ToList();
            if (perYear.Count > 0 && perYear[0].Incomplete) perYear.RemoveAt(0);   // 最新一年還沒配完
            var used = perYear.Take(years).ToList();
            if (used.Count == 0) return null;

            double avg = used.Average(y => y.Cash);
            return new DividendPriceRange(used.Count, used.Min(y => y.Year), used.Max(y => y.Year), avg,
                Math.Round(avg * HighMultiple, 2), Math.Round(avg * FairMultiple, 2), Math.Round(avg * LowMultiple, 2));
        }

        /// <summary>
        /// K 線標記：每個除息日／除權日對到圖上的 K 棒 (日線 = 同一天；月線、年線 = 同一個月／年那一根)，同一根的合併。
        /// 不在 candleDates 內的 (早於顯示範圍、非交易日) 略過。
        /// </summary>
        public static List<DividendMarker> BuildMarkers(IEnumerable<StockDividendEntity> dividends, IReadOnlyList<string> candleDates, ChartPeriod period)
        {
            var dateByKey = new Dictionary<string, string>();
            foreach (var d in candleDates) dateByKey[PeriodAggregator.KeyOf(d, period)] = d;

            var byDate = new SortedDictionary<string, (double Cash, double Stock)>(StringComparer.Ordinal);
            void Add(string exDate, double cash, double stock)
            {
                if (string.IsNullOrEmpty(exDate) || (cash <= 0 && stock <= 0)) return;
                if (exDate.Length < 10 || !dateByKey.TryGetValue(PeriodAggregator.KeyOf(exDate, period), out var date)) return;
                byDate.TryGetValue(date, out var cur);
                byDate[date] = (cur.Cash + cash, cur.Stock + stock);
            }
            foreach (var d in dividends)
            {
                Add(d.CashExDate, d.CashDividend, 0);
                Add(d.StockExDate, 0, d.StockDividend);
            }
            return byDate.Select(kv => new DividendMarker(kv.Key, kv.Value.Cash, kv.Value.Stock)).ToList();
        }
    }
}
