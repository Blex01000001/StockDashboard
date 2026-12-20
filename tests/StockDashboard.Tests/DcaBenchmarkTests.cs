using StockDashboard.Services;

namespace StockDashboard.Tests;

public class DcaBenchmarkTests
{
    private static List<(string, double)> Daily(string from, string to, Func<string, double> close)
    {
        var list = new List<(string, double)>();
        for (var d = DateTime.Parse(from); d <= DateTime.Parse(to); d = d.AddDays(1))
            if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) list.Add((d.ToString("yyyy-MM-dd"), close(d.ToString("yyyy-MM-dd"))));
        return list;
    }

    [Fact]
    public void 每月買一次_價格不變時市值等於投入扣手續費()
    {
        var prices = Daily("2024-01-01", "2024-06-28", _ => 100);
        var dates = prices.Select(p => p.Item1).ToList();
        var r = DcaBenchmark.SimulateUnit(prices, "2024-01-10", dates, 1.0)!;
        Assert.Equal(6, r.BuyCount);                      // 1~6 月各一次
        Assert.Equal(6, r.Invested[^1]);
        Assert.Equal(6 * (1 - 0.001425), r.Value[^1], 9);
        Assert.Equal(0, r.Invested[0]);                   // 第一次買進前沒有投入
        Assert.Equal(1, r.Invested[dates.IndexOf("2024-01-10")]);
    }

    [Fact]
    public void 目標日沒開盤_順延到下一個交易日_月底不足取月底()
    {
        // 2024-03-30 是週六 → 順延到 4/1；2/31 不存在 → 2 月 29 日 (週四)
        var prices = Daily("2024-01-01", "2024-04-30", _ => 100);
        var dates = prices.Select(p => p.Item1).ToList();
        var r = DcaBenchmark.SimulateUnit(prices, "2024-01-31", dates, 1.0)!;
        Assert.Equal(1, r.Invested[dates.IndexOf("2024-02-29")] - r.Invested[dates.IndexOf("2024-02-28")]);
        Assert.Equal(1, r.Invested[dates.IndexOf("2024-04-01")] - r.Invested[dates.IndexOf("2024-03-29")]);
    }

    [Fact]
    public void 價格翻倍_市值隨之成長_且與每月金額成正比的基礎一致()
    {
        var prices = Daily("2024-01-01", "2024-02-29", d => string.CompareOrdinal(d, "2024-02-01") >= 0 ? 200 : 100);
        var dates = prices.Select(p => p.Item1).ToList();
        var r = DcaBenchmark.SimulateUnit(prices, "2024-01-05", dates, 0.5)!;
        double s1 = (1 - 0.001425 * 0.5) / 100, s2 = (1 - 0.001425 * 0.5) / 200;
        Assert.Equal((s1 + s2) * 200, r.Value[^1], 9);
    }

    [Fact]
    public void 沒有股價_回傳null()
    {
        Assert.Null(DcaBenchmark.SimulateUnit(Array.Empty<(string, double)>(), "2024-01-05", new[] { "2024-01-05" }, 1.0));
    }

    [Fact]
    public void 同日同額_買進後賣出_賣出實收從淨投入本金扣掉()
    {
        var prices = Daily("2024-01-01", "2024-01-31", d => string.CompareOrdinal(d, "2024-01-15") >= 0 ? 200 : 100);
        var dates = prices.Select(p => p.Item1).ToList();
        var flows = new[] { new CashFlow("2024-01-02", 10000), new CashFlow("2024-01-16", -5000) };
        var r = DcaBenchmark.SimulateMirror(prices, flows, dates, 1.0)!;
        double fee = 0.001425, sell = fee + 0.001;
        double shares = 10000 * (1 - fee) / 100;
        double sold = 5000 / (1 - sell) / 200;
        Assert.Equal(5000, r.Invested[^1], 6);   // 買 10000、賣出實收 5000
        Assert.Equal(0, r.Invested[0]);
        Assert.Equal((shares - sold) * 200, r.Assets[^1], 6);
        Assert.Equal(shares - sold, r.Shares![^1], 6);   // 持有股數
        Assert.Equal(0, r.Shares[0], 6);
        Assert.Equal(5000, sold * 200 * (1 - sell), 6);   // 賣出實收剛好等於真實賣出金額
    }

    [Fact]
    public void 同日同額_持股不夠賣_賣光不出現負數()
    {
        var prices = Daily("2024-01-01", "2024-01-31", _ => 100);
        var dates = prices.Select(p => p.Item1).ToList();
        var flows = new[] { new CashFlow("2024-01-02", 1000), new CashFlow("2024-01-10", -50000) };
        var r = DcaBenchmark.SimulateMirror(prices, flows, dates, 1.0)!;
        Assert.All(r.Assets, a => Assert.True(a >= 0));
        Assert.Equal(0, r.Assets[^1], 6);   // 賣光後沒有持股
        Assert.True(r.Invested[^1] > 0 && r.Invested[^1] < 1000);   // 只回收買進的錢扣掉成本與稅，不會多出來
    }

    [Fact]
    public void 分割_價格掉到四分之一_往前還原成沒有缺口()
    {
        var raw = new List<(string, double)> { ("2025-06-10", 180), ("2025-06-11", 184), ("2025-06-12", 46.5), ("2025-06-13", 47) };
        var r = DcaBenchmark.FixUnadjustedSplits(raw);
        Assert.Equal(45, r[0].Close, 6);
        Assert.Equal(46, r[1].Close, 6);
        Assert.Equal(46.5, r[2].Close, 6);   // 分割日之後不動
        Assert.Equal(47, r[3].Close, 6);
    }

    [Fact]
    public void 一般大跌或已還原的價格_不會被當成分割()
    {
        var raw = new List<(string, double)> { ("a1", 100), ("a2", 91), ("a3", 82), ("a4", 74) };   // 連續跌停
        Assert.Equal(raw.Select(p => p.Item2), DcaBenchmark.FixUnadjustedSplits(raw).Select(p => p.Close));
        var adjusted = new List<(string, double)> { ("b1", 45), ("b2", 46), ("b3", 46.5) };
        Assert.Equal(adjusted.Select(p => p.Item2), DcaBenchmark.FixUnadjustedSplits(adjusted).Select(p => p.Close));
    }

    [Fact]
    public void 同日同額_賣出拿回的錢先抵後續買進_本金不重複計算()
    {
        var prices = Daily("2024-01-01", "2024-01-31", _ => 100);
        var dates = prices.Select(p => p.Item1).ToList();
        var flows = new[] { new CashFlow("2024-01-02", 10000), new CashFlow("2024-01-10", -9000), new CashFlow("2024-01-15", 9000) };
        var r = DcaBenchmark.SimulateMirror(prices, flows, dates, 1.0)!;
        Assert.Equal(10000, r.Invested[^1]);   // 賣出的錢再買進，不算新投入
    }

    [Fact]
    public void 原始價分割_先經PriceAdjuster再FixUnadjustedSplits_只還原一次()
    {
        // 價格 100 → 分割日掉到 25 (一拆四，資料源沒有分割事件)
        var raw = Daily("2025-06-02", "2025-06-13", d => string.CompareOrdinal(d, "2025-06-09") < 0 ? 100 : 25)
            .Select(p => new StockDashboard.Models.Entities.StockDailyPriceEntity { StockId = "0050", TradeDate = p.Item1, ClosePrice = p.Item2 }).ToList();
        var adjusted = PriceAdjuster.Apply(raw, Array.Empty<StockDashboard.Models.Entities.StockCorporateActionEntity>());
        var fixedPrices = DcaBenchmark.FixUnadjustedSplits(adjusted.Select(r => (r.TradeDate, r.ClosePrice!.Value)));
        Assert.All(fixedPrices, p => Assert.Equal(25, p.Close));   // 不是 6.25 (重複還原)
    }
}
