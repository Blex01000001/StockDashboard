using StockDashboard.Models;
using StockDashboard.Models.Entities;
using StockDashboard.Models.Patterns;
using StockDashboard.Services;

namespace StockDashboard.Tests;

public class GapDetectorTests
{
    private static StockDataPoint C(string date, double low, double high) =>
        new() { Date = date, Open = low, High = high, Low = low, Close = high, Volume = 1 };

    [Fact]
    public void 向上缺口_沒回補_回傳缺口區間為前一天最高到當天最低()
    {
        var candles = new[] { C("d1", 100, 101), C("d2", 103, 105), C("d3", 104, 106) };   // d2 最低 103 > d1 最高 101

        var gap = Assert.Single(GapDetector.Detect(candles, 0.3));

        Assert.True(gap.IsUp);
        Assert.Equal(("d2", 101.0, 103.0), (gap.Date, gap.Bottom, gap.Top));
    }

    [Fact]
    public void 向下缺口_區間為當天最高到前一天最低()
    {
        var candles = new[] { C("d1", 100, 101), C("d2", 95, 97), C("d3", 94, 96) };

        var gap = Assert.Single(GapDetector.Detect(candles, 0.3));

        Assert.False(gap.IsUp);
        Assert.Equal(("d2", 97.0, 100.0), (gap.Date, gap.Bottom, gap.Top));
    }

    [Fact]
    public void 之後完全穿過缺口_算已回補_不列出()
    {
        var candles = new[] { C("d1", 100, 101), C("d2", 103, 105), C("d3", 100.5, 104) };   // d3 最低 100.5 <= 101：回補

        Assert.Empty(GapDetector.Detect(candles, 0.3));
    }

    [Fact]
    public void 部分回補_未回補區間縮小()
    {
        var candles = new[] { C("d1", 100, 101), C("d2", 105, 107), C("d3", 103, 106) };   // d3 最低 103：缺口 [101,105] → [101,103]

        var gap = Assert.Single(GapDetector.Detect(candles, 0.3));
        Assert.Equal((101.0, 103.0), (gap.Bottom, gap.Top));

        var down = Detect_down_partial();
        Assert.Equal((99.0, 100.0), (down.Bottom, down.Top));   // 向下缺口 [97,100]，後來從下方漲到 99 → 補掉 97~99，剩 [99,100]
    }

    private static GapZone Detect_down_partial() =>
        Assert.Single(GapDetector.Detect(new[] { C("d1", 100, 101), C("d2", 95, 97), C("d3", 96, 99) }, 0.3));

    [Fact]
    public void 缺口太小不算_門檻以前一天價格的百分比()
    {
        var candles = new[] { C("d1", 100, 100), C("d2", 100.2, 101) };   // 缺口 0.2%

        Assert.Empty(GapDetector.Detect(candles, 0.3));
        Assert.Single(GapDetector.Detect(candles, 0.1));
    }

    [Fact]
    public void 沒有缺口或資料不足_回傳空清單()
    {
        Assert.Empty(GapDetector.Detect(Array.Empty<StockDataPoint>()));
        Assert.Empty(GapDetector.Detect(new[] { C("d1", 100, 101) }));
        Assert.Empty(GapDetector.Detect(new[] { C("d1", 100, 102), C("d2", 101, 103) }));   // 區間重疊
    }
}

public class RangeMeasureTests
{
    private static PatternCandle C(string date, double close) => new() { Date = date, Open = close, High = close, Low = close, Close = close };

    // 100 → 120 (高點) → 90 (谷底) → 108 (終點)
    private static readonly PatternCandle[] Wave =
        { C("d1", 100), C("d2", 110), C("d3", 120), C("d4", 100), C("d5", 90), C("d6", 108) };

    [Fact]
    public void 區間漲跌點數_百分比_交易日數含首尾()
    {
        var s = RangeMeasure.Measure(Wave, 0, 5)!;

        Assert.Equal(("d1", "d6"), (s.StartDate, s.EndDate));
        Assert.Equal((8.0, 8.0, 6), (s.ChangePoints, s.ChangePct, s.TradingDays));
    }

    [Fact]
    public void 最大回撤_從區間內最高點到之後最低點_並算從谷底的修復幅度()
    {
        var s = RangeMeasure.Measure(Wave, 0, 5)!;

        Assert.Equal(-25.0, s.MaxDrawdownPct);              // 120 → 90
        Assert.Equal(-30.0, s.MaxDrawdownPoints);
        Assert.Equal(("d3", "d5"), (s.DrawdownPeakDate, s.DrawdownTroughDate));
        Assert.Equal(20.0, s.ReboundPct);                   // 90 → 108
    }

    [Fact]
    public void 兩點順序顛倒也一樣_超出範圍夾回()
    {
        var forward = RangeMeasure.Measure(Wave, 1, 4)!;
        var reversed = RangeMeasure.Measure(Wave, 4, 1)!;
        Assert.Equal((forward.StartDate, forward.EndDate, forward.ChangePct), (reversed.StartDate, reversed.EndDate, reversed.ChangePct));

        var clamped = RangeMeasure.Measure(Wave, -5, 99)!;
        Assert.Equal(("d1", "d6", 6), (clamped.StartDate, clamped.EndDate, clamped.TradingDays));
    }

    [Fact]
    public void 區間內一路上漲_沒有回撤()
    {
        var s = RangeMeasure.Measure(Wave, 0, 2)!;

        Assert.Equal((20.0, 3), (s.ChangePct, s.TradingDays));
        Assert.Null(s.MaxDrawdownPct);
        Assert.Null(s.ReboundPct);
    }

    [Fact]
    public void 單一根_漲跌為0_沒有資料回傳null()
    {
        var s = RangeMeasure.Measure(Wave, 2, 2)!;
        Assert.Equal((0.0, 1), (s.ChangePct, s.TradingDays));
        Assert.Null(RangeMeasure.Measure(Array.Empty<PatternCandle>(), 0, 1));
    }
}

public sealed class StockPeriodTests : IDisposable
{
    private readonly TempSqliteDb _db = new();
    public void Dispose() => _db.Dispose();

    private static InstitutionalDailyEntity Inst(string date, long? foreign, long? total, double? pct = null) =>
        new() { StockId = "2330", TradeDate = date, ForeignNet = foreign, TotalNet = total, ForeignHoldingPct = pct };

    [Fact]
    public void 三大法人月線_買賣超期間內加總_持股比率取最後一筆_日期對到該月K棒()
    {
        var rows = new[] { Inst("2026-10-01", 100, 150, 70.1), Inst("2026-10-30", -30, -20, 70.5), Inst("2026-11-02", 5, null, null), Inst("2026-09-15", 9, 9, 60) };
        var monthDates = new[] { "2026-10-30", "2026-11-02" };   // 2026-09 不在顯示範圍

        var months = PeriodAggregator.AggregateInstitutional(rows, monthDates, ChartPeriod.Month);

        Assert.Equal(new[] { "2026-10-30", "2026-11-02" }, months.Select(m => m.TradeDate));
        Assert.Equal((70L, 130L, 70.5), (months[0].ForeignNet, months[0].TotalNet, months[0].ForeignHoldingPct));
        Assert.Equal((5L, (long?)null, (double?)null), (months[1].ForeignNet, months[1].TotalNet, months[1].ForeignHoldingPct));   // 全部是 null 的欄位維持 null
    }

    [Fact]
    public void 三大法人日線_原樣回傳()
    {
        var rows = new[] { Inst("2026-10-01", 1, 1) };
        Assert.Single(PeriodAggregator.AggregateInstitutional(rows, new[] { "2026-10-01" }, ChartPeriod.Day));
    }

    [Fact]
    public async Task 個股月線_先還原再合併_三大法人加總_事件對齊用的日線日期保留()
    {
        await StockDashboard.Repositories.DatabaseInitializer.InitializeAsync(_db.Configuration, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        var c = _db.Configuration;
        await new StockDashboard.Repositories.Implements.StockPriceRepository(c).UpsertPricesAsync(new[]
        {
            Price("2330", "2026-10-01", 100, 110, 90, 105, 1000), Price("2330", "2026-10-30", 106, 120, 100, 118, 2000),
            Price("2330", "2026-11-02", 118, 130, 117, 125, 500)
        });
        await new StockDashboard.Repositories.Implements.InstitutionalRepository(c).UpsertTradingAsync(new[] { Inst("2026-10-01", 10, 10), Inst("2026-10-30", 20, 20) });
        var service = new StockChartService(new StockDashboard.Repositories.Implements.StockPriceRepository(c), new StockDashboard.Repositories.Implements.StockNameRepository(c),
            new StockDashboard.Repositories.Implements.InstitutionalRepository(c), new StockDashboard.Repositories.Implements.OilPriceRepository(c),
            new StockDashboard.Repositories.Implements.MarketIndexRepository(c), new StockDashboard.Repositories.Implements.StockCorporateActionRepository(c));

        var data = await service.LoadAsync("2330", 0, new IndicatorSettings(), adjusted: false, period: ChartPeriod.Month);

        Assert.NotNull(data);
        Assert.Equal(ChartPeriod.Month, data!.Period);
        Assert.Equal(new[] { "2026-10-30", "2026-11-02" }, data.Candles.Select(x => x.Date));
        var october = data.Candles[0];
        Assert.Equal((100.0, 120.0, 90.0, 118.0, 3000L), (october.Open, october.High, october.Low, october.Close, october.Volume));
        Assert.Equal(30L, october.TotalNet);                                   // 兩天的買賣超加總
        Assert.Equal(new[] { "2026-10-01", "2026-10-30", "2026-11-02" }, data.DailyDates);
        Assert.Contains("月K", data.Label);
    }

    private static StockDailyPriceEntity Price(string id, string date, double o, double h, double l, double c, long volume) =>
        new() { StockId = id, TradeDate = date, OpenPrice = o, HighPrice = h, LowPrice = l, ClosePrice = c, Volume = volume };
}
