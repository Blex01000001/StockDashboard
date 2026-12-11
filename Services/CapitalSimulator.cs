using StockDashboard.Models;
using StockDashboard.Models.Backtest;

namespace StockDashboard.Services
{
    /// <summary>
    /// 資金模擬：在每筆交易的進出場 (已由規則決定，與部位大小無關) 之上，依資金與持股上限挑出實際執行的交易並算資產曲線。
    /// 規則 (使用者指定)：
    /// - 每筆投入 = 進場前一天收盤的總資產 (現金 + 持股市值) × 比例，不超過現金；股數無條件捨去到交易單位 (潛力回測另有固定金額、固定股數：見 CapitalRules.Sizing)
    /// - 同時持有達上限就略過；同一天進場的交易依型態強度由高到低先買
    /// - 賣出的錢「隔天」才能再用 (出場日當天進場的交易用不到)
    /// - 手續費 = 金額 × 0.1425% × 折扣，有最低手續費 (整張 20 元、零股 1 元)；賣出另付證交稅
    /// - 未平倉部位留到期末，以收盤價計入資產 (不扣賣出成本)
    /// </summary>
    public static class CapitalSimulator
    {
        private sealed class Position
        {
            public BacktestTrade Trade = null!;
            public int Shares;
            public double BuyCost;                 // 買進總支出 (含手續費)
            public double SellProceeds;            // 賣出實收 (扣手續費、證交稅)；未平倉為 0
            public string[] Dates = Array.Empty<string>();
            public IReadOnlyList<StockDataPoint> Candles = Array.Empty<StockDataPoint>();
            public bool Closed;
        }

        public static CapitalResult Run(IList<BacktestTrade> trades, IReadOnlyDictionary<string, List<StockDataPoint>> candlesByStock, BacktestRules rules)
        {
            var cap = rules.Capital ?? throw new ArgumentException("沒有資金模擬設定", nameof(rules));
            var result = new CapitalResult { InitialCapital = cap.InitialCapital };
            double feeRate = BacktestRules.FeeRate * rules.FeeDiscount;
            double Fee(double amount) => Math.Max(cap.MinFee, amount * feeRate);

            double cash = cap.InitialCapital;
            var open = new List<Position>();
            var executed = new List<Position>();
            var dateCache = new Dictionary<string, string[]>();

            string[] DatesOf(string stockId) => dateCache.TryGetValue(stockId, out var d) ? d : dateCache[stockId] = candlesByStock[stockId].Select(c => c.Date).ToArray();

            // 某檔股票在 date 之前 (strict = true) 或當天以前最近一根的收盤；找不到回傳 null
            static double? CloseAt(Position p, string date, bool strictlyBefore)
            {
                int i = Array.BinarySearch(p.Dates, date, StringComparer.Ordinal);
                int index = i >= 0 ? (strictlyBefore ? i - 1 : i) : ~i - 1;
                return index >= 0 ? p.Candles[index].Close : null;
            }

            void Sell(Position p)
            {
                double amount = p.Shares * p.Trade.ExitPrice;
                p.SellProceeds = amount - Fee(amount) - amount * BacktestRules.TaxRateOf(p.Trade.StockId);
                p.Trade.Pnl = p.SellProceeds - p.BuyCost;
                cash += p.SellProceeds;
                p.Closed = true;
            }

            foreach (var day in trades.Where(t => candlesByStock.ContainsKey(t.StockId)).GroupBy(t => t.EntryDate).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                string date = day.Key;

                // 前幾天出場的部位：賣出的錢今天就能用
                foreach (var p in open.Where(p => !p.Trade.IsOpen && string.CompareOrdinal(p.Trade.ExitDate, date) < 0).ToList())
                {
                    Sell(p);
                    open.Remove(p);
                }

                // 總資產 (進場前一天收盤)：現金 + 持股市值 (今天剛買的用成本)
                double equity = cash + open.Sum(p => p.Trade.EntryDate == date ? p.BuyCost : p.Shares * (CloseAt(p, date, true) ?? p.Trade.EntryPrice));

                foreach (var trade in day.OrderByDescending(t => t.Strength).ThenBy(t => t.StockId, StringComparer.Ordinal))
                {
                    if (open.Count >= cap.MaxPositions) { trade.Skipped = "持股已達上限"; result.SkippedMaxPositions++; continue; }

                    int lot = Math.Max(1, cap.LotSize);
                    double Cost(int s) => s * trade.EntryPrice + Fee(s * trade.EntryPrice);
                    int shares;
                    if (cap.Sizing == PositionSizing.FixedShares)
                    {
                        shares = cap.FixedShares / lot * lot;   // 固定股數：現金不夠就略過，不減量
                        if (shares >= lot && Cost(shares) > cash) shares = 0;
                    }
                    else
                    {
                        double budget = Math.Min(cash, cap.Sizing == PositionSizing.FixedAmount ? cap.FixedAmount : equity * cap.PositionPct / 100);
                        shares = (int)Math.Floor(budget / (trade.EntryPrice * (1 + feeRate)) / lot) * lot;
                        while (shares > 0 && Cost(shares) > budget) shares -= lot;   // 最低手續費可能讓估算的股數超出預算
                    }
                    if (shares < lot) { trade.Skipped = "資金不足"; result.SkippedNoCash++; continue; }

                    var position = new Position { Trade = trade, Shares = shares, BuyCost = Cost(shares), Dates = DatesOf(trade.StockId), Candles = candlesByStock[trade.StockId] };
                    cash -= position.BuyCost;
                    trade.Shares = shares;
                    open.Add(position);
                    executed.Add(position);
                    result.Executed++;
                }
            }

            // 還沒賣掉的：出場日在最後一筆進場之前 (上面迴圈沒處理到) 的先賣；其餘留到期末
            foreach (var p in open.Where(p => !p.Trade.IsOpen).ToList()) { Sell(p); open.Remove(p); }
            result.OpenPositions = open.Count;
            if (executed.Count == 0) { result.FinalEquity = cap.InitialCapital; return result; }

            BuildCurve(result, cap, executed, candlesByStock);
            return result;
        }

        // 每個交易日的總資產：現金流水 (買進在進場日、賣出在出場日) + 當天仍持有部位的收盤市值
        private static void BuildCurve(CapitalResult result, CapitalRules cap, List<Position> executed, IReadOnlyDictionary<string, List<StockDataPoint>> candlesByStock)
        {
            string first = executed.Min(p => p.Trade.EntryDate)!;
            // 曲線到「最後一筆執行部位出場」為止 (有未平倉的部位就到資料結束)；之後全是現金、曲線是一條平線，只會稀釋年化報酬與平均持股
            string last = executed.Max(p => p.Trade.IsOpen ? p.Candles[^1].Date : p.Trade.ExitDate)!;
            var dates = executed.SelectMany(p => p.Candles.Select(c => c.Date)).Where(d => string.CompareOrdinal(d, first) >= 0 && string.CompareOrdinal(d, last) <= 0)
                .Distinct().OrderBy(d => d, StringComparer.Ordinal).ToList();

            var byEntry = executed.OrderBy(p => p.Trade.EntryDate, StringComparer.Ordinal).ToList();
            int nextEntry = 0;
            var active = new List<Position>();
            double cash = cap.InitialCapital, peak = cap.InitialCapital, maxDd = 0, exposureSum = 0, positionSum = 0;

            foreach (var date in dates)
            {
                while (nextEntry < byEntry.Count && string.CompareOrdinal(byEntry[nextEntry].Trade.EntryDate, date) <= 0)
                {
                    cash -= byEntry[nextEntry].BuyCost;
                    active.Add(byEntry[nextEntry++]);
                }
                foreach (var p in active.Where(p => p.Closed && string.CompareOrdinal(p.Trade.ExitDate, date) <= 0).ToList())
                {
                    cash += p.SellProceeds;
                    active.Remove(p);
                }

                double market = 0;
                foreach (var p in active) market += p.Shares * (CloseAt(p, date) ?? p.Trade.EntryPrice);
                double equity = cash + market;
                peak = Math.Max(peak, equity);
                maxDd = Math.Max(maxDd, (peak - equity) / peak * 100);
                exposureSum += equity > 0 ? market / equity * 100 : 0;
                positionSum += active.Count;
                result.Curve.Add(new EquityPoint(date, Math.Round(equity, 0)));
            }

            double final = result.Curve[^1].Cumulative;
            result.FinalEquity = final;
            result.TotalReturnPct = (final / cap.InitialCapital - 1) * 100;
            result.MaxDrawdownPct = Math.Round(maxDd, 2);
            result.AvgPositions = positionSum / dates.Count;
            result.AvgExposurePct = exposureSum / dates.Count;
            double years = (DateTime.Parse(dates[^1]) - DateTime.Parse(first)).TotalDays / 365.25;
            result.AnnualizedPct = years >= 1.0 / 12 && final > 0 ? (Math.Pow(final / cap.InitialCapital, 1 / years) - 1) * 100 : null;

            static double? CloseAt(Position p, string date)
            {
                int i = Array.BinarySearch(p.Dates, date, StringComparer.Ordinal);
                int index = i >= 0 ? i : ~i - 1;
                return index >= 0 ? p.Candles[index].Close : null;
            }
        }
    }
}
