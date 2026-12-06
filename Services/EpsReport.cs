using StockDashboard.Models.Entities;

namespace StockDashboard.Services
{
    /// <summary>
    /// 盈餘表的一列 (一季)：Eps = 單季 EPS；Cumulative = 當年累計 EPS (Q1 到本季加總，前面有缺季為 null)；
    /// YoyPct = 單季 EPS 對去年同季的年增率 (%，去年同季沒有或為 0 為 null)
    /// </summary>
    public record EpsRow(int Year, int Quarter, double Eps, double? Cumulative, double? YoyPct);

    /// <summary>
    /// 盈餘表的一年 (一年一組，同一年的四季與全年一眼看完)：Quarters[0..3] = Q1~Q4 (該季沒有資料為 null)；
    /// YearEps = 全年 EPS (四季都有才算，缺季為 null)；YearYoyPct = 全年 EPS 對去年全年的年增率 (%，去年沒有四季或為 0 為 null)
    /// </summary>
    public record EpsYearRow(int Year, EpsRow?[] Quarters, double? YearEps, double? YearYoyPct);

    /// <summary>盈餘表年度格的小標籤：Tone = cyan (累計中)、up (轉虧為盈)、down (全年虧損)、muted (其他)</summary>
    public record EpsYearBadge(string Text, string Tone);

    /// <summary>盈餘 (單季 EPS) 的計算 (純函式，不查資料庫)。</summary>
    public static class EpsReport
    {
        /// <summary>
        /// 由新到舊的單季列。年增率 = (本季 − 去年同季) ÷ |去年同季| × 100：
        /// 分母取絕對值，去年虧損 (負值) 時「轉盈」也是正成長、「虧更多」才是負成長。
        /// </summary>
        public static List<EpsRow> Build(IEnumerable<StockEpsEntity> eps)
        {
            var byQuarter = eps.GroupBy(e => (e.Year, e.Quarter)).ToDictionary(g => g.Key, g => g.Last().Eps);
            var rows = new List<EpsRow>();
            foreach (var ((year, quarter), value) in byQuarter.OrderByDescending(kv => kv.Key.Year).ThenByDescending(kv => kv.Key.Quarter))
            {
                double? cumulative = Enumerable.Range(1, quarter).All(q => byQuarter.ContainsKey((year, q)))
                    ? Enumerable.Range(1, quarter).Sum(q => byQuarter[(year, q)]) : null;
                double? yoy = byQuarter.TryGetValue((year - 1, quarter), out double prev) && prev != 0 ? (value - prev) / Math.Abs(prev) * 100 : null;
                rows.Add(new EpsRow(year, quarter, value, cumulative, yoy));
            }
            return rows;
        }

        /// <summary>由新到舊的年度列 (每年一列，含 Q1~Q4 各季的單季 EPS、累計 EPS、年增率，以及全年 EPS 與全年年增率)</summary>
        public static List<EpsYearRow> BuildYears(IEnumerable<StockEpsEntity> eps)
        {
            var quarters = Build(eps).ToDictionary(r => (r.Year, r.Quarter));
            static double? Total(Dictionary<(int, int), EpsRow> q, int year) =>
                Enumerable.Range(1, 4).All(i => q.ContainsKey((year, i))) ? Enumerable.Range(1, 4).Sum(i => q[(year, i)].Eps) : null;

            return quarters.Keys.Select(k => k.Year).Distinct().OrderByDescending(y => y).Select(year =>
            {
                var cells = Enumerable.Range(1, 4).Select(i => quarters.TryGetValue((year, i), out var r) ? r : null).ToArray();
                double? total = Total(quarters, year), prev = Total(quarters, year - 1);
                double? yoy = total != null && prev is { } p && p != 0 ? (total.Value - p) / Math.Abs(p) * 100 : null;
                return new EpsYearRow(year, cells, total, yoy);
            }).ToList();
        }

        /// <summary>
        /// 年度小標籤：最新一年還沒四季都有 = 「累計至 Qn」；全年為正但途中有累計為負的季 = 「轉虧為盈」；
        /// 全年為負 = 「全年虧損」；四季齊全 = 「完整年度」；較早的年度缺季 = 「資料不全」。
        /// </summary>
        public static EpsYearBadge Badge(EpsYearRow year, bool isLatest)
        {
            int last = Array.FindLastIndex(year.Quarters, q => q != null) + 1;
            if (year.YearEps == null)
                return isLatest && last > 0 ? new EpsYearBadge($"累計至 Q{last}", "cyan") : new EpsYearBadge("資料不全", "muted");
            if (year.YearEps < 0) return new EpsYearBadge("全年虧損", "down");
            if (year.Quarters.Any(q => q?.Cumulative < 0)) return new EpsYearBadge("轉虧為盈", "up");
            return new EpsYearBadge("完整年度", "muted");
        }

        /// <summary>
        /// 標題列摘要：最新一季的累計 EPS 與單季年增率；Label 例如「2026 前三季累計」(滿四季為「2025 全年」)。
        /// 沒有可用的累計 (最新一季前面缺季) 回傳 null。
        /// </summary>
        public static (string Label, double Cumulative, int Quarter, double? YoyPct)? Summary(IReadOnlyList<EpsYearRow> years)
        {
            foreach (var y in years)
            {
                for (int i = 3; i >= 0; i--)
                {
                    var q = y.Quarters[i];
                    if (q?.Cumulative is not { } cum) continue;
                    string label = i == 3 ? $"{y.Year} 全年" : i == 0 ? $"{y.Year} Q1" : $"{y.Year} 前{(i == 1 ? "兩" : "三")}季累計";
                    return (label, cum, i + 1, q.YoyPct);
                }
            }
            return null;
        }
    }
}
