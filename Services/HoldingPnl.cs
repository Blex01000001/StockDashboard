using StockDashboard.Models.Entities;

namespace StockDashboard.Services
{
    /// <summary>一筆交易算完後的結果 (平均成本法)</summary>
    public record HoldingTradeRow(HoldingTradeEntity Trade, long SharesAfter, double AvgCostAfter, double? Realized, string? Warning);

    /// <summary>一次除權息：除息日前一天收盤的持股 × 每股股利</summary>
    public record HoldingDividendRow(string ExDate, long SharesHeld, double CashPerShare, double StockPerShare,
        double AutoCash, double? OverrideCash, long StockSharesReceived, string Periods)
    {
        /// <summary>實際採用的現金股利 (有手動修正用修正值)</summary>
        public double Cash => OverrideCash ?? AutoCash;
    }

    public record HoldingCurvePoint(string Date, double Pnl);

    /// <summary>某一天的資產快照 (單檔)：收盤市值、累積買進投入、累積賣出／減資回收現金、累積現金股利</summary>
    public record HoldingAssetPoint(string Date, double MarketValue, double Invested, double Proceeds, double Dividends);

    /// <summary>
    /// 資產變化的一條序列 (各陣列與 <see cref="HoldingAssetHistory.Dates"/> 等長)。
    /// 這裡的 Invested 是「淨投入本金」(賣股拿回的錢先抵掉之後的買進，不夠才算新投入)，Proceeds 是「已拿回口袋、沒再投入的現金」，
    /// 所以同一筆錢換股不會重複計算。總資產 = 市值 + 拿回的現金 + 累積股利；總損益 = 總資產 − 淨投入本金 (和重複計算的算法結果相同)。
    /// </summary>
    public record HoldingAssetSeries(string Key, double[] MarketValue, double[] Invested, double[] Proceeds, double[] Dividends)
    {
        public double TotalAssets(int i) => MarketValue[i] + Proceeds[i] + Dividends[i];
        public double Pnl(int i) => TotalAssets(i) - Invested[i];
    }

    /// <param name="Dca">0050 定期定額對照組 (每月 1 元的模擬；沒有 0050 股價時為 null)</param>
    /// <param name="Mirror">0050「同日同額改買」對照組 (真實買賣的現金流鏡像)</param>
    /// <param name="DcaStartDate">定期定額的起始日 (第一筆交易日)</param>
    public record HoldingAssetHistory(List<string> Dates, HoldingAssetSeries Total, List<HoldingAssetSeries> Stocks, DcaUnitResult? Dca = null, string DcaStartDate = "", BenchmarkSeries? Mirror = null);

    public record HoldingSummary(long Shares, double AvgCost, double TotalCost, double? LastClose, string? LastDate, double MarketValue,
        double Realized, double Unrealized, double Dividends, double TotalInvested, double? XirrPct)
    {
        public double TotalPnl => Realized + Unrealized + Dividends;
        public double? ReturnPct => TotalInvested > 0 ? TotalPnl / TotalInvested * 100 : null;
    }

    public class HoldingResult
    {
        public HoldingSummary Summary { get; init; } = new(0, 0, 0, null, null, 0, 0, 0, 0, 0, null);
        public List<HoldingTradeRow> Trades { get; init; } = new();
        public List<HoldingDividendRow> Dividends { get; init; } = new();
        public List<HoldingCurvePoint> Curve { get; init; } = new();
        public List<HoldingAssetPoint> Assets { get; init; } = new();
        public List<string> Warnings { get; init; } = new();
    }

    /// <summary>
    /// 持股損益計算 (純計算，不碰資料庫)：平均成本法。
    /// 已實現 = 賣出淨額 − 平均成本 × 股數；未實現 = 持股 × 現價 − 剩餘成本；股利 = 除息日前一天收盤的持股 × 每股股利。
    /// 配股 (股票股利) 增加股數、不改總成本 (平均成本下降)；總投入 = 所有買進 (含手續費) ＋ 期初庫存成本的加總。
    /// </summary>
    public static class HoldingPnl
    {
        // 同一天的處理順序：期初庫存 → 除權息 (用前一天收盤的持股) → 買賣
        private enum Kind { Opening = 0, Dividend = 1, Trade = 2 }

        private record Ev(string Date, Kind Kind, int Seq, long Id, HoldingTradeEntity? Trade, DividendDay? Div);
        private record DividendDay(string ExDate, double Cash, double Stock, string Periods);

        public static HoldingResult Calculate(
            IEnumerable<HoldingTradeEntity> trades,
            IEnumerable<StockDividendEntity> policies,
            IEnumerable<HoldingDividendOverrideEntity> overrides,
            IEnumerable<(string Date, double Close)> prices)
        {
            var tradeList = trades.ToList();
            var result = new HoldingResult();
            var priceList = prices.OrderBy(p => p.Date, StringComparer.Ordinal).ToList();
            if (tradeList.Count == 0) return result;

            string firstDate = tradeList.Select(t => t.TradeDate).Min(StringComparer.Ordinal)!;
            string? lastDate = priceList.Count > 0 ? priceList[^1].Date : null;
            double? lastClose = priceList.Count > 0 ? priceList[^1].Close : null;
            var overrideMap = overrides.ToDictionary(o => o.ExDate, o => o.CashAmount);

            // 股利政策 → 以除權息日彙整 (現金股利用除息日，股票股利用除權日；沒有除權日就跟著除息日)
            var divByDate = new Dictionary<string, (double Cash, double Stock, List<string> Periods)>();
            void AddDiv(string date, double cash, double stock, string period)
            {
                if (string.IsNullOrEmpty(date) || (cash <= 0 && stock <= 0)) return;
                if (!divByDate.TryGetValue(date, out var cur)) cur = (0, 0, new List<string>());
                if (!cur.Periods.Contains(period)) cur.Periods.Add(period);
                divByDate[date] = (cur.Cash + cash, cur.Stock + stock, cur.Periods);
            }
            foreach (var p in policies)
            {
                string stockDate = string.IsNullOrEmpty(p.StockExDate) ? p.CashExDate : p.StockExDate;
                if (stockDate == p.CashExDate) AddDiv(p.CashExDate, p.CashDividend, p.StockDividend, p.Period);
                else { AddDiv(p.CashExDate, p.CashDividend, 0, p.Period); AddDiv(stockDate, 0, p.StockDividend, p.Period); }
            }

            var events = new List<Ev>();
            foreach (var t in tradeList)
                events.Add(new Ev(t.TradeDate, t.Side == "O" ? Kind.Opening : Kind.Trade, t.Seq, t.Id, t, null));
            foreach (var (date, d) in divByDate)
            {
                if (string.CompareOrdinal(date, firstDate) < 0) continue;
                if (lastDate != null && string.CompareOrdinal(date, lastDate) > 0) continue;
                events.Add(new Ev(date, Kind.Dividend, 0, 0, null, new DividendDay(date, d.Cash, d.Stock, string.Join("、", d.Periods))));
            }
            events = events.OrderBy(e => e.Date, StringComparer.Ordinal).ThenBy(e => e.Kind).ThenBy(e => e.Seq).ThenBy(e => e.Id).ToList();

            bool hasStockDividendTrades = tradeList.Any(t => t.Side == "D");
            long shares = 0;
            double cost = 0, realized = 0, dividends = 0, invested = 0, proceeds = 0;
            var flows = new List<(string Date, double Amount)>();
            int priceIdx = 0;

            void FlushPricesBefore(string date)
            {
                while (priceIdx < priceList.Count && string.CompareOrdinal(priceList[priceIdx].Date, date) < 0)
                {
                    var (d, c) = priceList[priceIdx++];
                    if (string.CompareOrdinal(d, firstDate) >= 0)
                        result.Assets.Add(new HoldingAssetPoint(d, Math.Round(shares * c, 2), Math.Round(invested, 2), Math.Round(proceeds, 2), Math.Round(dividends, 2)));
                    if (string.CompareOrdinal(d, firstDate) >= 0)
                        result.Curve.Add(new HoldingCurvePoint(d, Math.Round(realized + dividends + shares * c - cost, 2)));
                }
            }

            foreach (var ev in events)
            {
                FlushPricesBefore(ev.Date);
                if (ev.Div is { } dv)
                {
                    if (shares <= 0) continue;
                    double auto = Math.Round(shares * dv.Cash, 2);
                    double? ov = overrideMap.TryGetValue(dv.ExDate, out var o) ? o : null;
                    // 有記錄實際配股 (交易別 D) 的股票，以記錄為準，不再用除權息資料自動加配股 (否則會重複)
                    long received = dv.Stock > 0 && !hasStockDividendTrades ? (long)Math.Floor(shares * dv.Stock / 10.0) : 0;
                    var row = new HoldingDividendRow(dv.ExDate, shares, dv.Cash, dv.Stock, auto, ov, received, dv.Periods);
                    result.Dividends.Add(row);
                    dividends += row.Cash;
                    if (row.Cash != 0) flows.Add((dv.ExDate, row.Cash));
                    shares += received;   // 配股：股數增加、總成本不變
                    continue;
                }

                var t = ev.Trade!;
                string? warning = null;
                double? rowRealized = null;
                if (t.Side == "S")
                {
                    long sell = t.Shares;
                    if (sell > shares)
                    {
                        warning = $"賣出 {t.Shares:N0} 股超過當時持股 {shares:N0} 股 (以持股為上限計算)";
                        result.Warnings.Add($"{t.TradeDate}：{warning}");
                        sell = shares;
                    }
                    double avg = shares > 0 ? cost / shares : 0;
                    // 賣超時手續費與稅按實際計算的股數比例分攤
                    double ratio = t.Shares > 0 ? (double)sell / t.Shares : 0;
                    double net = sell * t.Price - (t.Fee + t.Tax) * ratio;
                    rowRealized = Math.Round(net - avg * sell, 2);
                    realized += net - avg * sell;
                    cost -= avg * sell;
                    shares -= sell;
                    if (shares == 0) cost = 0;
                    flows.Add((t.TradeDate, net));
                    proceeds += net;
                }
                else if (t.Side == "D")
                {
                    // 配股 (使用者記錄的實際收到股數)：股數增加、總成本不變、不是現金流
                    shares += t.Shares;
                }
                else if (t.Side == "R")
                {
                    // 減資：註銷 Shares 股，退還股款 Shares × Price 視為資本返還，只降低總成本 (不算已實現損益)；
                    // 退款超過總成本的部分、或股數全部註銷時的剩餘成本，才認列損益
                    long cut = t.Shares;
                    if (cut > shares)
                    {
                        warning = $"減資註銷 {t.Shares:N0} 股超過當時持股 {shares:N0} 股 (以持股為上限計算)";
                        result.Warnings.Add($"{t.TradeDate}：{warning}");
                        cut = shares;
                    }
                    double refund = cut * t.Price;
                    cost -= refund;
                    if (cost < 0) { realized -= cost; rowRealized = Math.Round(-cost, 2); cost = 0; }
                    shares -= cut;
                    if (shares == 0 && cost > 0) { realized -= cost; rowRealized = Math.Round(-cost, 2); cost = 0; }
                    if (refund != 0) flows.Add((t.TradeDate, refund));
                    proceeds += refund;
                }
                else
                {
                    double amount = t.Shares * t.Price + (t.Side == "O" ? 0 : t.Fee);
                    cost += amount;
                    shares += t.Shares;
                    invested += amount;
                    flows.Add((t.TradeDate, -amount));
                }
                result.Trades.Add(new HoldingTradeRow(t, shares, shares > 0 ? Math.Round(cost / shares, 4) : 0, rowRealized, warning));
            }
            FlushPricesBefore("9999-99-99");

            double? close = lastClose;
            if (close == null && shares > 0) result.Warnings.Add("查無股價資料，未實現損益以 0 計算。");
            double marketValue = close != null ? shares * close.Value : cost;
            double unrealized = marketValue - cost;
            double? xirr = null;
            if (shares > 0 && close != null && lastDate != null) flows.Add((lastDate, marketValue));
            if (lastDate != null) xirr = Xirr(flows);

            return new HoldingResult
            {
                Summary = new HoldingSummary(shares, shares > 0 ? cost / shares : 0, cost, lastClose, lastDate,
                    marketValue, realized, unrealized, dividends, invested, xirr),
                Trades = result.Trades, Dividends = result.Dividends, Curve = result.Curve, Assets = result.Assets, Warnings = result.Warnings
            };
        }

        /// <summary>
        /// 把各檔的每日資產快照對齊到共同日期軸 (所有檔的收盤日聯集)，並加總成整體。
        /// 某檔當天沒有收盤價就沿用它前一個有資料的日子；還沒開始持有的日子為 0。
        /// </summary>
        public static HoldingAssetHistory AlignAssets(IReadOnlyDictionary<string, List<HoldingAssetPoint>> perStock)
        {
            var dates = perStock.Values.SelectMany(l => l.Select(p => p.Date)).Distinct().OrderBy(d => d, StringComparer.Ordinal).ToList();
            int n = dates.Count;
            var stocks = new List<HoldingAssetSeries>();
            var tot = new HoldingAssetSeries("ALL", new double[n], new double[n], new double[n], new double[n]);
            foreach (var (id, points) in perStock.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                var ser = new HoldingAssetSeries(id, new double[n], new double[n], new double[n], new double[n]);
                int j = 0;
                HoldingAssetPoint? cur = null;
                for (int i = 0; i < n; i++)
                {
                    while (j < points.Count && string.CompareOrdinal(points[j].Date, dates[i]) <= 0) cur = points[j++];
                    if (cur == null) continue;
                    ser.MarketValue[i] = cur.MarketValue; ser.Invested[i] = cur.Invested;
                    ser.Proceeds[i] = cur.Proceeds; ser.Dividends[i] = cur.Dividends;
                    tot.MarketValue[i] += cur.MarketValue; tot.Invested[i] += cur.Invested;
                    tot.Proceeds[i] += cur.Proceeds; tot.Dividends[i] += cur.Dividends;
                }
                stocks.Add(ser);
            }
            foreach (var ser in stocks) ToNetPrincipal(ser);
            ToNetPrincipal(tot);   // 整體要在加總後才換算，換股 (賣 A 買 B) 才會互相抵掉
            return new HoldingAssetHistory(dates, tot, stocks);
        }

        /// <summary>
        /// 把「累積買進、累積賣出回收」換成「淨投入本金、已拿回口袋的現金」(就地修改)：
        /// 每天先把賣出的錢放進現金池，買進時先用現金池的錢，不夠的部分才算新投入。
        /// </summary>
        private static void ToNetPrincipal(HoldingAssetSeries s)
        {
            double prevBuy = 0, prevSell = 0, principal = 0, cash = 0;
            for (int i = 0; i < s.Invested.Length; i++)
            {
                double buy = s.Invested[i] - prevBuy, sell = s.Proceeds[i] - prevSell;
                prevBuy = s.Invested[i]; prevSell = s.Proceeds[i];
                cash += sell;
                double used = Math.Min(cash, Math.Max(buy, 0));
                cash -= used;
                principal += buy - used;
                s.Invested[i] = Math.Round(principal, 2);
                s.Proceeds[i] = Math.Round(cash, 2);
            }
        }

        /// <summary>
        /// 年化報酬率 (%，XIRR)：現金流依日期以 365 天為一年折現，二分法求解。
        /// 現金流沒有正負兩種方向、或期間不到 30 天 (年化數字沒意義) 時回傳 null。
        /// </summary>
        public static double? Xirr(IReadOnlyList<(string Date, double Amount)> flows)
        {
            if (flows.Count < 2) return null;
            if (!flows.Any(f => f.Amount < 0) || !flows.Any(f => f.Amount > 0)) return null;
            var days = flows.Select(f => DateTime.ParseExact(f.Date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).ToList();
            var t0 = days.Min();
            if ((days.Max() - t0).TotalDays < 30) return null;
            double Npv(double r) => flows.Select((f, i) => f.Amount / Math.Pow(1 + r, (days[i] - t0).TotalDays / 365.0)).Sum();

            double lo = -0.9999, hi = 100;
            double fLo = Npv(lo), fHi = Npv(hi);
            if (double.IsNaN(fLo) || double.IsNaN(fHi) || fLo * fHi > 0) return null;
            for (int i = 0; i < 200; i++)
            {
                double mid = (lo + hi) / 2, fMid = Npv(mid);
                if (fLo * fMid <= 0) { hi = mid; } else { lo = mid; fLo = fMid; }
            }
            return Math.Round((lo + hi) / 2 * 100, 2);
        }

        /// <summary>把「自動計算」的交易手續費換成依折數倍率算出的值 (手動填的 FeeManual 與期初庫存不動)；回傳新的清單，不改原物件</summary>
        public static List<HoldingTradeEntity> ApplyFeeDiscount(IEnumerable<HoldingTradeEntity> trades, double feeFactor)
        {
            var list = new List<HoldingTradeEntity>();
            foreach (var t in trades)
            {
                if (t.FeeManual || t.Side is "O" or "R" or "D") { list.Add(t); continue; }
                list.Add(new HoldingTradeEntity
                {
                    Id = t.Id, StockId = t.StockId, TradeDate = t.TradeDate, Seq = t.Seq, Side = t.Side, Shares = t.Shares, Price = t.Price,
                    Fee = DefaultCosts(t.StockId, t.Side, t.Shares, t.Price, feeFactor).Fee, Tax = t.Tax, Note = t.Note, FeeManual = false
                });
            }
            return list;
        }

        /// <summary>預設手續費：成交金額 × 0.1425% × 折數倍率 feeFactor (最低 20 元)；賣出證交稅：ETF (代號 00 開頭) 0.1%、債券 ETF (00 開頭、B 結尾) 免稅、一般股票 0.3%。使用者可自己填實際金額。</summary>
        public static (double Fee, double Tax) DefaultCosts(string stockId, string side, long shares, double price, double feeFactor = 1.0)
        {
            if (side is "O" or "R" or "D") return (0, 0);
            double amount = shares * price;
            double fee = Math.Max(20, Math.Round(amount * 0.001425 * feeFactor));
            bool bondEtf = stockId.StartsWith("00") && stockId.EndsWith("B");   // 債券 ETF 免徵證交稅 (法定免稅期已再延長 10 年)
            double tax = side == "S" && !bondEtf ? Math.Round(amount * (stockId.StartsWith("00") ? 0.001 : 0.003)) : 0;
            return (fee, tax);
        }
    }
}
