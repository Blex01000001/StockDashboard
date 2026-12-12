using StockDashboard.Models.Entities;

namespace StockDashboard.Services
{
    /// <summary>
    /// 月營收表的一列：Revenue = 當月營收 (元)；MomPct = 對上月的月增率 (%)、YoyPct = 對去年同月的年增率 (%)，
    /// 分母沒有或為 0 為 null；YtdRevenue = 當年 1 月累計到本月 (前面缺月為 null)；YtdYoyPct = 累計對去年同期累計 (去年同期缺月為 null)
    /// </summary>
    public record RevenueRow(int Year, int Month, long Revenue, double? MomPct, double? YoyPct, long? YtdRevenue, double? YtdYoyPct);

    /// <summary>
    /// 三率表的一列 (一季)：營收 (元) 與三率 (%) = 毛利／營業利益／稅後淨利 ÷ 營收 × 100；
    /// 營收沒有或為 0、該科目沒有資料時對應的率為 null
    /// </summary>
    public record MarginRow(int Year, int Quarter, double? Revenue, double? GrossMargin, double? OperatingMargin, double? NetMargin);

    /// <summary>月營收與三率的計算 (純函式，不查資料庫)。</summary>
    public static class RevenueReport
    {
        /// <summary>由新到舊的月營收列 (同一年月多筆以最後一筆為準)</summary>
        public static List<RevenueRow> BuildMonthly(IEnumerable<StockMonthRevenueEntity> rows)
        {
            var map = rows.GroupBy(r => (r.RevenueYear, r.RevenueMonth)).ToDictionary(g => g.Key, g => g.Last().Revenue);
            static double? Pct(long now, long prev) => prev != 0 ? (now - prev) / (double)Math.Abs(prev) * 100 : null;
            long? Ytd(int year, int month) =>
                Enumerable.Range(1, month).All(m => map.ContainsKey((year, m))) ? Enumerable.Range(1, month).Sum(m => map[(year, m)]) : null;

            var list = new List<RevenueRow>();
            foreach (var ((year, month), revenue) in map.OrderByDescending(kv => kv.Key.RevenueYear).ThenByDescending(kv => kv.Key.RevenueMonth))
            {
                var (py, pm) = month == 1 ? (year - 1, 12) : (year, month - 1);
                double? mom = map.TryGetValue((py, pm), out long prevMonth) ? Pct(revenue, prevMonth) : null;
                double? yoy = map.TryGetValue((year - 1, month), out long lastYear) ? Pct(revenue, lastYear) : null;
                long? ytd = Ytd(year, month), lastYtd = Ytd(year - 1, month);
                double? ytdYoy = ytd != null && lastYtd != null ? Pct(ytd.Value, lastYtd.Value) : null;
                list.Add(new RevenueRow(year, month, revenue, mom, yoy, ytd, ytdYoy));
            }
            return list;
        }

        /// <summary>由新到舊的三率列 (沒有任何營收／毛利／營業利益／淨利的季略過)</summary>
        public static List<MarginRow> BuildMargins(IEnumerable<StockIncomeEntity> rows)
        {
            static double? Ratio(double? part, double? revenue) => part is { } p && revenue is { } r && r != 0 ? p / r * 100 : null;
            return rows.GroupBy(r => (r.Year, r.Quarter)).Select(g => g.Last())
                .Where(r => r.Revenue != null || r.GrossProfit != null || r.OperatingIncome != null || r.NetIncome != null)
                .OrderByDescending(r => r.Year).ThenByDescending(r => r.Quarter)
                .Select(r => new MarginRow(r.Year, r.Quarter, r.Revenue, Ratio(r.GrossProfit, r.Revenue), Ratio(r.OperatingIncome, r.Revenue), Ratio(r.NetIncome, r.Revenue)))
                .ToList();
        }
    }
}
