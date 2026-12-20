using StockDashboard.Models.Entities;
using StockDashboard.Services;

namespace StockDashboard.Tests;

public class HoldingPnlTests
{
    private static HoldingTradeEntity T(string date, string side, long shares, double price, double fee = 0, double tax = 0, int seq = 1, long id = 0) =>
        new() { Id = id, StockId = "006208", TradeDate = date, Side = side, Shares = shares, Price = price, Fee = fee, Tax = tax, Seq = seq };

    private static StockDividendEntity D(string period, double cash, string exDate, double stock = 0, string stockEx = "") =>
        new() { StockId = "006208", Period = period, CashDividend = cash, CashExDate = exDate, StockDividend = stock, StockExDate = stockEx };

    private static (string, double)[] Prices(params (string, double)[] p) => p;

    // 與討論時的範例一致：三次買進、一次賣出、三次股利，現價 120
    private static HoldingResult Example() => HoldingPnl.Calculate(
        new[]
        {
            T("2023-03-10", "B", 1000, 70, 100),
            T("2024-01-10", "B", 1000, 78, 111),
            T("2024-06-12", "S", 1000, 100, 142, 100),
            T("2025-04-10", "B", 1000, 90, 128),
        },
        new[] { D("112年第1季", 1.5, "2023-07-18"), D("113年第1季", 1.9, "2024-07-18"), D("114年第1季", 1.8, "2025-07-18") },
        Array.Empty<HoldingDividendOverrideEntity>(),
        Prices(("2023-03-10", 70), ("2024-06-12", 100), ("2025-12-01", 120)));

    [Fact]
    public void 範例_已實現_未實現_股利與總損益()
    {
        var s = Example().Summary;
        Assert.Equal(2000, s.Shares);
        Assert.Equal(29658.0, s.Realized, 1);       // 賣出淨額 99,758 − 最早一批成本 70,100 (FIFO)
        Assert.Equal(71761.0, s.Unrealized, 1);     // 240,000 − 剩餘兩批 168,239
        Assert.Equal(7000.0, s.Dividends, 2);       // 1000×1.5 + 1000×1.9 + 2000×1.8
        Assert.Equal(108419.0, s.TotalPnl, 1);
        Assert.Equal(238339.0, s.TotalInvested, 2);
        Assert.InRange(s.ReturnPct!.Value, 45.0, 46.0);
        Assert.InRange(s.XirrPct!.Value, 34, 35.5);   // 手算驗證：以 NPV=0 求解
    }

    [Fact]
    public void 股利_用除息日前一天收盤的持股_當天買進沒有_當天賣出還有()
    {
        var r = HoldingPnl.Calculate(
            new[]
            {
                T("2024-07-15", "B", 1000, 50),
                T("2024-07-17", "S", 500, 50),
                T("2024-07-18", "B", 1000, 50),      // 除息日才買：不算
            },
            new[] { D("113年第1季", 2, "2024-07-18") },
            Array.Empty<HoldingDividendOverrideEntity>(), Prices(("2024-07-20", 50)));
        var div = Assert.Single(r.Dividends);
        Assert.Equal(500, div.SharesHeld);
        Assert.Equal(1000, div.Cash, 2);

        var sameDaySell = HoldingPnl.Calculate(
            new[] { T("2024-07-15", "B", 1000, 50), T("2024-07-18", "S", 1000, 50) },
            new[] { D("113年第1季", 2, "2024-07-18") },
            Array.Empty<HoldingDividendOverrideEntity>(), Prices(("2024-07-20", 50)));
        Assert.Equal(2000, Assert.Single(sameDaySell.Dividends).Cash, 2);
    }

    [Fact]
    public void 股利手動修正_取代自動計算()
    {
        var r = HoldingPnl.Calculate(new[] { T("2024-01-02", "B", 1000, 50) }, new[] { D("113年第1季", 2, "2024-07-18") },
            new[] { new HoldingDividendOverrideEntity { StockId = "006208", ExDate = "2024-07-18", CashAmount = 1958 } },
            Prices(("2024-08-01", 50)));
        var div = Assert.Single(r.Dividends);
        Assert.Equal(2000, div.AutoCash, 2);
        Assert.Equal(1958, r.Summary.Dividends, 2);
    }

    [Fact]
    public void 配股_股數增加_總成本不變_平均成本下降()
    {
        var r = HoldingPnl.Calculate(new[] { T("2024-01-02", "B", 1000, 100) },
            new[] { D("112年", 0, "2024-07-18", 1, "2024-07-18") },   // 每股配 0.1 股
            Array.Empty<HoldingDividendOverrideEntity>(), Prices(("2024-08-01", 90.9)));
        Assert.Equal(100, Assert.Single(r.Dividends).StockSharesReceived);
        Assert.Equal(1100, r.Summary.Shares);
        Assert.Equal(100000, r.Summary.TotalCost, 2);
        Assert.Equal(100000.0 / 1100, r.Summary.AvgCost, 4);
    }

    [Fact]
    public void 期初庫存_算進成本與總投入_且當天除息前已持有()
    {
        var r = HoldingPnl.Calculate(new[] { T("2024-07-18", "O", 1000, 60) },
            new[] { D("113年第1季", 2, "2024-07-18") }, Array.Empty<HoldingDividendOverrideEntity>(), Prices(("2024-08-01", 70)));
        Assert.Equal(60000, r.Summary.TotalInvested, 2);
        Assert.Equal(2000, r.Summary.Dividends, 2);
        Assert.Equal(10000, r.Summary.Unrealized, 2);
    }

    [Fact]
    public void 同一天多筆_依序號計算平均成本()
    {
        var r = HoldingPnl.Calculate(
            new[] { T("2024-01-02", "B", 1000, 50, seq: 1, id: 1), T("2024-01-02", "S", 1000, 60, seq: 2, id: 2), T("2024-01-02", "B", 1000, 70, seq: 3, id: 3) },
            Array.Empty<StockDividendEntity>(), Array.Empty<HoldingDividendOverrideEntity>(), Prices(("2024-01-02", 70)));
        Assert.Equal(10000, r.Summary.Realized, 2);     // 先買 50 再賣 60，不受後面買 70 影響
        Assert.Equal(1000, r.Summary.Shares);
        Assert.Equal(70, r.Summary.AvgCost, 2);
    }

    [Fact]
    public void FIFO_賣出先扣最早買進的批次_配股成本為零()
    {
        var r = HoldingPnl.Calculate(
            new[] { T("2024-01-02", "B", 1000, 50, seq: 1, id: 1), T("2024-01-03", "B", 1000, 70, seq: 1, id: 2), T("2024-01-04", "D", 100, 0, seq: 1, id: 3),
                    T("2024-01-05", "S", 1500, 80, seq: 1, id: 4) },
            Array.Empty<StockDividendEntity>(), Array.Empty<HoldingDividendOverrideEntity>(), Prices(("2024-01-05", 80)));
        // 賣 1500 股：第一批 1000 股 (50,000) ＋ 第二批 500 股 (35,000)
        Assert.Equal(120000 - 85000, r.Summary.Realized, 2);
        Assert.Equal(600, r.Summary.Shares);
        Assert.Equal(35000, r.Summary.TotalCost, 2);   // 第二批剩 500 股的成本；配股 100 股成本 0
    }

    [Fact]
    public void 賣出超過持股_警告_且以持股為上限()
    {
        var r = HoldingPnl.Calculate(new[] { T("2024-01-02", "B", 1000, 50), T("2024-02-01", "S", 1500, 60) },
            Array.Empty<StockDividendEntity>(), Array.Empty<HoldingDividendOverrideEntity>(), Prices(("2024-02-01", 60)));
        Assert.Single(r.Warnings);
        Assert.Equal(0, r.Summary.Shares);
        Assert.Equal(10000, r.Summary.Realized, 2);
    }

    [Fact]
    public void 累積損益曲線_買賣與股利時跳階_其他日子跟著股價()
    {
        var r = HoldingPnl.Calculate(new[] { T("2024-01-02", "B", 1000, 50) },
            new[] { D("113年第1季", 2, "2024-01-04") }, Array.Empty<HoldingDividendOverrideEntity>(),
            Prices(("2023-12-29", 40), ("2024-01-02", 50), ("2024-01-03", 52), ("2024-01-04", 50), ("2024-01-05", 51)));
        Assert.Equal(new[] { "2024-01-02", "2024-01-03", "2024-01-04", "2024-01-05" }, r.Curve.Select(p => p.Date));   // 第一筆交易之前不畫
        Assert.Equal(new[] { 0.0, 2000, 2000, 3000 }, r.Curve.Select(p => p.Pnl));
    }

    [Fact]
    public void 全部賣出後仍保留最終損益_沒有未實現()
    {
        var r = HoldingPnl.Calculate(new[] { T("2024-01-02", "B", 1000, 50, 20), T("2024-03-01", "S", 1000, 60, 20, 30) },
            Array.Empty<StockDividendEntity>(), Array.Empty<HoldingDividendOverrideEntity>(), Prices(("2024-03-01", 60)));
        Assert.Equal(0, r.Summary.Shares);
        Assert.Equal(0, r.Summary.Unrealized, 2);
        Assert.Equal(9930, r.Summary.TotalPnl, 2);   // 賣 59,950 − 買 50,020
    }

    [Fact]
    public void Xirr_一年漲一成_約10趴_期間太短或只有單向現金流_回傳null()
    {
        var x = HoldingPnl.Xirr(new[] { ("2024-01-01", -100.0), ("2025-01-01", 110.0) });
        Assert.InRange(x!.Value, 9.9, 10.1);
        Assert.Null(HoldingPnl.Xirr(new[] { ("2024-01-01", -100.0), ("2024-01-10", 110.0) }));
        Assert.Null(HoldingPnl.Xirr(new[] { ("2024-01-01", -100.0), ("2025-01-01", -110.0) }));
    }

    [Theory]
    [InlineData("006208", "B", 1000, 70, 100, 0)]
    [InlineData("006208", "S", 1000, 100, 142, 100)]   // 142.5 → 142 (銀行家捨入，使用者可自己改)
    [InlineData("2330", "S", 1000, 1000, 1425, 3000)]
    [InlineData("2330", "B", 1, 10, 20, 0)]            // 最低手續費 20
    public void 預設手續費與證交稅(string id, string side, long shares, double price, double fee, double tax)
    {
        var (f, t) = HoldingPnl.DefaultCosts(id, side, shares, price);
        Assert.Equal((fee, tax), (f, t));
    }
    [Fact]
    public void 資產快照_最後一天的總損益等於摘要的總損益()
    {
        var r = Example();
        var last = r.Assets[^1];
        Assert.Equal(r.Summary.MarketValue, last.MarketValue, 2);
        Assert.Equal(r.Summary.TotalInvested, last.Invested, 2);
        Assert.Equal(r.Summary.TotalPnl, last.MarketValue + last.Proceeds + last.Dividends - last.Invested, 1);
        // 賣出當天：回收現金入帳、市值只剩 1000 股
        var sellDay = r.Assets.Single(a => a.Date == "2024-06-12");
        Assert.Equal(99758, sellDay.Proceeds, 2);
        Assert.Equal(100000, sellDay.MarketValue, 2);
    }

    [Fact]
    public void 資產快照_換股不重複計算本金_總損益不變()
    {
        // A 買 100 萬、賣出拿回 100 萬去買 B：淨投入本金仍是 100 萬，不是 200 萬
        var a = new List<HoldingAssetPoint> { new("2024-01-02", 1000000, 1000000, 0, 0), new("2024-01-03", 0, 1000000, 1000000, 0), new("2024-01-04", 0, 1000000, 1000000, 0) };
        var b = new List<HoldingAssetPoint> { new("2024-01-02", 0, 0, 0, 0), new("2024-01-03", 1000000, 1000000, 0, 0), new("2024-01-04", 1200000, 1000000, 0, 0) };
        var h = HoldingPnl.AlignAssets(new Dictionary<string, List<HoldingAssetPoint>> { ["A"] = a, ["B"] = b });
        int i = h.Dates.Count - 1;
        Assert.Equal(1000000, h.Total.Invested[i]);
        Assert.Equal(1200000, h.Total.TotalAssets(i));
        Assert.Equal(200000, h.Total.Pnl(i));
        // 單檔自己看：A 買進後出清，拿回 100 萬 → 淨投入本金 0
        Assert.Equal(0, h.Stocks[0].Invested[i]);
    }

    [Fact]
    public void 資產快照_淨投入本金_賣出就扣掉_可以為負()
    {
        var a = new List<HoldingAssetPoint> { new("2024-01-02", 100, 100, 0, 0), new("2024-01-03", 0, 100, 150, 0), new("2024-01-04", 0, 130, 150, 0) };
        var h = HoldingPnl.AlignAssets(new Dictionary<string, List<HoldingAssetPoint>> { ["A"] = a });
        Assert.Equal(new double[] { 100, -50, -20 }, h.Total.Invested);   // 累計買進 − 累計賣出
        Assert.Equal(new double[] { 100, 0, 0 }, new[] { h.Total.TotalAssets(0), h.Total.TotalAssets(1), h.Total.TotalAssets(2) });   // 總資產只有市值＋股利
    }

    [Fact]
    public void 資產快照_分層加總等於總損益_含部分賣出與股利()
    {
        var r = Example();
        var h = HoldingPnl.AlignAssets(new Dictionary<string, List<HoldingAssetPoint>> { ["A"] = r.Assets });
        for (int i = 0; i < h.Dates.Count; i++)
            Assert.Equal(h.Total.Pnl(i), h.Total.RealizedAt(i) + h.Total.Unrealized(i) + h.Total.Dividends[i] - h.Total.InterestAt(i), 1);
        Assert.Equal(r.Summary.TotalPnl, h.Total.Pnl(h.Dates.Count - 1), 1);
    }

    [Fact]
    public void 資產快照_總損益百分比_和持股報酬率同一算法()
    {
        var r = Example();
        var h = HoldingPnl.AlignAssets(new Dictionary<string, List<HoldingAssetPoint>> { ["A"] = r.Assets });
        Assert.Equal(r.Summary.ReturnPct!.Value, h.Total.ReturnPct(h.Dates.Count - 1)!.Value, 1);
    }

    [Fact]
    public void 資產快照_多檔對齊日期並加總_缺的日子沿用前值()
    {
        var a = new List<HoldingAssetPoint> { new("2024-01-02", 100, 90, 0, 0), new("2024-01-04", 110, 90, 0, 0) };
        var b = new List<HoldingAssetPoint> { new("2024-01-03", 50, 50, 0, 0), new("2024-01-04", 60, 50, 0, 5) };
        var h = HoldingPnl.AlignAssets(new Dictionary<string, List<HoldingAssetPoint>> { ["A"] = a, ["B"] = b });
        Assert.Equal(new[] { "2024-01-02", "2024-01-03", "2024-01-04" }, h.Dates);
        Assert.Equal(new double[] { 100, 150, 170 }, h.Total.MarketValue);   // B 尚未持有時為 0，A 缺 01-03 沿用 100
        Assert.Equal(new double[] { 90, 140, 140 }, h.Total.Invested);
        Assert.Equal(35, h.Total.Pnl(2));   // 市值 170 + 股利 5 − 投入 140
    }

    private static HoldingTradeEntity M(string date, string side, long shares, double price) =>
        new() { StockId = "006208", TradeDate = date, Side = side, Shares = shares, Price = price, Margin = true };

    [Fact]
    public void 融資_只有自備款算投入_利息從總損益扣掉()
    {
        // 2024-01-01 融資買 1000 股 @100，借 60,000，年利率 6%；2025-01-01 (366 天) 股價 120
        var r = HoldingPnl.Calculate(new[] { M("2024-01-01", "B", 1000, 100) }, Array.Empty<StockDividendEntity>(),
            Array.Empty<HoldingDividendOverrideEntity>(), Prices(("2024-01-01", 100), ("2025-01-01", 120)), 0.06);
        var s = r.Summary;
        double interest = 60000 * 0.06 * 366 / 365.0;
        Assert.Equal(40000, s.TotalInvested, 2);
        Assert.Equal(interest, s.MarginInterest, 1);
        Assert.Equal(20000 - interest, s.TotalPnl, 1);
        Assert.Equal(60000 + interest, s.MarginDebt, 1);
        var last = r.Assets[^1];
        Assert.Equal(s.TotalPnl, last.MarketValue + last.Proceeds + last.Dividends - last.Liability - last.Invested, 1);
        Assert.Equal(s.TotalPnl, r.Curve[^1].Pnl, 1);
    }

    [Fact]
    public void 融資成數_自動算借款_改成數就跟著變()
    {
        var trades = new[] { M("2024-01-01", "B", 1000, 100) };
        var none = Array.Empty<HoldingDividendOverrideEntity>();
        var p = Prices(("2024-01-01", 100));
        var s60 = HoldingPnl.Calculate(trades, Array.Empty<StockDividendEntity>(), none, p, 0.045, 0.6).Summary;
        var s40 = HoldingPnl.Calculate(trades, Array.Empty<StockDividendEntity>(), none, p, 0.045, 0.4).Summary;
        Assert.Equal(40000, s60.TotalInvested, 2);
        Assert.Equal(60000, s40.TotalInvested, 2);
        Assert.Equal(60000, s60.MarginDebt, 2);
    }

    [Fact]
    public void 融資賣出_依比例還款與利息_拿回的是剩下的錢()
    {
        var r = HoldingPnl.Calculate(new[] { M("2024-01-01", "B", 1000, 100), M("2024-07-01", "S", 1000, 110) },
            Array.Empty<StockDividendEntity>(), Array.Empty<HoldingDividendOverrideEntity>(),
            Prices(("2024-01-01", 100), ("2024-07-01", 110), ("2024-12-31", 110)), 0.06);
        double interest = 60000 * 0.06 * 182 / 365.0;
        var s = r.Summary;
        Assert.Equal(0, s.Shares);
        Assert.Equal(0, s.MarginDebt, 2);                       // 已還清
        Assert.Equal(interest, s.MarginInterest, 1);
        Assert.Equal(interest, r.Trades[1].Interest, 1);   // 交易明細的賣出列顯示還掉的利息
        Assert.Equal(0, r.Trades[0].Interest);
        Assert.Equal(10000 - interest, s.TotalPnl, 1);
        var last = r.Assets[^1];
        Assert.Equal(0, last.Liability, 2);
        Assert.Equal(40000 + 10000 - interest, last.Proceeds, 1);   // 賣 110,000 − 還 60,000 − 利息
        Assert.Equal(s.TotalPnl, last.Proceeds + last.Dividends - last.Invested, 1);
        // 分層 (已實現／未實現／股利／融資利息) 加起來等於總損益
        var h = HoldingPnl.AlignAssets(new Dictionary<string, List<HoldingAssetPoint>> { ["A"] = r.Assets });
        int k = h.Dates.Count - 1;
        Assert.Equal(h.Total.Pnl(k), h.Total.RealizedAt(k) + h.Total.Unrealized(k) + h.Total.Dividends[k] - h.Total.InterestAt(k), 1);
        Assert.Equal(s.TotalPnl, h.Total.Pnl(k), 1);
        // 現金流：付自備款 40,000，拿回 110,000 − 還款
        Assert.Equal(40000, r.CashFlows[0].Amount, 2);
        Assert.Equal(-(110000 - 60000 - interest), r.CashFlows[1].Amount, 1);
    }

    [Fact]
    public void 融資賣出不夠還款_差額算新投入()
    {
        var a = new List<HoldingAssetPoint> { new("2024-01-02", 100, 40, 0, 0, 60), new("2024-01-03", 0, 40, -10, 0, 0) };
        var h = HoldingPnl.AlignAssets(new Dictionary<string, List<HoldingAssetPoint>> { ["A"] = a });
        Assert.Equal(new double[] { 40, 50 }, h.Total.Invested);
        Assert.Equal(new double[] { 60, 0 }, h.Total.Liability);
        Assert.Equal(40, h.Total.TotalAssets(0), 2);   // 100 − 60
    }

    [Fact]
    public void 融資賣出_代號稅與現股相同()
    {
        Assert.Equal(("2330", 3000d), ("2330", HoldingPnl.DefaultCosts("2330", "S", 1000, 1000).Tax));
        Assert.True(BrokerCsvParser.IsMargin("融資賣出"));
        Assert.False(BrokerCsvParser.IsMargin("現股賣出"));
    }

    private static readonly (string, double)[] SplitPrices =
        { ("2027-01-29", 120), ("2027-02-01", 30.2), ("2027-02-02", 31) };

    [Fact]
    public void 分割偵測_收盤價掉到約四分之一才算_一般跌停不算()
    {
        var splits = HoldingPnl.DetectSplits(SplitPrices);
        var sp = Assert.Single(splits);
        Assert.Equal(("2027-02-01", 4), (sp.Date, sp.Multiple));
        Assert.Empty(HoldingPnl.DetectSplits(new[] { ("2027-01-29", 120.0), ("2027-02-01", 108.0) }));
        Assert.Empty(HoldingPnl.DetectSplits(new[] { ("2027-01-29", 120.0), ("2027-02-01", 70.0) }));   // 0.58 倍但不接近 1/n
    }

    [Fact]
    public void 分割_股數乘n_總成本不變_市值與總損益連續_賣出用新股數()
    {
        var trades = new[] { T("2026-06-01", "B", 1000, 100), T("2027-02-10", "S", 2000, 31) };
        var r = HoldingPnl.Calculate(trades, Array.Empty<StockDividendEntity>(), Array.Empty<HoldingDividendOverrideEntity>(),
            SplitPrices.Prepend(("2026-06-01", 100)), splits: HoldingPnl.DetectSplits(SplitPrices));
        var row = Assert.Single(r.Splits);
        Assert.Equal((1000L, 4000L, false), (row.SharesBefore, row.SharesAfter, row.Recorded));
        Assert.Empty(r.Warnings);
        // 賣 2000 股＝成本一半 50000，收入 62000 → 已實現 12000；剩 2000 股
        Assert.Equal(12000, r.Summary.Realized, 2);
        Assert.Equal(2000, r.Summary.Shares);
        Assert.Equal(50000, r.Summary.TotalCost, 2);
        // 分割日市值連續 (4000 × 30.2 = 120800 ≈ 分割前 1000 × 120)
        var day = r.Assets.Single(a => a.Date == "2027-02-01");
        Assert.Equal(120800, day.MarketValue, 2);
        Assert.Equal(100000, day.Invested, 2);
    }

    [Fact]
    public void 分割_券商已用配股記錄新增股數_不重複調整()
    {
        var trades = new[] { T("2026-06-01", "B", 1000, 100), T("2027-02-03", "D", 3000, 0) };
        var r = HoldingPnl.Calculate(trades, Array.Empty<StockDividendEntity>(), Array.Empty<HoldingDividendOverrideEntity>(),
            SplitPrices.Prepend(("2026-06-01", 100)), splits: HoldingPnl.DetectSplits(SplitPrices));
        Assert.True(Assert.Single(r.Splits).Recorded);
        Assert.Equal(4000, r.Summary.Shares);
        Assert.Equal(100000, r.Summary.TotalCost, 2);
    }
}

public class HoldingTradeRepositoryTests
{
    [Fact]
    public async Task 新增_同日序號自動遞增_刪除_股利修正覆寫()
    {
        using var db = new TempSqliteDb();
        await StockDashboard.Repositories.DatabaseInitializer.InitializeAsync(db.Configuration, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        var repo = new StockDashboard.Repositories.Implements.HoldingTradeRepository(db.Configuration);
        long a = await repo.AddAsync(new HoldingTradeEntity { StockId = "2330", TradeDate = "2024-01-02", Side = "B", Shares = 1000, Price = 500 });
        long b = await repo.AddAsync(new HoldingTradeEntity { StockId = "2330", TradeDate = "2024-01-02", Side = "S", Shares = 500, Price = 510 });
        await repo.AddAsync(new HoldingTradeEntity { StockId = "0050", TradeDate = "2024-01-01", Side = "B", Shares = 1, Price = 1 });
        var list = (await repo.GetByStockIdAsync("2330")).ToList();
        Assert.Equal(new[] { 1, 2 }, list.Select(t => t.Seq));
        Assert.Equal(new[] { a, b }, list.Select(t => t.Id));
        Assert.Equal(3, (await repo.GetAllAsync()).Count());
        Assert.True(await repo.DeleteAsync(a));
        Assert.Single(await repo.GetByStockIdAsync("2330"));

        await repo.SetOverrideAsync(new HoldingDividendOverrideEntity { StockId = "2330", ExDate = "2024-06-01", CashAmount = 100 });
        await repo.SetOverrideAsync(new HoldingDividendOverrideEntity { StockId = "2330", ExDate = "2024-06-01", CashAmount = 90 });
        Assert.Equal(90, Assert.Single(await repo.GetOverridesAsync("2330")).CashAmount);
        await repo.DeleteOverrideAsync("2330", "2024-06-01");
        Assert.Empty(await repo.GetOverridesAsync("2330"));
    }
}

public class HoldingTradeUpdateTests
{
    [Fact]
    public async Task 修改交易_欄位更新_改日期排到新日期最後_沿用序號()
    {
        using var db = new TempSqliteDb();
        await StockDashboard.Repositories.DatabaseInitializer.InitializeAsync(db.Configuration, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        var repo = new StockDashboard.Repositories.Implements.HoldingTradeRepository(db.Configuration);
        long a = await repo.AddAsync(new HoldingTradeEntity { StockId = "2330", TradeDate = "2024-01-02", Side = "B", Shares = 1000, Price = 500 });
        long b = await repo.AddAsync(new HoldingTradeEntity { StockId = "2330", TradeDate = "2024-01-03", Side = "B", Shares = 100, Price = 510 });
        // 同日修改：Seq 沿用
        Assert.True(await repo.UpdateAsync(new HoldingTradeEntity { Id = a, StockId = "2330", TradeDate = "2024-01-02", Seq = 1, Side = "B", Shares = 2000, Price = 495, Fee = 20, Note = "x" }));
        // 改到有交易的日期：Seq=0 排到最後
        Assert.True(await repo.UpdateAsync(new HoldingTradeEntity { Id = a, StockId = "2330", TradeDate = "2024-01-03", Seq = 0, Side = "B", Shares = 2000, Price = 495 }));
        var list = (await repo.GetByStockIdAsync("2330")).ToList();
        var ra = list.Single(t => t.Id == a);
        Assert.Equal(2, ra.Seq);
        Assert.Equal(2000, ra.Shares);
        Assert.Equal(1, list.Single(t => t.Id == b).Seq);
        Assert.False(await repo.UpdateAsync(new HoldingTradeEntity { Id = 999, StockId = "2330", TradeDate = "2024-01-03", Side = "B", Shares = 1, Price = 1 }));
    }
}

public class HoldingFeeDiscountTests
{
    [Fact]
    public void 自動手續費依折數換算_手動與期初庫存不動_最低20元()
    {
        var trades = new[]
        {
            new HoldingTradeEntity { Id = 1, StockId = "2330", TradeDate = "2024-01-02", Side = "B", Shares = 1000, Price = 260, Fee = 371 },
            new HoldingTradeEntity { Id = 2, StockId = "2330", TradeDate = "2024-01-03", Side = "B", Shares = 1000, Price = 260, Fee = 100, FeeManual = true },
            new HoldingTradeEntity { Id = 3, StockId = "2330", TradeDate = "2024-01-01", Side = "O", Shares = 1000, Price = 200, Fee = 0 },
            new HoldingTradeEntity { Id = 4, StockId = "2330", TradeDate = "2024-01-04", Side = "B", Shares = 10, Price = 100, Fee = 20 },
        };
        var r = HoldingPnl.ApplyFeeDiscount(trades, 0.2);
        Assert.Equal(74, r[0].Fee, 0);   // 260,000 × 0.1425% × 0.2 (傳入的倍率)
        Assert.Equal(100, r[1].Fee);     // 手動填的不變
        Assert.Equal(0, r[2].Fee);
        Assert.Equal(20, r[3].Fee);      // 最低 20 元
        Assert.Equal(371, trades[0].Fee); // 不改原物件
    }

    [Fact]
    public async Task 折數預設37折_可儲存_舊資料表補欄位並標記手動手續費()
    {
        using var db = new TempSqliteDb();
        // 舊版 HoldingTrade (沒有 FeeManual 欄)，一筆預設手續費 371、一筆自填 300
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection(db.Configuration["ConnectionStrings:DefaultConnection"]))
        {
            await c.OpenAsync();
            await Dapper.SqlMapper.ExecuteAsync(c, @"CREATE TABLE HoldingTrade (Id INTEGER PRIMARY KEY AUTOINCREMENT, StockId TEXT NOT NULL, TradeDate TEXT NOT NULL, Seq INTEGER NOT NULL DEFAULT 1, Side TEXT NOT NULL, Shares INTEGER NOT NULL, Price REAL NOT NULL, Fee REAL NOT NULL DEFAULT 0, Tax REAL NOT NULL DEFAULT 0, Note TEXT);
                INSERT INTO HoldingTrade (StockId, TradeDate, Side, Shares, Price, Fee) VALUES ('2330','2024-01-02','B',1000,260,371);
                INSERT INTO HoldingTrade (StockId, TradeDate, Side, Shares, Price, Fee) VALUES ('2330','2024-01-03','B',1000,260,300);");
        }
        await StockDashboard.Repositories.DatabaseInitializer.InitializeAsync(db.Configuration, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        var repo = new StockDashboard.Repositories.Implements.HoldingTradeRepository(db.Configuration);
        var list = (await repo.GetByStockIdAsync("2330")).ToList();
        Assert.False(list[0].FeeManual);
        Assert.True(list[1].FeeManual);

        Assert.Equal(0.37, await repo.GetFeeDiscountAsync(), 6);
        await repo.SetFeeDiscountAsync(0.28);
        Assert.Equal(0.28, await repo.GetFeeDiscountAsync(), 6);
    }
}

public class HoldingFeeDiscountSeedTests
{
    [Fact]
    public async Task 舊的2折設定只清一次_之後使用者自己改的保留()
    {
        using var db = new TempSqliteDb();
        var log = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        var repo = new StockDashboard.Repositories.Implements.HoldingTradeRepository(db.Configuration);
        await StockDashboard.Repositories.DatabaseInitializer.InitializeAsync(db.Configuration, log);
        await repo.SetFeeDiscountAsync(0.2);   // 模擬舊版存下的 2 折
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection(db.Configuration["ConnectionStrings:DefaultConnection"]))
        {
            await c.OpenAsync();
            await Dapper.SqlMapper.ExecuteAsync(c, "DELETE FROM AppSeedLog WHERE SeedName = 'HoldingFeeDiscount.v37'");
        }
        await StockDashboard.Repositories.DatabaseInitializer.InitializeAsync(db.Configuration, log);
        Assert.Equal(0.37, await repo.GetFeeDiscountAsync(), 6);
        await repo.SetFeeDiscountAsync(0.25);
        await StockDashboard.Repositories.DatabaseInitializer.InitializeAsync(db.Configuration, log);
        Assert.Equal(0.25, await repo.GetFeeDiscountAsync(), 6);
    }
}

public class HoldingGuardTests
{
    private static async Task<(StockDashboard.Services.HoldingPnlService Svc, StockDashboard.Repositories.Implements.HoldingTradeRepository Repo, TempSqliteDb Db)> SetupAsync()
    {
        var db = new TempSqliteDb();
        await StockDashboard.Repositories.DatabaseInitializer.InitializeAsync(db.Configuration, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        var repo = new StockDashboard.Repositories.Implements.HoldingTradeRepository(db.Configuration);
        var price = new StockDashboard.Repositories.Implements.StockPriceRepository(db.Configuration);
        var svc = new StockDashboard.Services.HoldingPnlService(repo, new StockDashboard.Repositories.Implements.StockDividendRepository(db.Configuration), price, price);
        return (svc, repo, db);
    }

    private static HoldingTradeEntity T(string date, string side, long shares) =>
        new() { StockId = "006208", TradeDate = date, Side = side, Shares = shares, Price = 50 };

    [Fact]
    public async Task 只賣沒買_或賣超過庫存_擋下()
    {
        var (svc, repo, db) = await SetupAsync();
        using var _ = db;
        Assert.NotEmpty(await svc.CheckChangeAsync("006208", T("2024-01-02", "S", 100), null));   // 完全沒有買進
        await repo.AddAsync(T("2024-01-02", "B", 1000));
        Assert.Empty(await svc.CheckChangeAsync("006208", T("2024-02-01", "S", 1000), null));     // 剛好賣完 OK
        Assert.NotEmpty(await svc.CheckChangeAsync("006208", T("2024-02-01", "S", 1001), null));  // 差 1 股
        Assert.NotEmpty(await svc.CheckChangeAsync("006208", T("2023-12-01", "S", 10), null));    // 日期早於買進
    }

    [Fact]
    public async Task 期初庫存_可以支撐之後的賣出()
    {
        var (svc, _, db) = await SetupAsync();
        using var __ = db;
        Assert.Empty(await svc.CheckChangeAsync("006208", T("2024-01-02", "O", 500), null));
    }

    [Fact]
    public async Task 刪除較早的買進_會讓後面賣出超賣_擋下_刪賣出則可()
    {
        var (svc, repo, db) = await SetupAsync();
        using var __ = db;
        long buy = await repo.AddAsync(T("2024-01-02", "B", 1000));
        long sell = await repo.AddAsync(T("2024-02-01", "S", 600));
        Assert.NotEmpty(await svc.CheckChangeAsync("006208", null, buy));
        Assert.Empty(await svc.CheckChangeAsync("006208", null, sell));
    }

    [Fact]
    public async Task 原本就有問題的資料_補記買進仍可儲存()
    {
        var (svc, repo, db) = await SetupAsync();
        using var __ = db;
        await repo.AddAsync(T("2024-02-01", "S", 600));   // 舊資料已超賣
        Assert.Empty(await svc.CheckChangeAsync("006208", T("2024-01-02", "B", 1000), null));
    }
}
