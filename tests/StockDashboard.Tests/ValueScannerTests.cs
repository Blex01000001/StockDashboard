using StockDashboard.Models.Entities;
using StockDashboard.Services;

public class ValueScannerTests
{
    private static StockEpsEntity E(int y, int q, double eps) => new() { StockId = "X", Year = y, Quarter = q, Eps = eps };
    private static StockDividendEntity D(int rocYear, double cash) => new() { StockId = "X", Period = $"{rocYear}年", CashDividend = cash };

    // 2021~2025 每年 4 季各 2 元 (年 8 元)；2026 前三季各 3 元 → 累計 9、近四季 2+3+3+3 = 11
    private static List<StockEpsEntity> Eps() =>
        Enumerable.Range(2021, 5).SelectMany(y => Enumerable.Range(1, 4).Select(q => E(y, q, 2)))
            .Concat(Enumerable.Range(1, 3).Select(q => E(2026, q, 3))).ToList();

    // 民國 110~114 年各發 5 元
    private static List<StockDividendEntity> Dividends() => Enumerable.Range(110, 5).Select(y => D(y, 5)).ToList();

    [Fact]
    public void 算出累計_近四季_五年平均_倍數價_預計報酬()
    {
        var (row, skip) = ValueScanner.Build("X", "測試", Eps(), Dividends(), 100, "2026-12-09", new ValueScanOptions());

        Assert.Null(skip);
        Assert.Equal((9.0, "2026 Q3"), (row!.YtdEps, row.YtdLabel));
        Assert.Equal((11.0, 8.0, 5), (row.TtmEps, row.AvgEps, row.EpsYears));
        Assert.Equal((5.0, 110.0, 150.0), (row.AvgCash, row.BuyPrice, row.SellPrice));
        Assert.Equal(62.5, row.PayoutPct!.Value, 6);               // 5 ÷ 8
        Assert.Equal(50.0, row.ExpectedReturnPct, 6);              // 150 ÷ 100 − 1
        Assert.Equal(100.0 / 8, row.Pe!.Value, 6);                 // 收盤 ÷ 5 年平均 EPS
        Assert.True(row.EpsHolds);                                 // 近四季 11 ≥ 平均 8
        Assert.True(row.Cheap);                                    // 收盤 100 ≤ 110
    }

    [Fact]
    public void 近四季估算股利與估算報酬_用配發率和賣出倍數()
    {
        var row = ValueScanner.Build("X", null, Eps(), Dividends(), 100, "2026-12-09", new ValueScanOptions()).Row!;
        Assert.Equal(11 * 0.625, row.EstDividend!.Value, 6);                    // 近四季 EPS 11 × 配發率 62.5%
        Assert.Equal((11 * 0.625 * 30 / 100 - 1) * 100, row.EstReturnPct!.Value, 6);
    }

    [Fact]
    public void N年平均_可調整_年份不足用現有年數()
    {
        var two = ValueScanner.Build("X", null, Eps(), Dividends(), 100, "d", new ValueScanOptions(Years: 2)).Row!;
        Assert.Equal((2, 2), (two.EpsYears, two.DividendYears));
        var ten = ValueScanner.Build("X", null, Eps(), Dividends(), 100, "d", new ValueScanOptions(Years: 10)).Row!;
        Assert.Equal((5, 5), (ten.EpsYears, ten.DividendYears));              // 只有 5 年就用 5 年
    }

    [Fact]
    public void 收盤高於買進價_不算便宜_近四季低於平均_EPS衰退()
    {
        var eps = Enumerable.Range(2021, 5).SelectMany(y => Enumerable.Range(1, 4).Select(q => E(y, q, 2)))
            .Concat(Enumerable.Range(1, 3).Select(q => E(2026, q, 1))).ToList();   // 近四季 2+1+1+1 = 5 < 8

        var row = ValueScanner.Build("X", null, eps, Dividends(), 120, "2026-12-09", new ValueScanOptions()).Row!;

        Assert.False(row.Cheap);
        Assert.False(row.EpsHolds);
        Assert.Equal(25.0, row.ExpectedReturnPct, 6);              // 150 ÷ 120 − 1
    }

    [Fact]
    public void 倍數可調()
    {
        var row = ValueScanner.Build("X", null, Eps(), Dividends(), 100, "2026-12-09", new ValueScanOptions(20, 40)).Row!;
        Assert.Equal((100.0, 200.0, 100.0), (row.BuyPrice, row.SellPrice, row.ExpectedReturnPct));
    }

    [Fact]
    public void 資料不足_回傳略過原因()
    {
        Assert.Equal(ValueScanSkip.NoClose, ValueScanner.Build("X", null, Eps(), Dividends(), null, null, new()).Skip);
        Assert.Equal(ValueScanSkip.NoEps, ValueScanner.Build("X", null, new List<StockEpsEntity>(), Dividends(), 100, "d", new()).Skip);
        // 完整年度只有 2 年 (< 3 年) 也算 EPS 不足
        Assert.Equal(ValueScanSkip.NoEps, ValueScanner.Build("X", null, Eps().Where(e => e.Year >= 2025).ToList(), Dividends(), 100, "d", new()).Skip);
        Assert.Equal(ValueScanSkip.NoDividend, ValueScanner.Build("X", null, Eps(), new List<StockDividendEntity>(), 100, "d", new()).Skip);
    }

    [Fact]
    public void 近四季合計為負_不適用()
    {
        var eps = Enumerable.Range(2021, 5).SelectMany(y => Enumerable.Range(1, 4).Select(q => E(y, q, 2)))
            .Concat(Enumerable.Range(1, 3).Select(q => E(2026, q, -5))).ToList();
        Assert.Equal(ValueScanSkip.NoEps, ValueScanner.Build("X", null, eps, Dividends(), 100, "d", new()).Skip);
    }
}
