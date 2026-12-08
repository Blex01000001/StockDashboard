using StockDashboard.Models;
using StockDashboard.Models.Backtest;
using StockDashboard.Models.Entities;
using StockDashboard.Services;

public class DividendArbitrageTests
{
    private static readonly BacktestRules NoCost = new() { FeeDiscount = 0, HoldDays = null };

    // 每天一根 K 棒 (開高低收都等於 priceOf)，2018-01-01 ~ 2024-12-31
    private static List<StockDataPoint> Candles(Func<DateTime, double> priceOf)
    {
        var list = new List<StockDataPoint>();
        for (var d = new DateTime(2018, 1, 1); d <= new DateTime(2024, 12, 31); d = d.AddDays(1))
        {
            double p = priceOf(d);
            list.Add(new StockDataPoint { Date = d.ToString("yyyy-MM-dd"), Open = p, High = p, Low = p, Close = p });
        }
        return list;
    }

    // 民國 107~112 年各一次年配現金股利 5 元，除息日在隔年 7 月 15 日 (例如 2019-07-15)；avg = 5 → 買進 ≤ 110、賣出 ≥ 150
    private static List<StockDividendEntity> AnnualDividends(string? exDate2024 = null)
    {
        var list = Enumerable.Range(2018, 6).Select(y => new StockDividendEntity { StockId = "X", Period = $"{y - 1911}年", CashDividend = 5, CashExDate = $"{y + 1}-07-15" }).ToList();
        if (exDate2024 != null) list.Add(new StockDividendEntity { StockId = "X", Period = "112年", CashDividend = 5, CashExDate = exDate2024 });
        return list;
    }

    private static List<BacktestTrade> Run(Func<DateTime, double> price, List<StockDividendEntity> dividends, DividendArbitrageOptions? opt = null) =>
        DividendArbitrage.Simulate("X", Candles(price), dividends, opt ?? new DividendArbitrageOptions(), NoCost)
            .Where(t => t.EntryDate.StartsWith("2024")).ToList();

    [Fact]
    public void 一月低於買進價_之後漲到賣出倍數_隔天開盤賣()
    {
        // 1/1 收盤 100 (≤ 110) → 1/2 開盤買；2/10 漲到 160 (≥ 150) → 2/11 開盤賣
        var t = Assert.Single(Run(d => d < new DateTime(2024, 2, 10) ? 100 : 160, AnnualDividends()));

        Assert.Equal(("2024-01-01", "2024-01-02", 100.0), (t.SignalDate, t.EntryDate, t.EntryPrice));
        Assert.Equal(("2024-02-11", ExitReason.PriceTarget), (t.ExitDate, t.Reason));
        Assert.Equal(DividendArbitrage.Name, t.PatternName);
    }

    [Fact]
    public void 沒漲到賣出倍數_預估除息日前5天收盤強制賣出()
    {
        // 去年 (2023) 除息日 7/15 → 預估 2024-07-15，提早 5 天 = 7/10 收盤
        var t = Assert.Single(Run(_ => 100, AnnualDividends()));

        Assert.Equal(("2024-07-10", ExitReason.BeforeExDividend), (t.ExitDate, t.Reason));
        Assert.Equal(100.0, t.ExitPrice);
    }

    [Fact]
    public void 一到三月收盤都沒低於買進價_不交易()
    {
        Assert.Empty(Run(d => d < new DateTime(2024, 4, 1) ? 120 : 100, AnnualDividends()));
    }

    [Fact]
    public void 今年已經除息就不再買()
    {
        // 今年 2/1 就除息；除息後價格低於買進價也不買 (買進價 110，除息後才跌到 100)
        Assert.Empty(Run(d => d < new DateTime(2024, 2, 5) ? 120 : 100, AnnualDividends("2024-02-01")));
    }

    [Fact]
    public void 季配股票不做()
    {
        var div = Enumerable.Range(2018, 6).SelectMany(y => Enumerable.Range(1, 4).Select(q =>
            new StockDividendEntity { StockId = "X", Period = $"{y - 1911}年第{q}季", CashDividend = 1.25, CashExDate = $"{y + 1}-0{q * 2 - 1}-15" })).ToList();
        Assert.Empty(Run(_ => 10, div));
    }

    [Fact]
    public void 股利不足三年不做()
    {
        Assert.Empty(Run(_ => 100, AnnualDividends().Where(d => d.Period is "111年" or "112年").ToList()));
    }

    [Fact]
    public void 實際除息日比預估早_持有過除息會領到股利()
    {
        // 今年實際 7/8 除息 (預估 7/15、強制賣出 7/10)：持有期間領到 5 元；價格不變 → 賣出金額 = 100 + 5
        var t = Assert.Single(Run(_ => 100, AnnualDividends("2024-07-08")));

        Assert.Equal(105.0, t.ExitPrice);
        Assert.Equal(DividendArbitrage.NameHeldThroughEx, t.PatternName);
    }

    [Fact]
    public void 日期範圍外不進場()
    {
        var trades = DividendArbitrage.Simulate("X", Candles(_ => 100), AnnualDividends(), new DividendArbitrageOptions(), NoCost, dateFrom: "2024-02-01");
        var t = Assert.Single(trades, x => x.EntryDate.StartsWith("2024"));
        Assert.Equal("2024-02-02", t.EntryDate);   // 2/1 收盤訊號、2/2 開盤買
    }
}
