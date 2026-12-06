using StockDashboard.Models.Entities;

namespace StockDashboard.Services
{
    /// <summary>
    /// 盈餘表的一列 (一季)：Eps = 單季 EPS；Cumulative = 當年累計 EPS (Q1 到本季加總，前面有缺季為 null)；
    /// YoyPct = 單季 EPS 對去年同季的年增率 (%，去年同季沒有或為 0 為 null)
    /// </summary>
    public record EpsRow(int Year, int Quarter, double Eps, double? Cumulative, double? YoyPct);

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
    }
}
