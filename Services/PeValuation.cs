using StockDashboard.Models.Entities;

namespace StockDashboard.Services
{
    /// <summary>
    /// 本益比法估價區間：TtmEps = 近四季 (From~To，連續四季) 單季 EPS 合計；High／Fair／Low = TtmEps × 20／15／10。
    /// </summary>
    public record PeRange(double TtmEps, int FromYear, int FromQuarter, int ToYear, int ToQuarter, double High, double Fair, double Low);

    /// <summary>本益比法估價 (純函式，不查資料庫)。</summary>
    public static class PeValuation
    {
        public const double HighMultiple = 20, FairMultiple = 15, LowMultiple = 10;

        /// <summary>
        /// 以資料中最新的一季為終點，往前連續四季的單季 EPS 合計 × 20 (高價)、15 (合理價)、10 (低價)，固定倍數。
        /// 四季不連續 (缺季) 或合計不是正數 (本益比法對虧損公司沒有意義) 回傳 null。
        /// </summary>
        public static PeRange? Build(IEnumerable<StockEpsEntity> eps)
        {
            var byQuarter = eps.GroupBy(e => e.Year * 4 + (e.Quarter - 1)).ToDictionary(g => g.Key, g => g.Last().Eps);
            if (byQuarter.Count == 0) return null;

            int last = byQuarter.Keys.Max();
            var keys = Enumerable.Range(0, 4).Select(i => last - i).ToList();
            if (!keys.All(byQuarter.ContainsKey)) return null;

            double ttm = keys.Sum(k => byQuarter[k]);
            if (ttm <= 0) return null;

            int first = last - 3;
            return new PeRange(ttm, first / 4, first % 4 + 1, last / 4, last % 4 + 1,
                Math.Round(ttm * HighMultiple, 2), Math.Round(ttm * FairMultiple, 2), Math.Round(ttm * LowMultiple, 2));
        }
    }
}
