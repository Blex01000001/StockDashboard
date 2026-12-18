namespace StockDashboard.Services
{
    /// <summary>
    /// 定期定額對照組的「每月 1 元」模擬結果 (各陣列與日期軸等長)。
    /// 期末資產與累積投入都和每月金額成正比 (手續費只用比例、不設最低 20 元)，所以改金額只要乘上倍數，不必重算。
    /// </summary>
    public record DcaUnitResult(double[] Value, double[] Invested, int BuyCount);

    /// <summary>
    /// 定期定額買進單一標的 (例如 0050) 的對照組模擬，純計算。
    /// 用還原股價：除權息、分割已併入價格，等於股利自動再投入，分割 (如 0050 一拆四) 不會讓線斷崖。
    /// 第一次買進在起始日當天 (或之後第一個有收盤價的日子)，之後每月同一天 (月底不足則取月底)，遇到沒有收盤價的日子順延到下一個交易日。
    /// </summary>
    public static class DcaBenchmark
    {
        public static DcaUnitResult? SimulateUnit(
            IEnumerable<(string Date, double Close)> adjustedPrices, string startDate, IReadOnlyList<string> dates, double feeFactor)
        {
            var prices = adjustedPrices.Where(p => p.Close > 0).OrderBy(p => p.Date, StringComparer.Ordinal).ToList();
            if (prices.Count == 0 || dates.Count == 0) return null;
            if (!DateTime.TryParseExact(startDate, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var start)) return null;

            // 買進日：每個月的目標日往後找第一個有收盤價的日子 (同一天只買一次)
            var buyDates = new SortedSet<string>(StringComparer.Ordinal);
            string last = dates[^1];
            int pi = 0;
            for (int k = 0; k < 1200; k++)
            {
                var month = new DateTime(start.Year, start.Month, 1).AddMonths(k);
                string target = new DateTime(month.Year, month.Month, Math.Min(start.Day, DateTime.DaysInMonth(month.Year, month.Month))).ToString("yyyy-MM-dd");
                if (string.CompareOrdinal(target, last) > 0) break;
                while (pi < prices.Count && string.CompareOrdinal(prices[pi].Date, target) < 0) pi++;
                if (pi >= prices.Count || string.CompareOrdinal(prices[pi].Date, last) > 0) break;
                buyDates.Add(prices[pi].Date);
            }
            if (buyDates.Count == 0) return null;

            var closeOf = prices.ToDictionary(p => p.Date, p => p.Close);
            var buyList = buyDates.ToList();
            var value = new double[dates.Count];
            var invested = new double[dates.Count];
            double shares = 0, close = 0;
            int bought = 0, qi = 0;
            for (int i = 0; i < dates.Count; i++)
            {
                while (bought < buyList.Count && string.CompareOrdinal(buyList[bought], dates[i]) <= 0)
                    shares += (1 - 0.001425 * feeFactor) / closeOf[buyList[bought++]];   // 每次投入 1 元，扣手續費後買股
                while (qi < prices.Count && string.CompareOrdinal(prices[qi].Date, dates[i]) <= 0) close = prices[qi++].Close;
                value[i] = shares * close;
                invested[i] = bought;
            }
            return new DcaUnitResult(value, invested, bought);
        }
    }
}
