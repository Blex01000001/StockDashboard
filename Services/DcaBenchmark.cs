namespace StockDashboard.Services
{
    /// <summary>
    /// 定期定額對照組的「每月 1 元」模擬結果 (各陣列與日期軸等長)。
    /// 期末資產與累積投入都和每月金額成正比 (手續費只用比例、不設最低 20 元)，所以改金額只要乘上倍數，不必重算。
    /// </summary>
    public record DcaUnitResult(double[] Value, double[] Invested, int BuyCount);

    /// <summary>對照組的資產序列 (與日期軸等長)：總資產 = 持有市值 + 已賣出回收的現金；Invested = 累積買進投入</summary>
    public record BenchmarkSeries(double[] Assets, double[] Invested);

    /// <summary>一筆真實交易的現金流：Amount > 0 買進付出的錢 (含手續費)，Amount &lt; 0 賣出實收的錢 (已扣手續費與稅)</summary>
    public record CashFlow(string Date, double Amount);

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

        /// <summary>
        /// 「同日同額改買」對照組：真實的每次買進，同一天把同樣的錢買進；每次賣出，同一天賣出能換到同樣實收金額的股數
        /// (手續費用折扣、證交稅 ETF 0.1%，只用比例)；持股不夠賣就賣光 (不會出現負數)。
        /// 用還原股價，所以股利自動再投入。同一天先買後賣，避免不必要的賣光。
        /// </summary>
        public static BenchmarkSeries? SimulateMirror(
            IEnumerable<(string Date, double Close)> adjustedPrices, IEnumerable<CashFlow> flows, IReadOnlyList<string> dates, double feeFactor)
        {
            var prices = adjustedPrices.Where(p => p.Close > 0).OrderBy(p => p.Date, StringComparer.Ordinal).ToList();
            var events = flows.Where(f => f.Amount != 0).OrderBy(f => f.Date, StringComparer.Ordinal).ThenBy(f => f.Amount < 0 ? 1 : 0).ToList();
            if (prices.Count == 0 || dates.Count == 0 || events.Count == 0) return null;

            double feeRate = 0.001425 * feeFactor, sellRate = feeRate + 0.001;
            var assets = new double[dates.Count];
            var invested = new double[dates.Count];
            double shares = 0, proceeds = 0, spent = 0, close = 0;
            int ei = 0, pi = 0, qi = 0;
            for (int i = 0; i < dates.Count; i++)
            {
                while (ei < events.Count && string.CompareOrdinal(events[ei].Date, dates[i]) <= 0)
                {
                    var ev = events[ei++];
                    while (pi < prices.Count && string.CompareOrdinal(prices[pi].Date, ev.Date) < 0) pi++;
                    if (pi >= prices.Count) continue;   // 交易日之後完全沒有 0050 收盤價
                    double px = prices[pi].Close;       // 當天沒開盤 (或沒資料) 就用下一個有收盤價的日子
                    if (ev.Amount > 0) { spent += ev.Amount; shares += ev.Amount * (1 - feeRate) / px; }
                    else
                    {
                        double want = -ev.Amount / (1 - sellRate) / px;   // 要賣的股數
                        double sold = Math.Min(want, shares);
                        shares -= sold;
                        proceeds += sold * px * (1 - sellRate);
                    }
                }
                while (qi < prices.Count && string.CompareOrdinal(prices[qi].Date, dates[i]) <= 0) close = prices[qi++].Close;
                assets[i] = shares * close + proceeds;
                invested[i] = spent;
            }
            return new BenchmarkSeries(assets, invested);
        }
    }
}
