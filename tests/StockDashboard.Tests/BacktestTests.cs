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
