using StockDashboard.Models.Entities;
using StockDashboard.Services;

public class HistoricalValuationTests
{
    private static StockEpsEntity E(int y, int q, double eps) => new() { StockId = "X", Year = y, Quarter = q, Eps = eps };

    // 2019~2024 每季 EPS 都是 2 (近四季 8)
    private static List<StockEpsEntity> FlatEps() =>
        Enumerable.Range(2019, 6).SelectMany(y => Enumerable.Range(1, 4).Select(q => E(y, q, 2))).ToList();

    // 2020-01-01 起每天一筆 (簡化成每天都是交易日)，收盤價由 priceOf 決定
    private static List<(string, double)> Daily(DateTime from, DateTime to, Func<DateTime, double> priceOf)
    {
        var list = new List<(string, double)>();
        for (var d = from; d <= to; d = d.AddDays(1)) list.Add((d.ToString("yyyy-MM-dd"), priceOf(d)));
        return list;
    }

    [Fact]
    public void 百分位數_線性內插()
    {
        var s = new List<double> { 1, 2, 3, 4, 5 };
        Assert.Equal(2.0, HistoricalValuation.Percentile(s, 0.25));
        Assert.Equal(3.0, HistoricalValuation.Percentile(s, 0.5));
        Assert.Equal(4.0, HistoricalValuation.Percentile(s, 0.75));
        Assert.Equal(1.25, HistoricalValuation.Percentile(new List<double> { 1, 2 }, 0.25));
    }

    [Fact]
    public void 歷史本益比_固定本益比10倍_三條線都是EPS乘10()
    {
        // 收盤價永遠 = 近四季 EPS 8 × 10 = 80 → 本益比恆為 10
        var closes = Daily(new DateTime(2022, 1, 1), new DateTime(2024, 12, 31), _ => 80);
        var r = HistoricalValuation.BuildPe(FlatEps(), closes, 2)!;

        Assert.Equal(8.0, r.TtmEps);
        Assert.Equal((10.0, 10.0, 10.0), (r.P75, r.P50, r.P25));
        Assert.Equal((80.0, 80.0, 80.0), (r.High, r.Fair, r.Low));
        Assert.Equal("2022-12-31", r.FromDate);
    }

    [Fact]
    public void 歷史本益比_高低分位依序排列_且只用已公布的EPS()
    {
        // 2023 年前每季 1 元 (近四季 4)，2023 Q1 起每季 3 元；2023 Q1 的 EPS 要到 2023-05-15 才算已公布
        var eps = Enumerable.Range(2021, 4).SelectMany(y => Enumerable.Range(1, 4).Select(q => E(y, q, y >= 2023 ? 3 : 1))).ToList();
        var closes = Daily(new DateTime(2022, 1, 1), new DateTime(2024, 3, 31), _ => 40);

        var r = HistoricalValuation.BuildPe(eps, closes, 2)!;

        Assert.True(r.P25 <= r.P50 && r.P50 <= r.P75);
        Assert.True(r.Low <= r.Fair && r.Fair <= r.High);
        // 最新近四季 = 2023 全年 12 元，估價 = 12 × 本益比分位
        Assert.Equal(12.0, r.TtmEps);
        Assert.Equal(Math.Round(12 * r.P50, 2), r.Fair);
    }

    [Fact]
    public void 歷史本益比_資料太少或近四季不適用回傳null()
    {
        var closes = Daily(new DateTime(2024, 1, 1), new DateTime(2024, 2, 1), _ => 80);   // 不足 120 天
        Assert.Null(HistoricalValuation.BuildPe(FlatEps(), closes, 5));
        Assert.Null(HistoricalValuation.BuildPe(new List<StockEpsEntity>(), Daily(new DateTime(2020, 1, 1), new DateTime(2024, 1, 1), _ => 80), 5));
        // 近四季合計為負 → 不適用
        var loss = Enumerable.Range(1, 4).Select(q => E(2024, q, -1)).ToList();
        Assert.Null(HistoricalValuation.BuildPe(loss, Daily(new DateTime(2020, 1, 1), new DateTime(2024, 12, 31), _ => 80), 5));
    }

    [Fact]
    public void 歷史殖利率_固定5趴_三條線都是平均股利除以5趴()
    {
        // 每年 4 月除息 5 元；收盤價 = 100 時殖利率 5%。簡化：價格固定 100，近一年股利只有 5 元的日子才算
        var dividends = Enumerable.Range(2018, 7)
            .Select(y => new StockDividendEntity { StockId = "X", Period = $"{y - 1911}年", CashDividend = 5, CashExDate = $"{y}-04-01" }).ToList();
        var closes = Daily(new DateTime(2020, 1, 1), new DateTime(2024, 12, 31), _ => 100);

        var r = HistoricalValuation.BuildYield(dividends, closes, 3)!;

        Assert.Equal(5.0, r.AvgCash);
        Assert.Equal(0.05, r.Y50, 6);
        Assert.Equal((100.0, 100.0, 100.0), (r.High, r.Fair, r.Low));
    }

    [Fact]
    public void 歷史殖利率_殖利率越低價位越高()
    {
        var dividends = Enumerable.Range(2018, 7)
            .Select(y => new StockDividendEntity { StockId = "X", Period = $"{y - 1911}年", CashDividend = 4, CashExDate = $"{y}-04-01" }).ToList();
        // 價格隨時間上升 → 殖利率下降，分位數要有高低
        var closes = Daily(new DateTime(2020, 1, 1), new DateTime(2024, 12, 31), d => 50 + (d - new DateTime(2020, 1, 1)).Days / 20.0);

        var r = HistoricalValuation.BuildYield(dividends, closes, 3)!;

        Assert.True(r.Y25 < r.Y50 && r.Y50 < r.Y75);
        Assert.True(r.Low < r.Fair && r.Fair < r.High);
        Assert.Equal(Math.Round(4 / r.Y50, 2), r.Fair);
    }

    [Fact]
    public void 歷史殖利率_沒有股利或資料太少回傳null()
    {
        var closes = Daily(new DateTime(2020, 1, 1), new DateTime(2024, 12, 31), _ => 100);
        Assert.Null(HistoricalValuation.BuildYield(new List<StockDividendEntity>(), closes, 5));
        var one = new List<StockDividendEntity> { new() { StockId = "X", Period = "113年", CashDividend = 5, CashExDate = "2024-12-01" } };
        Assert.Null(HistoricalValuation.BuildYield(one, Daily(new DateTime(2024, 12, 1), new DateTime(2024, 12, 20), _ => 100), 5));
    }
}
