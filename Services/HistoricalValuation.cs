using System.Globalization;
using StockDashboard.Models.Entities;

namespace StockDashboard.Services
{
    /// <summary>
    /// 歷史本益比區間法：Days = 納入統計的交易日數 (FromDate~ToDate)；P75／P50／P25 = 歷史本益比的 75／50／25 分位 (倍)；
    /// TtmEps = 目前近四季 EPS 合計；High／Fair／Low = TtmEps × P75／P50／P25
    /// </summary>
    public record HistoricalPeRange(int Years, int Days, string FromDate, string ToDate, double P75, double P50, double P25,
        double TtmEps, double High, double Fair, double Low);

    /// <summary>
    /// 歷史殖利率區間法：Y25／Y50／Y75 = 歷史殖利率的 25／50／75 分位 (小數，0.05 = 5%)；AvgCash = 近 Years 年平均現金股利；
    /// High／Fair／Low = AvgCash ÷ Y25／Y50／Y75 (殖利率越低價位越高)
    /// </summary>
    public record HistoricalYieldRange(int Years, int Days, string FromDate, string ToDate, double Y25, double Y50, double Y75,
        double AvgCash, double High, double Fair, double Low);

    /// <summary>歷史本益比／殖利率區間估價 (純函式，不查資料庫)。收盤價一律用未還原的原始價。</summary>
    public static class HistoricalValuation
    {
        /// <summary>統計天數少於這個數字就不適用 (資料太少分位數沒有意義)</summary>
        public const int MinDays = 120;

        /// <summary>
        /// 單季 EPS 的「可採用日」：沒有各公司實際公布日，用法定申報期限 (Q1 5/15、Q2 8/14、Q3 11/14、Q4 隔年 3/31) 當日起才算已公布，
        /// 避免用到當時還沒公布的 EPS (實際公布通常更早，本益比會因此略為偏高一點)。
        /// </summary>
        public static string AvailableDate(int year, int quarter) => quarter switch
        {
            1 => $"{year}-05-15",
            2 => $"{year}-08-14",
            3 => $"{year}-11-14",
            _ => $"{year + 1}-03-31",
        };

        /// <summary>
        /// 歷史本益比區間：回看 years 年內每個交易日的本益比 = 收盤價 ÷ 當時已公布的近四季 EPS 合計 (四季連續且合計為正才算，虧損期間略過)，
        /// 取 75／50／25 分位，乘上目前 (資料最新一季為終點) 的近四季 EPS 合計。目前近四季 EPS 不適用或統計天數不足回傳 null。
        /// </summary>
        public static HistoricalPeRange? BuildPe(IEnumerable<StockEpsEntity> eps, IReadOnlyList<(string Date, double Close)> closes, int years)
        {
            if (PeValuation.Build(eps) is not { } now || closes.Count == 0) return null;

            var byQuarter = eps.GroupBy(e => e.Year * 4 + (e.Quarter - 1)).ToDictionary(g => g.Key, g => g.Last().Eps);
            // 每個季別 k (近四季 k-3~k 都有) 在 AvailableDate 起生效的近四季 EPS
            var ttmFrom = new List<(string From, double Ttm)>();
            foreach (int k in byQuarter.Keys.OrderBy(k => k))
            {
                var four = Enumerable.Range(0, 4).Select(i => k - i).ToList();
                if (!four.All(byQuarter.ContainsKey)) continue;
                double ttm = four.Sum(q => byQuarter[q]);
                ttmFrom.Add((AvailableDate(k / 4, k % 4 + 1), ttm));
            }

            var window = Window(closes, years);
            var pes = new List<double>();
            int idx = -1;
            foreach (var (date, close) in window.Rows)
            {
                // 生效日隨季別遞增，推進到「生效日 ≤ 當日」的最後一筆 (合計 ≤ 0 的當天略過，不回頭用更早的)
                while (idx + 1 < ttmFrom.Count && string.CompareOrdinal(ttmFrom[idx + 1].From, date) <= 0) idx++;
                if (idx >= 0 && ttmFrom[idx].Ttm > 0 && close > 0) pes.Add(close / ttmFrom[idx].Ttm);
            }
            if (pes.Count < MinDays) return null;

            pes.Sort();
            double p75 = Percentile(pes, 0.75), p50 = Percentile(pes, 0.50), p25 = Percentile(pes, 0.25);
            return new HistoricalPeRange(years, pes.Count, window.From, window.To, p75, p50, p25, now.TtmEps,
                Math.Round(now.TtmEps * p75, 2), Math.Round(now.TtmEps * p50, 2), Math.Round(now.TtmEps * p25, 2));
        }

        /// <summary>
        /// 歷史殖利率區間：回看 years 年內每個交易日的殖利率 = 近一年 (除息日在當日往前 365 天內) 現金股利合計 ÷ 當日收盤 (近一年沒有現金股利的日子略過)，
        /// 取 25／50／75 分位；估價 = 近 years 年平均現金股利 (同股利法 <see cref="DividendReport.BuildPriceRange"/>) ÷ 殖利率分位。沒有股利或統計天數不足回傳 null。
        /// </summary>
        public static HistoricalYieldRange? BuildYield(IEnumerable<StockDividendEntity> dividends, IReadOnlyList<(string Date, double Close)> closes, int years)
        {
            var list = dividends.ToList();
            var avg = DividendReport.BuildPriceRange(list, years);
            if (avg == null || avg.AvgCash <= 0 || closes.Count == 0) return null;

            // 現金股利的除息日 (沒有除息日的略過)，由舊到新
            var cash = list.Where(d => d.CashDividend > 0 && d.CashExDate.Length >= 10)
                .Select(d => (Date: DateTime.ParseExact(d.CashExDate[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture), d.CashDividend))
                .OrderBy(x => x.Date).ToList();

            var window = Window(closes, years);
            var yields = new List<double>();
            foreach (var (date, close) in window.Rows)
            {
                if (close <= 0) continue;
                var d = DateTime.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                double ttm = cash.Where(c => c.Date <= d && c.Date > d.AddDays(-365)).Sum(c => c.CashDividend);
                if (ttm > 0) yields.Add(ttm / close);
            }
            if (yields.Count < MinDays) return null;

            yields.Sort();
            double y25 = Percentile(yields, 0.25), y50 = Percentile(yields, 0.50), y75 = Percentile(yields, 0.75);
            return new HistoricalYieldRange(years, yields.Count, window.From, window.To, y25, y50, y75, avg.AvgCash,
                Math.Round(avg.AvgCash / y25, 2), Math.Round(avg.AvgCash / y50, 2), Math.Round(avg.AvgCash / y75, 2));
        }

        // 以最後一個交易日往前 years 年為統計範圍 (含起日)
        private static (List<(string Date, double Close)> Rows, string From, string To) Window(IReadOnlyList<(string Date, double Close)> closes, int years)
        {
            string to = closes.Max(c => c.Date)!;
            string from = DateTime.ParseExact(to[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture).AddYears(-years).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var rows = closes.Where(c => string.CompareOrdinal(c.Date, from) >= 0).OrderBy(c => c.Date, StringComparer.Ordinal).ToList();
            return (rows, from, to);
        }

        /// <summary>線性內插分位數 (同 Excel PERCENTILE.INC)；sorted 必須由小到大且不為空</summary>
        public static double Percentile(IReadOnlyList<double> sorted, double p)
        {
            double pos = (sorted.Count - 1) * p;
            int lo = (int)Math.Floor(pos), hi = (int)Math.Ceiling(pos);
            return sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo);
        }
    }
}
