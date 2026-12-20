using StockDashboard.Models.Entities;

namespace StockDashboard.Services
{
    /// <summary>一筆交易算完後的結果 (先進先出 FIFO)</summary>
    public record HoldingTradeRow(HoldingTradeEntity Trade, long SharesAfter, double AvgCostAfter, double? Realized, string? Warning, double Interest = 0);

    /// <summary>一次除權息：除息日前一天收盤的持股 × 每股股利</summary>
    public record HoldingDividendRow(string ExDate, long SharesHeld, double CashPerShare, double StockPerShare,
        double AutoCash, double? OverrideCash, long StockSharesReceived, string Periods)
    {
        /// <summary>實際採用的現金股利 (有手動修正用修正值)</summary>
        public double Cash => OverrideCash ?? AutoCash;
    }

    /// <summary>股票分割：Date 起股數 × Multiple、每股成本 ÷ Multiple (總成本不變)；Recorded = 券商已用配股交易記錄了新增股數，沒有重複調整</summary>
    public record StockSplit(string Date, int Multiple);
    public record HoldingSplitRow(string Date, int Multiple, long SharesBefore, long SharesAfter, bool Recorded);

    public record HoldingCurvePoint(string Date, double Pnl);

    /// <summary>某一天的資產快照 (單檔)：收盤市值、累積買進投入、累積賣出／減資回收現金、累積現金股利；
    /// 融資時 Invested 只算自備款、Proceeds 是賣出扣掉還款與利息後的現金 (可能為負)，Liability 是還沒還的融資借款加應付利息；
    /// Realized 累積已實現損益、Cost 持股剩餘成本、Interest 累計融資利息 (已付加應付)，用來把總損益拆成已實現／未實現／股利／利息</summary>
    public record HoldingAssetPoint(string Date, double MarketValue, double Invested, double Proceeds, double Dividends, double Liability = 0,
        double Realized = 0, double Cost = 0, double Interest = 0);

    /// <summary>
    /// 資產變化的一條序列 (各陣列與 <see cref="HoldingAssetHistory.Dates"/> 等長)。
    /// Invested 是「淨投入本金」= 累計買進 − 累計賣出回收 (賣股就當作把錢領回來，本金會下降，可能為負；不猜錢的去向)。
    /// 總資產 = 市值 + 累積股利 − 融資借款 (含應付利息)；總損益 = 總資產 − 淨投入本金，
    /// 也等於 未實現 + 已實現 + 股利 − 融資利息 (<see cref="Unrealized"/> 等陣列用來畫分層圖)。
    /// </summary>
    public record HoldingAssetSeries(string Key, double[] MarketValue, double[] Invested, double[] Dividends)
    {
        /// <summary>未還的融資借款加應付利息 (與日期軸等長；沒有融資時為空陣列)</summary>
        public double[] Liability { get; init; } = Array.Empty<double>();
        /// <summary>累積已實現損益、持股剩餘成本、累計融資利息 (與日期軸等長)</summary>
        public double[] Realized { get; init; } = Array.Empty<double>();
        public double[] Cost { get; init; } = Array.Empty<double>();
        public double[] Interest { get; init; } = Array.Empty<double>();
        /// <summary>累計買進自備款 (不扣賣出)；總損益 % 的分母，和上方 KPI 的報酬率 (總損益 ÷ 累計投入) 同一算法</summary>
        public double[] Bought { get; init; } = Array.Empty<double>();
        public double? ReturnPct(int i) => i < Bought.Length && Bought[i] > 0 ? Pnl(i) / Bought[i] * 100 : null;
        public double LiabilityAt(int i) => i < Liability.Length ? Liability[i] : 0;
        public double RealizedAt(int i) => i < Realized.Length ? Realized[i] : 0;
        public double InterestAt(int i) => i < Interest.Length ? Interest[i] : 0;
        /// <summary>未實現損益 = 市值 − 剩餘成本</summary>
        public double Unrealized(int i) => MarketValue[i] - (i < Cost.Length ? Cost[i] : 0);
        public double TotalAssets(int i) => MarketValue[i] + Dividends[i] - LiabilityAt(i);
        public double Pnl(int i) => TotalAssets(i) - Invested[i];
    }

    /// <param name="Dca">0050 定期定額對照組 (每月 1 元的模擬；沒有 0050 股價時為 null)</param>
    /// <param name="Mirror">0050「同日同額改買」對照組 (真實買賣的現金流鏡像)</param>
    /// <param name="DcaStartDate">定期定額的起始日 (第一筆交易日)</param>
    public record HoldingAssetHistory(List<string> Dates, HoldingAssetSeries Total, List<HoldingAssetSeries> Stocks, DcaUnitResult? Dca = null, string DcaStartDate = "", BenchmarkSeries? Mirror = null);

    public record HoldingSummary(long Shares, double AvgCost, double TotalCost, double? LastClose, string? LastDate, double MarketValue,
        double Realized, double Unrealized, double Dividends, double TotalInvested, double? XirrPct,
        double MarginInterest = 0, double MarginDebt = 0)
    {
        /// <summary>總損益 (已扣融資利息)。TotalInvested 融資時只算自備款，所以報酬率是自有資金的槓桿報酬</summary>
        public double TotalPnl => Realized + Unrealized + Dividends - MarginInterest;
        public double? ReturnPct => TotalInvested > 0 ? TotalPnl / TotalInvested * 100 : null;
    }

    public class HoldingResult
    {
        public HoldingSummary Summary { get; init; } = new(0, 0, 0, null, null, 0, 0, 0, 0, 0, null);
        public List<HoldingTradeRow> Trades { get; init; } = new();
        public List<HoldingDividendRow> Dividends { get; init; } = new();
        public List<HoldingCurvePoint> Curve { get; init; } = new();
        public List<HoldingAssetPoint> Assets { get; init; } = new();
        public List<HoldingSplitRow> Splits { get; init; } = new();
        /// <summary>每筆交易的真實現金流 (正 = 付出、負 = 拿回；融資買進只算自備款，融資賣出已扣還款與利息；配股為 0)，給 0050 對照組用</summary>
        public List<CashFlow> CashFlows { get; init; } = new();
        public List<string> Warnings { get; init; } = new();
    }

    /// <summary>
    /// 持股損益計算 (純計算，不碰資料庫)：先進先出 (FIFO) 法。
    /// 已實現 = 賣出淨額 − 先買進的批次成本；未實現 = 持股 × 現價 − 剩餘成本；股利 = 除息日前一天收盤的持股 × 每股股利。
    /// 配股 (股票股利) 增加股數、成本為 0 (自成一批，依買進順序出清)；總投入 = 所有買進 (含手續費) ＋ 期初庫存成本的加總。
    /// </summary>
    public static class HoldingPnl
    {
        // 同一天的處理順序：期初庫存 → 除權息 (用前一天收盤的持股) → 分割 → 買賣
        private enum Kind { Opening = 0, Dividend = 1, Split = 2, Trade = 3 }

        private record Ev(string Date, Kind Kind, int Seq, long Id, HoldingTradeEntity? Trade, DividendDay? Div, StockSplit? Split = null);
        private record DividendDay(string ExDate, double Cash, double Stock, string Periods);

        /// <summary>
        /// 由原始 (未還原) 收盤價找出股票分割 (如 0050 一拆四、006208 2027 年分割)：
        /// 台股漲跌幅限制 10%，相鄰兩個交易日收盤跌到 0.6 倍以下且接近 1/n，只可能是分割。
        /// 只偵測「股數變多」的分割；合併 (反向分割) 不處理。
        /// </summary>
        public static List<StockSplit> DetectSplits(IEnumerable<(string Date, double Close)> prices)
        {
            var bars = prices.Where(p => p.Close > 0).OrderBy(p => p.Date, StringComparer.Ordinal).ToList();
            var list = new List<StockSplit>();
            for (int i = 1; i < bars.Count; i++)
            {
                double ratio = bars[i].Close / bars[i - 1].Close;
                if (ratio > 0.6) continue;
                int n = (int)Math.Round(1 / ratio);
                if (n < 2 || Math.Abs(ratio * n - 1) >= 0.1) continue;
                list.Add(new StockSplit(bars[i].Date, n));
            }
            return list;
        }

        public static HoldingResult Calculate(
            IEnumerable<HoldingTradeEntity> trades,
            IEnumerable<StockDividendEntity> policies,
            IEnumerable<HoldingDividendOverrideEntity> overrides,
            IEnumerable<(string Date, double Close)> prices,
            double marginRate = 0.045,
            double marginRatio = 0.6,
            IEnumerable<StockSplit>? splits = null)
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
            foreach (var sp in splits ?? Array.Empty<StockSplit>())
            {
                if (string.CompareOrdinal(sp.Date, firstDate) <= 0) continue;
                if (lastDate != null && string.CompareOrdinal(sp.Date, lastDate) > 0) continue;
                events.Add(new Ev(sp.Date, Kind.Split, 0, 0, null, null, sp));
            }
            events = events.OrderBy(e => e.Date, StringComparer.Ordinal).ThenBy(e => e.Kind).ThenBy(e => e.Seq).ThenBy(e => e.Id).ToList();

            bool hasStockDividendTrades = tradeList.Any(t => t.Side == "D");
            long shares = 0;
            // FIFO 批次：依買進順序排列，賣出時從最舊的開始扣；cost 永遠等於各批成本加總
            var lots = new List<(long Shares, double Cost)>();
            double cost = 0, realized = 0, dividends = 0, invested = 0, proceeds = 0;
            // 融資：marginShares = 融資買進尚未賣出的股數；loan = 未還借款；accrued = 應付未付利息；interestTotal = 累計利息 (已付 + 應付)
            long marginShares = 0;
            double loan = 0, accrued = 0, interestTotal = 0;
            DateTime? accrueFrom = null;
            void AccrueTo(string date)
            {
                var d = DateTime.ParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                if (accrueFrom != null && loan > 0 && d > accrueFrom)
                {
                    double interest = loan * marginRate * (d - accrueFrom.Value).TotalDays / 365.0;
                    accrued += interest; interestTotal += interest;
                }
                if (accrueFrom == null || d > accrueFrom) accrueFrom = d;
            }
            // 還款：依賣出股數占融資股數的比例還本金與利息，回傳 (本金, 利息)
            (double Principal, double Interest) Repay(long sold)
            {
                if (marginShares <= 0 || loan <= 0) return (0, 0);
                double frac = Math.Min(1.0, (double)sold / marginShares);
                double p = loan * frac, i = accrued * frac;
                loan -= p; accrued -= i; marginShares -= Math.Min(sold, marginShares);
                if (marginShares == 0) { loan = 0; accrued = 0; }
                return (p, i);
            }
            var flows = new List<(string Date, double Amount)>();
            int priceIdx = 0;

            void FlushPricesBefore(string date)
            {
                while (priceIdx < priceList.Count && string.CompareOrdinal(priceList[priceIdx].Date, date) < 0)
                {
                    var (d, c) = priceList[priceIdx++];
                    if (string.CompareOrdinal(d, firstDate) >= 0)
                    {
                        AccrueTo(d);
                        result.Assets.Add(new HoldingAssetPoint(d, Math.Round(shares * c, 2), Math.Round(invested, 2), Math.Round(proceeds, 2), Math.Round(dividends, 2), Math.Round(loan + accrued, 2),
                            Math.Round(realized, 2), Math.Round(cost, 2), Math.Round(interestTotal, 2)));
                        result.Curve.Add(new HoldingCurvePoint(d, Math.Round(realized + dividends + shares * c - cost - interestTotal, 2)));
                    }
                }
            }

            foreach (var ev in events)
            {
                FlushPricesBefore(ev.Date);
                AccrueTo(ev.Date);
                if (ev.Split is { } sp)
                {
                    if (shares <= 0) continue;
                    // 券商若已用配股交易記錄了新增的股數 (約 (n-1) × 持股)，就不再自動調整，避免重複
                    var splitDay = DateTime.ParseExact(sp.Date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                    long expected = shares * (sp.Multiple - 1);
                    bool recorded = tradeList.Any(t => t.Side == "D" && Math.Abs(t.Shares - expected) <= sp.Multiple
                        && DateTime.ParseExact(t.TradeDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) is var td
                        && td >= splitDay.AddDays(-3) && td <= splitDay.AddDays(10));
                    long before = shares;
                    if (!recorded)
                    {
                        // 股數 × n、每股成本 ÷ n：總成本不變、不產生損益與現金流
                        for (int i = 0; i < lots.Count; i++) lots[i] = (lots[i].Shares * sp.Multiple, lots[i].Cost);
                        shares *= sp.Multiple;
                        marginShares *= sp.Multiple;
                    }
                    result.Splits.Add(new HoldingSplitRow(sp.Date, sp.Multiple, before, shares, recorded));
                    continue;
                }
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
                    if (received > 0) lots.Add((received, 0));
                    continue;
                }

                var t = ev.Trade!;
                string? warning = null;
                double? rowRealized = null;
                double rowInterest = 0;
                if (t.Side == "S")
                {
                    long sell = t.Shares;
                    if (sell > shares)
                    {
                        warning = $"賣出 {t.Shares:N0} 股超過當時持股 {shares:N0} 股 (以持股為上限計算)";
                        result.Warnings.Add($"{t.TradeDate}：{warning}");
                        sell = shares;
                    }
                    // 賣超時手續費與稅按實際計算的股數比例分攤
                    double ratio = t.Shares > 0 ? (double)sell / t.Shares : 0;
                    double net = sell * t.Price - (t.Fee + t.Tax) * ratio;
                    double soldCost = TakeFifo(lots, sell);
                    rowRealized = Math.Round(net - soldCost, 2);
                    realized += net - soldCost;
                    cost -= soldCost;
                    shares -= sell;
                    if (shares == 0) { cost = 0; lots.Clear(); }
                    // 融資賣出：先還借款與利息，剩下的才是拿回口袋的錢 (可能為負：賣得不夠還，要自己補)
                    double repaid = 0;
                    if (t.Margin) { var (rp, ri) = Repay(sell); repaid = rp + ri; rowInterest = ri; }
                    double cash = net - repaid;
                    flows.Add((t.TradeDate, cash));
                    proceeds += cash;
                    result.CashFlows.Add(new CashFlow(t.TradeDate, -cash));
                    // 全部賣光就視為還清融資 (用現股賣掉融資買進的股票時，券商會要求現償)
                    if (shares == 0 && loan > 0)
                    {
                        rowInterest += accrued;
                        double rest = loan + accrued;
                        flows.Add((t.TradeDate, -rest)); proceeds -= rest;
                        result.CashFlows.Add(new CashFlow(t.TradeDate, rest));
                        loan = 0; accrued = 0; marginShares = 0;
                    }
                }
                else if (t.Side == "D")
                {
                    // 配股 (使用者記錄的實際收到股數)：股數增加、總成本不變、不是現金流 (自成一批，成本 0)
                    shares += t.Shares;
                    if (t.Shares > 0) lots.Add((t.Shares, 0));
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
                    // 註銷的股數先從最舊的批次扣；其成本與退款的差額平均分攤到剩下的批次
                    double removed = TakeFifo(lots, cut);
                    double diff = removed - refund;
                    long left = shares - cut;
                    if (left > 0 && lots.Count > 0)
                        for (int i = 0; i < lots.Count; i++) lots[i] = (lots[i].Shares, lots[i].Cost + diff * lots[i].Shares / left);
                    cost -= refund;
                    if (cost < 0) { realized -= cost; rowRealized = Math.Round(-cost, 2); cost = 0; for (int i = 0; i < lots.Count; i++) lots[i] = (lots[i].Shares, 0); }
                    shares -= cut;
                    if (shares == 0 && cost > 0) { realized -= cost; rowRealized = Math.Round(-cost, 2); cost = 0; }
                    if (shares == 0) lots.Clear();
                    if (refund != 0) flows.Add((t.TradeDate, refund));
                    proceeds += refund;
                    result.CashFlows.Add(new CashFlow(t.TradeDate, -refund));
                }
                else
                {
                    double amount = t.Shares * t.Price + (t.Side == "O" ? 0 : t.Fee);
                    cost += amount;
                    shares += t.Shares;
                    if (t.Shares > 0) lots.Add((t.Shares, amount));
                    // 融資買進：借款不算投入本金，只有自備款算 (成本與持股仍是全額)
                    double borrowed = t.Margin ? Math.Round(t.Shares * t.Price * Math.Clamp(marginRatio, 0, 1)) : 0;   // 借款依融資成數自動算
                    if (borrowed > 0) { loan += borrowed; marginShares += t.Shares; }
                    invested += amount - borrowed;
                    flows.Add((t.TradeDate, -(amount - borrowed)));
                    result.CashFlows.Add(new CashFlow(t.TradeDate, amount - borrowed));
                }
                result.Trades.Add(new HoldingTradeRow(t, shares, shares > 0 ? Math.Round(cost / shares, 4) : 0, rowRealized, warning, Math.Round(rowInterest, 2)));
            }
            FlushPricesBefore("9999-99-99");

            double? close = lastClose;
            if (close == null && shares > 0) result.Warnings.Add("查無股價資料，未實現損益以 0 計算。");
            if (lastDate != null) AccrueTo(lastDate);   // 利息累計到最後一個股價日
            double marketValue = close != null ? shares * close.Value : cost;
            double unrealized = marketValue - cost;
            double? xirr = null;
            // 期末：市值扣掉還沒還的借款與利息，才是自有資金的價值
            if (shares > 0 && close != null && lastDate != null) flows.Add((lastDate, marketValue - loan - accrued));
            if (lastDate != null) xirr = Xirr(flows);

            return new HoldingResult
            {
                Summary = new HoldingSummary(shares, shares > 0 ? cost / shares : 0, cost, lastClose, lastDate,
                    marketValue, realized, unrealized, dividends, invested, xirr, Math.Round(interestTotal, 2), Math.Round(loan + accrued, 2)),
                Trades = result.Trades, Dividends = result.Dividends, Splits = result.Splits, Curve = result.Curve, Assets = result.Assets, CashFlows = result.CashFlows, Warnings = result.Warnings
            };
        }

        /// <summary>從最舊的批次開始扣掉 sell 股，回傳這些股數的成本 (部分批次按比例)。</summary>
        private static double TakeFifo(List<(long Shares, double Cost)> lots, long sell)
        {
            double taken = 0;
            while (sell > 0 && lots.Count > 0)
            {
                var (ls, lc) = lots[0];
                if (ls <= sell) { taken += lc; sell -= ls; lots.RemoveAt(0); }
                else
                {
                    double part = lc * sell / ls;
                    taken += part;
                    lots[0] = (ls - sell, lc - part);
                    sell = 0;
                }
            }
            return taken;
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
            HoldingAssetSeries NewSeries(string key) => new(key, new double[n], new double[n], new double[n])
                { Liability = new double[n], Realized = new double[n], Cost = new double[n], Interest = new double[n], Bought = new double[n] };
            var tot = NewSeries("ALL");
            foreach (var (id, points) in perStock.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                var ser = NewSeries(id);
                int j = 0;
                HoldingAssetPoint? cur = null;
                for (int i = 0; i < n; i++)
                {
                    while (j < points.Count && string.CompareOrdinal(points[j].Date, dates[i]) <= 0) cur = points[j++];
                    if (cur == null) continue;
                    // 淨投入本金 = 累計買進 − 累計賣出回收 (融資賣出不夠還款時回收為負，等於要自己補錢)
                    double principal = Math.Round(cur.Invested - cur.Proceeds, 2);
                    ser.MarketValue[i] = cur.MarketValue; ser.Invested[i] = principal; ser.Dividends[i] = cur.Dividends;
                    ser.Liability[i] = cur.Liability; ser.Realized[i] = cur.Realized; ser.Cost[i] = cur.Cost; ser.Interest[i] = cur.Interest; ser.Bought[i] = cur.Invested;
                    tot.MarketValue[i] += cur.MarketValue; tot.Invested[i] += principal; tot.Dividends[i] += cur.Dividends;
                    tot.Liability[i] += cur.Liability; tot.Realized[i] += cur.Realized; tot.Cost[i] += cur.Cost; tot.Interest[i] += cur.Interest; tot.Bought[i] += cur.Invested;
                }
                stocks.Add(ser);
            }
            return new HoldingAssetHistory(dates, tot, stocks);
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
                    Fee = DefaultCosts(t.StockId, t.Side, t.Shares, t.Price, feeFactor).Fee, Tax = t.Tax, Note = t.Note, FeeManual = false, Margin = t.Margin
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
