using StockDashboard.Models;
using StockDashboard.Models.Backtest;
using StockDashboard.Models.Patterns;
using StockDashboard.Services;
using StockDashboard.Services.Patterns;

namespace StockDashboard.Tests;

public class BacktestSimulationTests
{
    // (open, high, low, close) → 日期從 2026-01-01 起每天一根
    private static List<StockDataPoint> Candles(params (double O, double H, double L, double C)[] bars) =>
        bars.Select((b, i) => new StockDataPoint
        {
            Date = new DateTime(2026, 1, 1).AddDays(i).ToString("yyyy-MM-dd"),
            Open = b.O, High = b.H, Low = b.L, Close = b.C, Volume = 1_000_000
        }).ToList();

    private static BacktestRules NoCost(Action<BacktestRules>? configure = null)
    {
        var rules = new BacktestRules { FeeDiscount = 0, HoldDays = 3 };
        configure?.Invoke(rules);
        return rules;
    }

    // 訊號日 = index 0；進場 = index 1 開盤 100
    private static readonly (double, double, double, double) Signal = (99, 101, 98, 100);

    [Fact]
    public void 持有滿N日_進場日算第一天_收盤賣出()
    {
        var candles = Candles(Signal, (100, 105, 99, 102), (102, 108, 101, 106), (106, 112, 105, 110), (110, 115, 109, 114));
        var trade = BacktestService.SimulateTrade("2330", candles, 0, NoCost())!;

        Assert.Equal(("2026-01-02", 100.0), (trade.EntryDate, trade.EntryPrice));
        Assert.Equal(("2026-01-04", 110.0, ExitReason.Time), (trade.ExitDate, trade.ExitPrice, trade.Reason));   // index 3 = 訊號後第 3 天
        Assert.Equal(3, trade.HoldTradingDays);
        Assert.Equal(10.0, trade.GrossReturnPct, 6);
        Assert.Equal(9.67, trade.NetReturnPct, 6);   // 手續費折扣 0，只剩證交稅 0.3%：110 × 0.997 / 100 − 1
    }

    [Fact]
    public void 成本_手續費兩折加證交稅_ETF稅率較低()
    {
        var candles = Candles(Signal, (100, 105, 99, 102), (102, 108, 101, 106), (106, 112, 105, 110));
        var rules = new BacktestRules { HoldDays = 3 };   // 預設兩折

        var stock = BacktestService.SimulateTrade("2330", candles, 0, rules)!;
        Assert.Equal(10.0, stock.GrossReturnPct, 6);
        Assert.Equal(9.607412, stock.NetReturnPct, 5);   // (110 × 0.996715) / (100 × 1.000285) − 1

        var etf = BacktestService.SimulateTrade("0050", candles, 0, rules)!;
        Assert.Equal(9.827349, etf.NetReturnPct, 5);     // 證交稅 0.1%
    }

    [Fact]
    public void 停損_盤中觸及以停損價成交()
    {
        var candles = Candles(Signal, (100, 102, 99, 101), (101, 103, 94, 96), (96, 97, 90, 92));
        var trade = BacktestService.SimulateTrade("2330", candles, 0, NoCost(r => r.StopLossPct = 5))!;

        Assert.Equal((ExitReason.StopLoss, "2026-01-03", 95.0), (trade.Reason, trade.ExitDate, trade.ExitPrice));
    }

    [Fact]
    public void 停損_開盤跳空以開盤價成交()
    {
        var candles = Candles(Signal, (100, 102, 99, 101), (90, 92, 88, 91), (91, 93, 90, 92));
        var trade = BacktestService.SimulateTrade("2330", candles, 0, NoCost(r => r.StopLossPct = 5))!;

        Assert.Equal((ExitReason.StopLoss, 90.0), (trade.Reason, trade.ExitPrice));
        Assert.Equal(-10.0, trade.GrossReturnPct, 6);
    }

    [Fact]
    public void 進場當天盤中就觸及停損也算()
    {
        var candles = Candles(Signal, (100, 101, 94, 97), (97, 99, 96, 98));
        var trade = BacktestService.SimulateTrade("2330", candles, 0, NoCost(r => r.StopLossPct = 5))!;

        Assert.Equal((ExitReason.StopLoss, "2026-01-02", 95.0, 1), (trade.Reason, trade.ExitDate, trade.ExitPrice, trade.HoldTradingDays));
    }

    [Fact]
    public void 停利_盤中與跳空()
    {
        var intraday = Candles(Signal, (100, 102, 99, 101), (101, 112, 100, 110));
        var t1 = BacktestService.SimulateTrade("2330", intraday, 0, NoCost(r => r.TakeProfitPct = 10))!;
        Assert.Equal(ExitReason.TakeProfit, t1.Reason);
        Assert.Equal(110.0, t1.ExitPrice, 6);

        var gap = Candles(Signal, (100, 102, 99, 101), (115, 118, 114, 117));
        var t2 = BacktestService.SimulateTrade("2330", gap, 0, NoCost(r => r.TakeProfitPct = 10))!;
        Assert.Equal((ExitReason.TakeProfit, 115.0), (t2.Reason, t2.ExitPrice));
    }

    [Fact]
    public void 同一根同時觸及停損與停利_算停損()
    {
        var candles = Candles(Signal, (100, 102, 99, 101), (101, 115, 90, 100));
        var trade = BacktestService.SimulateTrade("2330", candles, 0, NoCost(r => { r.StopLossPct = 5; r.TakeProfitPct = 10; }))!;

        Assert.Equal((ExitReason.StopLoss, 95.0), (trade.Reason, trade.ExitPrice));
    }

    [Fact]
    public void 反向型態_隔天開盤賣出_進場前的空頭訊號不算()
    {
        var candles = Candles(Signal, (100, 102, 99, 101), (101, 103, 100, 102), (103, 104, 100, 101), (104, 106, 103, 105), (105, 106, 104, 105));
        var rules = NoCost(r => { r.ExitOnOpposite = true; r.HoldDays = 10; });

        // 空頭訊號在 index 2 → index 3 開盤 (104) 賣出
        var trade = BacktestService.SimulateTrade("2330", candles, 0, rules, new HashSet<int> { 2 })!;
        Assert.Equal((ExitReason.Opposite, "2026-01-04", 103.0), (trade.Reason, trade.ExitDate, trade.ExitPrice));

        // 空頭訊號在訊號日 (index 0，進場之前) 不影響
        var ignored = BacktestService.SimulateTrade("2330", candles, 0, rules, new HashSet<int> { 0 })!;
        Assert.Equal(ExitReason.Open, ignored.Reason);

        // 沒開啟「反向型態出場」就不看空頭訊號
        var off = BacktestService.SimulateTrade("2330", candles, 0, NoCost(r => r.HoldDays = 10), new HashSet<int> { 2 })!;
        Assert.Equal(ExitReason.Open, off.Reason);
    }

    [Fact]
    public void 不設持有天數_只靠其他條件出場_沒觸發就是未平倉()
    {
        var candles = Candles(Signal, (100, 102, 99, 101), (101, 103, 100, 102), (103, 104, 100, 101), (104, 106, 103, 105));
        // 只啟用停損 5%：價格都沒跌破 → 一直持有到資料結束，未平倉
        var open = BacktestService.SimulateTrade("2330", candles, 0, NoCost(r => { r.HoldDays = null; r.StopLossPct = 5; }))!;
        Assert.True(open.IsOpen);

        // 同樣不設持有天數，但價格跌破停損價 → 觸發停損
        var hit = Candles(Signal, (100, 102, 99, 101), (101, 103, 90, 92));
        var stopped = BacktestService.SimulateTrade("2330", hit, 0, NoCost(r => { r.HoldDays = null; r.StopLossPct = 5; }))!;
        Assert.Equal((ExitReason.StopLoss, 95.0), (stopped.Reason, stopped.ExitPrice));
    }

    [Fact]
    public void 訊號是最後一天_沒有進場_資料不夠持有就是未平倉()
    {
        var candles = Candles(Signal, (100, 102, 99, 101), (101, 103, 100, 102));
        Assert.Null(BacktestService.SimulateTrade("2330", candles, 2, NoCost()));

        var open = BacktestService.SimulateTrade("2330", candles, 0, NoCost(r => r.HoldDays = 5))!;
        Assert.True(open.IsOpen);
        Assert.Equal(("2026-01-03", 102.0), (open.ExitDate, open.ExitPrice));   // 以最後收盤估算
    }

    private static BacktestTrade T(string exit, double net, int hold = 5, string entry = "2026-01-02") =>
        new() { StockId = "2330", EntryDate = entry, ExitDate = exit, NetReturnPct = net, GrossReturnPct = net, HoldTradingDays = hold, Reason = ExitReason.Time };

    [Fact]
    public void 績效統計()
    {
        var trades = new[] { T("2026-02-01", 10), T("2026-02-02", -4), T("2026-02-03", 6), T("2026-02-04", -2) };
        var s = BacktestService.Summarize(trades);

        Assert.Equal((4, 2), (s.Count, s.Wins));
        Assert.Equal(50.0, s.WinRate);
        Assert.Equal(2.5, s.AvgReturn);
        Assert.Equal(2.0, s.MedianReturn);                // (−2 與 6 的平均)
        Assert.Equal((8.0, -3.0), (s.AvgWin, s.AvgLoss));
        Assert.Equal(8.0 / 3.0, s.PayoffRatio!.Value, 6);
        Assert.Equal(16.0 / 6.0, s.ProfitFactor!.Value, 6);
        Assert.Equal((10.0, -4.0, 10.0), (s.MaxWin, s.MaxLoss, s.TotalReturn));
    }

    [Fact]
    public void 沒有虧損時獲利因子與賺賠比為空()
    {
        var s = BacktestService.Summarize(new[] { T("2026-02-01", 3), T("2026-02-02", 5) });
        Assert.Null(s.ProfitFactor);
        Assert.Null(s.PayoffRatio);
        Assert.Equal(0, BacktestService.Summarize(Array.Empty<BacktestTrade>()).Count);
    }

    [Fact]
    public void 累積報酬曲線與最大回落_同一天出場先加總()
    {
        var trades = new[] { T("2026-02-01", 10), T("2026-02-02", -4), T("2026-02-02", -3), T("2026-02-03", -5), T("2026-02-04", 8) };
        var curve = BacktestService.EquityCurve(trades, out double drawdown);

        Assert.Equal(new[] { 10.0, 3.0, -2.0, 6.0 }, curve.Select(p => p.Cumulative));
        Assert.Equal(12.0, drawdown);   // 前高 10 → 低點 −2
    }

    [Fact]
    public void 報酬分布_每2百分比一格_兩端併格()
    {
        var bins = BacktestService.Histogram(new[] { T("d", -25), T("d", -20), T("d", -0.5), T("d", 0), T("d", 1.9), T("d", 19.9), T("d", 20), T("d", 35) });

        Assert.Equal(22, bins.Count);
        Assert.Equal(("≤ -20%", 2), (bins[0].Label, bins[0].Count));
        Assert.Equal(("-2~0%", 1), (bins[10].Label, bins[10].Count));   // −0.5
        Assert.Equal(("0~2%", 2), (bins[11].Label, bins[11].Count));    // 0、1.9
        Assert.Equal(1, bins[20].Count);                                  // 18~20%：19.9
        Assert.Equal(("≥ 20%", 2), (bins[21].Label, bins[21].Count));
        Assert.True(bins[10].IsLoss);
        Assert.False(bins[11].IsLoss);
        Assert.Equal(8, bins.Sum(b => b.Count));
    }

    [Fact]
    public void Simulate_未平倉與無法進場不計入統計()
    {
        var candles = Candles(Signal, (100, 105, 99, 102), (102, 108, 101, 106), (106, 112, 105, 110), (110, 115, 109, 114), (114, 116, 112, 115));
        var scan = new PatternScanResult { StocksWithoutData = new() };
        PatternMatch M(int index) => new() { StockId = "2330", PatternName = "紅三兵", SignalDate = candles[index].Date, WindowStart = index, SignalIndex = 0, Strength = 0.5, IsBullish = true };
        scan.Matches.AddRange(new[] { M(0), M(4), M(5) });
        scan.FullCandles["2330"] = candles;

        var result = BacktestService.Simulate(scan, NoCost());

        Assert.Equal(3, result.SignalCount);
        Assert.Equal(1, result.NoEntryCount);        // index 5 是最後一天
        Assert.Equal(1, result.OpenCount);           // index 4 → 進場 index 5，持有 3 日資料不夠
        Assert.Equal(1, result.Stats.Count);         // 只有 index 0 那筆已出場
        Assert.Equal(new[] { "2026-01-06", "2026-01-02" }, result.Trades.Select(t => t.EntryDate));   // 進場日由新到舊
        Assert.Equal(new[] { "2026" }, result.Yearly.Select(y => y.Year));
    }
}

public class BacktestRunTests
{
    private sealed class FakeScan : IPatternScanService
    {
        public List<IReadOnlyList<(ICandlePattern Pattern, PatternParameterValues Values)>> Calls { get; } = new();
        public List<IEnumerable<string>> StockCalls { get; } = new();

        public Task<PatternScanResult> ScanAsync(IEnumerable<string> stockIds, ICandlePattern pattern, PatternParameterValues values, int daysBefore = 10, int daysAfter = 20, IEnumerable<int>? horizons = null, IndicatorSettings? indicators = null, bool adjusted = false, long? minVolumeLots = null, string? dateFrom = null, string? dateTo = null, int? recentDays = null, TechnicalConditions? technical = null, double minStrength = 0, int breakoutDays = 0) =>
            throw new NotSupportedException();

        public Task<PatternScanResult> ScanManyAsync(IEnumerable<string> stockIds, IReadOnlyList<(ICandlePattern Pattern, PatternParameterValues Values)> patterns, int daysBefore = 10, int daysAfter = 20, IEnumerable<int>? horizons = null, IndicatorSettings? indicators = null, bool adjusted = false, long? minVolumeLots = null, string? dateFrom = null, string? dateTo = null, int? recentDays = null, TechnicalConditions? technical = null, double minStrength = 0, int breakoutDays = 0)
        {
            Calls.Add(patterns);
            StockCalls.Add(stockIds.ToList());
            var candles = Enumerable.Range(0, 6).Select(i => new StockDataPoint
            {
                Date = new DateTime(2026, 1, 1).AddDays(i).ToString("yyyy-MM-dd"), Open = 100 + i, High = 101 + i, Low = 99 + i, Close = 100 + i, Volume = 1000
            }).ToList();
            var result = new PatternScanResult();
            bool bull = patterns[0].Pattern.Direction == PatternDirection.Bullish;
            // 多頭：index 0 有訊號；空頭：index 2 有訊號
            int signal = bull ? 0 : 2;
            result.Matches.Add(new PatternMatch { StockId = "2330", PatternName = patterns[0].Pattern.Name, IsBullish = bull, WindowStart = signal, SignalIndex = 0, SignalDate = candles[signal].Date });
            result.FullCandles["2330"] = candles;
            return Task.FromResult(result);
        }
    }

    private static ScanRequest Request()
    {
        var bull = new BullishEngulfingPattern();
        var bear = new ThreeBlackCrowsPattern();
        return new ScanRequest(new List<string> { "2330", "2317" },
            new() { (bull, PatternParameterValues.FromDefaults(bull.Parameters)), (bear, PatternParameterValues.FromDefaults(bear.Parameters)) },
            new() { (bear, PatternParameterValues.FromDefaults(bear.Parameters)) },
            null, null, null, null, new TechnicalConditions(), 0, 0, false, new IndicatorSettings());
    }

    [Fact]
    public async Task 進場訊號只用多頭型態_沒開反向出場就不再掃空頭()
    {
        var fake = new FakeScan();
        var result = await new BacktestService(fake).RunAsync(Request(), new BacktestRules { HoldDays = 2 });

        var call = Assert.Single(fake.Calls);
        Assert.Equal("bullish-engulfing", Assert.Single(call).Pattern.Key);
        Assert.Equal(1, result.Stats.Count);
        Assert.Equal("2026-01-02", result.Trades[0].EntryDate);
        Assert.Equal("2026-01-03", result.Trades[0].ExitDate);   // 持有 2 日
    }

    [Fact]
    public async Task 反向出場_再掃一次空頭型態_只掃有訊號的股票()
    {
        var fake = new FakeScan();
        var result = await new BacktestService(fake).RunAsync(Request(), new BacktestRules { HoldDays = 5, ExitOnOpposite = true });

        Assert.Equal(2, fake.Calls.Count);
        Assert.Equal(PatternDirection.Bearish, fake.Calls[1][0].Pattern.Direction);
        Assert.Equal(new[] { "2330" }, fake.StockCalls[1]);
        var trade = Assert.Single(result.Trades);
        Assert.Equal((ExitReason.Opposite, "2026-01-04"), (trade.Reason, trade.ExitDate));   // 空頭訊號 index 2 → index 3 開盤賣
    }

    [Fact]
    public async Task 沒有多頭型態時回報錯誤()
    {
        var bear = new ThreeBlackCrowsPattern();
        var request = Request() with { Patterns = new() { (bear, PatternParameterValues.FromDefaults(bear.Parameters)) } };
        await Assert.ThrowsAsync<InvalidOperationException>(() => new BacktestService(new FakeScan()).RunAsync(request, new BacktestRules()));
    }
}

public class BacktestV2Tests
{
    private static List<StockDataPoint> Candles(params (double O, double H, double L, double C)[] bars) =>
        bars.Select((b, i) => new StockDataPoint
        {
            Date = new DateTime(2026, 1, 1).AddDays(i).ToString("yyyy-MM-dd"),
            Open = b.O, High = b.H, Low = b.L, Close = b.C, Volume = 1_000_000
        }).ToList();

    private static readonly (double, double, double, double) Signal = (99, 101, 98, 100);

    [Fact]
    public void 移動停損_從進場後最高價往下回落_盤中與跳空()
    {
        var rules = new BacktestRules { FeeDiscount = 0, HoldDays = 10, TrailingStopPct = 10 };

        // 進場日最高 120 → 隔天停損價 108；盤中最低 107 觸及 → 以 108 成交
        var intraday = Candles(Signal, (100, 120, 99, 118), (115, 116, 107, 110), (110, 111, 105, 108));
        var t1 = BacktestService.SimulateTrade("2330", intraday, 0, rules)!;
        Assert.Equal((ExitReason.TrailingStop, "2026-01-03"), (t1.Reason, t1.ExitDate));
        Assert.Equal(108.0, t1.ExitPrice, 6);

        // 開盤就跳空跌破 108 → 以開盤價 105 成交
        var gap = Candles(Signal, (100, 120, 99, 118), (105, 106, 100, 102));
        var t2 = BacktestService.SimulateTrade("2330", gap, 0, rules)!;
        Assert.Equal((ExitReason.TrailingStop, 105.0), (t2.Reason, t2.ExitPrice));

        // 進場當天用進場價算：進場價 100 → 停損價 90
        var first = Candles(Signal, (100, 101, 89, 92), (92, 93, 90, 91));
        var t3 = BacktestService.SimulateTrade("2330", first, 0, rules)!;
        Assert.Equal((ExitReason.TrailingStop, "2026-01-02"), (t3.Reason, t3.ExitDate));
        Assert.Equal(90.0, t3.ExitPrice, 6);
    }

    [Fact]
    public void 固定停損比移動停損高時_算固定停損()
    {
        var rules = new BacktestRules { FeeDiscount = 0, HoldDays = 10, StopLossPct = 5, TrailingStopPct = 20 };
        var candles = Candles(Signal, (100, 101, 94, 96), (96, 97, 90, 92));
        var trade = BacktestService.SimulateTrade("2330", candles, 0, rules)!;

        Assert.Equal((ExitReason.StopLoss, 95.0), (trade.Reason, trade.ExitPrice));   // 95 > 100 × 0.8
    }

    private static (PatternScanResult Scan, Dictionary<string, List<StockDataPoint>> Candles) Scan(params (string Stock, int Signal, double Strength, List<StockDataPoint> Candles)[] signals)
    {
        var scan = new PatternScanResult();
        foreach (var (stock, signal, strength, candles) in signals)
        {
            scan.Matches.Add(new PatternMatch { StockId = stock, PatternName = "紅三兵", SignalDate = candles[signal].Date, WindowStart = signal, SignalIndex = 0, Strength = strength, IsBullish = true });
            scan.FullCandles[stock] = candles;
        }
        return (scan, scan.FullCandles);
    }

    private static BacktestRules Rules(Action<CapitalRules>? configure = null)
    {
        var capital = new CapitalRules { InitialCapital = 1_000_000, PositionPct = 10, MaxPositions = 10, LotSize = 1 };
        configure?.Invoke(capital);
        return new BacktestRules { FeeDiscount = 0, HoldDays = 3, Capital = capital };
    }

    [Fact]
    public void 資金模擬_股數與損益手算()
    {
        // 進場 100、第 3 天收盤 110 賣；預算 1,000,000 × 10% = 100,000
        var candles = Candles(Signal, (100, 105, 99, 102), (102, 108, 101, 106), (106, 112, 105, 110), (110, 111, 109, 110));
        var (scan, _) = Scan(("2330", 0, 0.5, candles));
        var result = BacktestService.Simulate(scan, Rules());

        var trade = Assert.Single(result.Trades);
        // 1000 股要 100,000 + 最低手續費 1 元 > 預算 → 999 股：買 99,900 + 1；賣 109,890 − 1 − 稅 329.67
        Assert.Equal(999, trade.Shares);
        Assert.Equal(109_890 - 1 - 329.67 - (99_900 + 1), trade.Pnl, 2);
        var cap = result.Capital!;
        Assert.Equal(1, cap.Executed);
        Assert.Equal(1_000_000 + trade.Pnl, cap.FinalEquity, 0);
        Assert.Equal(cap.FinalEquity / 1_000_000 * 100 - 100, cap.TotalReturnPct, 1);
        Assert.Equal(0, cap.OpenPositions);
    }

    [Fact]
    public void 資金模擬_資產曲線只畫到最後一筆部位出場_之後的資料不延伸()
    {
        var candles = Candles(Signal, (100, 105, 99, 102), (102, 108, 101, 106), (106, 112, 105, 110), (110, 111, 109, 110), (110, 111, 109, 110));
        var (scan, _) = Scan(("2330", 0, 0.5, candles));
        var result = BacktestService.Simulate(scan, Rules());

        var trade = Assert.Single(result.Trades);
        Assert.Equal(trade.ExitDate, result.Capital!.Curve[^1].Date);   // 出場後還有 2 天資料，但曲線不再往後畫
    }

    [Fact]
    public void 資金模擬_持股上限_同一天依強度先買_賣出的錢隔天才能用()
    {
        var a = Candles(Signal, (100, 105, 99, 102), (102, 108, 101, 106), (106, 112, 105, 110), (110, 111, 109, 110), (110, 111, 109, 110), (110, 111, 109, 110));
        var b = Candles(Signal, (100, 105, 99, 102), (102, 108, 101, 106), (106, 112, 105, 110), (110, 111, 109, 110), (110, 111, 109, 110), (110, 111, 109, 110));
        var c = Candles((99, 101, 98, 100), (100, 105, 99, 102), (102, 108, 101, 106), (106, 112, 105, 110), (110, 111, 109, 110), (110, 111, 109, 110));
        // A、B 同一天 (index 1) 進場，強度 B 較高；持股上限 1 → 只買 B。C 在 index 3 訊號、隔天 (index 4) 進場，
        // 但 B 出場日 = index 3 (持有 3 日)，賣出的錢隔天 (index 4) 才能用 → C 這天就能進場
        var (scan, _) = Scan(("AAAA", 0, 0.4, a), ("BBBB", 0, 0.9, b), ("CCCC", 3, 0.5, c));
        var result = BacktestService.Simulate(scan, Rules(c => c.MaxPositions = 1));

        var byStock = result.Trades.ToDictionary(t => t.StockId);
        Assert.True(byStock["BBBB"].Shares > 0);
        Assert.Equal(("持股已達上限", 0), (byStock["AAAA"].Skipped, byStock["AAAA"].Shares));
        Assert.True(byStock["CCCC"].Shares > 0);
        Assert.Equal((2, 1), (result.Capital!.Executed, result.Capital.SkippedMaxPositions));
    }

    [Fact]
    public void 資金模擬_固定金額與固定股數()
    {
        var candles = Candles(Signal, (100, 105, 99, 102), (102, 108, 101, 106), (106, 112, 105, 110), (110, 111, 109, 110));
        var (scan, _) = Scan(("2330", 0, 0.5, candles));

        // 固定金額 50,000：進場價 100、手續費最低 1 元 → 499 股 (49,900 + 1 ≤ 50,000；500 股要 50,001)
        var amount = BacktestService.Simulate(scan, Rules(c => { c.Sizing = PositionSizing.FixedAmount; c.FixedAmount = 50_000; }));
        Assert.Equal(499, Assert.Single(amount.Trades).Shares);

        // 固定股數 300：不看資產比例，剛好 300 股
        var shares = BacktestService.Simulate(scan, Rules(c => { c.Sizing = PositionSizing.FixedShares; c.FixedShares = 300; }));
        Assert.Equal(300, Assert.Single(shares.Trades).Shares);

        // 固定股數買不起 (本金 10,000 < 300 股 × 100)：略過，不會減量去買
        var poor = BacktestService.Simulate(scan, Rules(c => { c.Sizing = PositionSizing.FixedShares; c.FixedShares = 300; c.InitialCapital = 10_000; }));
        var skipped = Assert.Single(poor.Trades);
        Assert.Equal(("資金不足", 0), (skipped.Skipped, skipped.Shares));
    }

    [Fact]
    public void 資金模擬_賣出當天進場用不到那筆錢()
    {
        var a = Candles(Signal, (100, 105, 99, 102), (102, 108, 101, 106), (106, 112, 105, 110), (110, 111, 109, 110));
        // A 進場 index 1、出場 index 3；B 在 index 3 進場 (A 同一天才賣) → 持股上限 1 時被略過
        var b = Candles((99, 101, 98, 100), (100, 101, 99, 100), (100, 101, 99, 100), (100, 105, 99, 102), (102, 108, 101, 106));
        var (scan, _) = Scan(("AAAA", 0, 0.5, a), ("BBBB", 2, 0.5, b));
        var result = BacktestService.Simulate(scan, Rules(c => c.MaxPositions = 1));

        Assert.Equal("持股已達上限", result.Trades.Single(t => t.StockId == "BBBB").Skipped);
    }

    [Fact]
    public void 資金模擬_整張買不起就略過_資金不足()
    {
        var candles = Candles((1999, 2001, 1998, 2000), (2000, 2050, 1990, 2020), (2020, 2060, 2010, 2040), (2040, 2070, 2030, 2060));
        var (scan, _) = Scan(("2330", 0, 0.5, candles));
        var result = BacktestService.Simulate(scan, Rules(c => c.LotSize = 1000));   // 預算 10 萬，一張要 200 萬

        var trade = Assert.Single(result.Trades);
        Assert.Equal(("資金不足", 0), (trade.Skipped, trade.Shares));
        Assert.Equal((0, 1), (result.Capital!.Executed, result.Capital.SkippedNoCash));
        Assert.Equal(1_000_000, result.Capital.FinalEquity);
    }

    [Fact]
    public void 資金模擬_未平倉部位以收盤價計入期末資產()
    {
        var candles = Candles(Signal, (100, 105, 99, 102), (102, 108, 101, 106));
        var (scan, _) = Scan(("2330", 0, 0.5, candles));
        var result = BacktestService.Simulate(scan, Rules(c => c.PositionPct = 50));   // 持有 3 日，資料只有 2 根 → 未平倉

        var cap = result.Capital!;
        Assert.Equal(1, cap.OpenPositions);
        int shares = result.Trades[0].Shares;
        // 預算 500,000：買 4999 股 (5000 股含手續費超出預算)；期末市值 = 4999 × 106 (最後收盤)，不扣賣出成本
        Assert.Equal(4999, shares);
        Assert.Equal(1_000_000 - (shares * 100 + 1) + shares * 106, cap.FinalEquity, 0);
    }

    [Fact]
    public void 樣本內外切分()
    {
        var trades = new List<BacktestTrade>();
        var candles = Candles(Signal, (100, 105, 99, 102), (102, 108, 101, 106), (106, 112, 105, 110), (110, 111, 109, 110), (110, 112, 109, 111), (111, 113, 110, 112));
        var scan = new PatternScanResult();
        void Add(int index) => scan.Matches.Add(new PatternMatch { StockId = "2330", PatternName = "紅三兵", SignalDate = candles[index].Date, WindowStart = index, SignalIndex = 0, IsBullish = true });
        Add(0); Add(1); Add(2);
        scan.FullCandles["2330"] = candles;

        // 進場日 01-02 / 01-03 / 01-04；切分日 01-03 → 樣本內 1 筆、樣本外 2 筆
        var result = BacktestService.Simulate(scan, new BacktestRules { HoldDays = 2, SplitDate = "2026-01-03" });

        Assert.Equal("2026-01-03", result.SplitDate);
        Assert.Equal(1, result.InSample!.Count);
        Assert.Equal(2, result.OutSample!.Count);
        Assert.Null(BacktestService.Simulate(scan, new BacktestRules { HoldDays = 2 }).InSample);
    }
}
