using StockDashboard.Models;
using StockDashboard.Models.Backtest;
using StockDashboard.Models.Entities;
using StockDashboard.Services;

public class ValueBacktestTests
{
    private static readonly BacktestRules NoCost = new() { FeeDiscount = 0, HoldDays = null };

    // 每天一根 K 棒 (開高低收都等於 priceOf)；weekdaysOnly = 只留週一到週五
    private static List<StockDataPoint> Candles(Func<DateTime, double> priceOf, string end = "2025-12-31", bool weekdaysOnly = false)
    {
        var list = new List<StockDataPoint>();
        for (var d = new DateTime(2018, 1, 1); d <= DateTime.Parse(end); d = d.AddDays(1))
        {
            if (weekdaysOnly && d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            double p = priceOf(d);
            list.Add(new StockDataPoint { Date = d.ToString("yyyy-MM-dd"), Open = p, High = p, Low = p, Close = p });
        }
        return list;
    }

    // 2018~2025 每季 EPS 2 (年 8)；overrides：指定 (年, 季) 的 EPS
    private static List<StockEpsEntity> Eps(Func<int, int, double?>? overrides = null) =>
        Enumerable.Range(2018, 8).SelectMany(y => Enumerable.Range(1, 4).Select(q =>
            new StockEpsEntity { StockId = "X", Year = y, Quarter = q, Eps = overrides?.Invoke(y, q) ?? 2 })).ToList();

    // 民國 107~112 年 (2018~2023) 各發 5 元，除息日在隔年 7/15 (2019-07-15 … 2024-07-15)；平均 5 → 買進 ≤ 110、賣出 ≥ 150
    private static List<StockDividendEntity> Dividends(params StockDividendEntity[] extra) =>
        Enumerable.Range(2018, 6).Select(y => new StockDividendEntity { StockId = "X", Period = $"{y - 1911}年", CashDividend = 5, CashExDate = $"{y + 1}-07-15" })
            .Concat(extra).ToList();

    private static List<BacktestTrade> Run(Func<DateTime, double> price, List<StockEpsEntity>? eps = null, List<StockDividendEntity>? dividends = null,
        ValueBacktestOptions? opt = null, string end = "2025-12-31", bool weekdaysOnly = false) =>
        ValueBacktest.Simulate("X", Candles(price, end, weekdaysOnly), eps ?? Eps(), dividends ?? Dividends(), opt ?? new ValueBacktestOptions(), NoCost)
            .Where(t => t.SignalDate.StartsWith("2024")).ToList();

    [Fact]
    public void Q4進場_隔天開盤買_預估除息前5天收盤賣()
    {
        var t = Assert.Single(Run(_ => 100));

        Assert.Equal(("2024-11-15", "2024-11-16", 100.0), (t.SignalDate, t.EntryDate, t.EntryPrice));
        // 預估除息日 = 進場前一年內最早的除息日 2024-07-15 + 1 年；前 5 天 = 2025-07-10
        Assert.Equal(("2025-07-10", ExitReason.BeforeExDividend), (t.ExitDate, t.Reason));
        Assert.StartsWith(ValueBacktest.Name, t.PatternName);
    }

    [Fact]
    public void 進場日定在1115以後_Q3財報申報期限1114之後()
    {
        Assert.Equal("11-15", ValueBacktest.EntryMonthDay);
        // 2025-11-15 是週六 → 訊號日順延到下一個交易日 11-17
        var withEx2025 = Dividends(new StockDividendEntity { StockId = "X", Period = "113年", CashDividend = 5, CashExDate = "2025-07-15" });   // 讓 2025 年也能預估除息日
        var t = ValueBacktest.Simulate("X", Candles(_ => 100, "2026-12-31", weekdaysOnly: true), Eps(), withEx2025, new ValueBacktestOptions(), NoCost)
            .Single(x => x.SignalDate.StartsWith("2025"));
        Assert.Equal("2025-11-17", t.SignalDate);
    }

    [Fact]
    public void 近四季EPS只用前一年Q4加當年Q1到Q3_看不到當年Q4與未來()
    {
        var visible = ValueBacktest.VisibleEps(Eps(), 2025);
        Assert.DoesNotContain(visible, e => e.Year > 2025 || (e.Year == 2025 && e.Quarter == 4));
        Assert.Contains(visible, e => e.Year == 2024 && e.Quarter == 4);
        Assert.Equal(new[] { (2024, 4), (2025, 1), (2025, 2), (2025, 3) }, visible.Where(e => e.Year * 4 + e.Quarter >= 2024 * 4 + 4).OrderBy(e => e.Year * 4 + e.Quarter).Select(e => (e.Year, e.Quarter)));
    }

    [Fact]
    public void 改動進場日之後才公布的EPS_不影響當年的進場決定()
    {
        // 2024 Q4 起 EPS 變成 −100 (進場當下不可能知道)：2024-11-15 的決定要和原本完全一樣
        var baseline = Run(_ => 100);
        var future = Run(_ => 100, Eps((y, q) => y * 4 + q >= 2024 * 4 + 4 ? -100 : null));
        var t = Assert.Single(future);
        Assert.Equal((baseline[0].EntryDate, baseline[0].ExitDate, baseline[0].PatternName), (t.EntryDate, t.ExitDate, t.PatternName));

        // 但當年 Q3 (已公布) 改了就會影響：2024 Q1~Q3 虧損 → 近四季 EPS ≤ 0 → 不進場
        Assert.Empty(Run(_ => 100, Eps((y, q) => y == 2024 && q <= 3 ? -5 : null)));
    }

    [Fact]
    public void 股利只用前一年以前_進場後才決議的股利和未來除息日不影響結果()
    {
        var baseline = Run(_ => 100);
        // 2024 年度股利 (民國 113 年) 在 2025 年才決議，高達 100 元；除息日 2025-03-01 在進場之後
        var future = Dividends(new StockDividendEntity { StockId = "X", Period = "113年", CashDividend = 100, CashExDate = "2025-03-01" });
        var t = Assert.Single(Run(_ => 100, dividends: future));
        // 買進價若被未來股利拉高會變成「更便宜」；這裡用買進倍數 1 倍驗證：平均股利仍是 5 → 買進價 5，100 買不進去
        Assert.Empty(Run(_ => 100, dividends: future, opt: new ValueBacktestOptions { BuyMultiple = 1, SellMultiple = 2 }));
        // 預估除息日也只看進場前已發生的除息日 (2024-07-15)，不受 2025-03-01 影響
        Assert.Equal(baseline[0].ExitDate, t.ExitDate);
        Assert.Equal(new DateTime(2025, 7, 15), ValueBacktest.EstimateNextExDate(future, "2024-11-15"));
    }

    [Fact]
    public void 預估除息日_季配取最早的下一次()
    {
        var quarterly = new[] { "2024-01-10", "2024-04-10", "2024-07-10", "2024-10-10" }
            .Select(d => new StockDividendEntity { StockId = "X", Period = "112年第4季", CashDividend = 1, CashExDate = d }).ToList();
        // 進場 2024-11-15：一年內的除息日 +1 年 = 2025-01-10、04-10、07-10、10-10 → 最早的 2025-01-10
        Assert.Equal(new DateTime(2025, 1, 10), ValueBacktest.EstimateNextExDate(quarterly, "2024-11-15"));
        Assert.Null(ValueBacktest.EstimateNextExDate(quarterly, "2026-11-15"));   // 一年內沒除過息 → 無法預估
    }

    [Fact]
    public void 收盤高於買進價不進場()
    {
        Assert.Empty(Run(_ => 111));              // 買進價 110
        Assert.Single(Run(_ => 110));             // 剛好等於算符合
    }

    [Fact]
    public void 本益比範圍_PE等於收盤除以N年平均EPS()
    {
        // 價格 100、平均 EPS 8 → PE 12.5
        Assert.Single(Run(_ => 100, opt: new ValueBacktestOptions { PeMin = 12.5, PeMax = 12.5 }));
        Assert.Empty(Run(_ => 100, opt: new ValueBacktestOptions { PeMin = 12.6 }));
        Assert.Empty(Run(_ => 100, opt: new ValueBacktestOptions { PeMax = 12.4 }));
    }

    [Fact]
    public void 報酬門檻_兩種報酬算法()
    {
        // 2024 Q1~Q3 EPS 4：近四季 = 2 + 12 = 14；配發率 5 ÷ 8 = 62.5% → 估算股利 8.75、估算報酬 = 8.75×30÷100 − 1 = 162.5%；N 年平均報酬 = 150÷100 − 1 = 50%
        var eps = Eps((y, q) => y == 2024 && q <= 3 ? 4 : null);
        Assert.Empty(Run(_ => 100, eps, opt: new ValueBacktestOptions { MinReturnPct = 100 }));
        Assert.Single(Run(_ => 100, eps, opt: new ValueBacktestOptions { MinReturnPct = 100, ReturnMode = ValueReturnMode.EstimatedTtm }));
        Assert.Single(Run(_ => 100, eps, opt: new ValueBacktestOptions { MinReturnPct = 162.5, ReturnMode = ValueReturnMode.EstimatedTtm }));   // 下限含等於
        Assert.Empty(Run(_ => 100, eps, opt: new ValueBacktestOptions { MinReturnPct = 162.6, ReturnMode = ValueReturnMode.EstimatedTtm }));
        Assert.Empty(Run(_ => 100, eps, opt: new ValueBacktestOptions { MaxReturnPct = 49 }));          // 上限：平均股利報酬 50% 超過
        Assert.Single(Run(_ => 100, eps, opt: new ValueBacktestOptions { MinReturnPct = 50, MaxReturnPct = 50 }));
        Assert.Single(Run(_ => 100, eps, opt: new ValueBacktestOptions { MinReturnPct = 49 }));
    }

    [Fact]
    public void 同日排序值是所選報酬算法的報酬_超過100也不會同分()
    {
        // N 年平均報酬 = 150 ÷ 100 − 1 = 50%；近四季估算報酬 162.5% (見上一個測試的 EPS)
        var eps = Eps((y, q) => y == 2024 && q <= 3 ? 4 : null);
        Assert.Equal(50.0, Assert.Single(Run(_ => 100, eps)).Strength, 6);
        Assert.Equal(162.5, Assert.Single(Run(_ => 100, eps, opt: new ValueBacktestOptions { ReturnMode = ValueReturnMode.EstimatedTtm })).Strength, 6);
    }

    [Fact]
    public void 持有期間收盤達賣出倍數價_隔天開盤賣()
    {
        // 2025-02-10 起漲到 160 (≥ 150)；2/10 收盤達標 → 2/11 開盤賣
        var t = Assert.Single(Run(d => d < new DateTime(2025, 2, 10) ? 100 : 160));
        Assert.Equal(("2025-02-11", ExitReason.PriceTarget, 160.0), (t.ExitDate, t.Reason, t.ExitPrice));
    }

    [Fact]
    public void 實際除息比預估早_持有期間領到的現金股利算進賣出金額()
    {
        var early = new StockDividendEntity { StockId = "X", Period = "113年", CashDividend = 3, CashExDate = "2025-06-01" };
        var t = Assert.Single(Run(_ => 100, dividends: Dividends(early)));
        Assert.Equal("2025-07-10", t.ExitDate);          // 賣出日仍由預估決定，沒有因為「未來」的實際除息日而改變
        Assert.Equal(103.0, t.ExitPrice);
    }

    [Fact]
    public void 預估賣出日在資料結束之後_未平倉()
    {
        var t = Assert.Single(Run(_ => 100, end: "2025-03-31"));
        Assert.Equal(ExitReason.Open, t.Reason);
        Assert.True(t.IsOpen);
        Assert.Equal("2025-03-31", t.ExitDate);
    }

    [Fact]
    public void 進場日範圍只回測落在範圍內的年份()
    {
        var all = ValueBacktest.Simulate("X", Candles(_ => 100), Eps(), Dividends(), new ValueBacktestOptions { DateFrom = "2024-01-01", DateTo = "2024-12-31" }, NoCost);
        Assert.Equal("2024-11-15", Assert.Single(all).SignalDate);
    }

    [Fact]
    public void 沒有EPS或股利_不進場()
    {
        Assert.Empty(Run(_ => 100, eps: new List<StockEpsEntity>()));
        Assert.Empty(Run(_ => 100, dividends: new List<StockDividendEntity>()));
    }
}
