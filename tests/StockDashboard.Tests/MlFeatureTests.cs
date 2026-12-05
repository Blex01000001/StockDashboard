using StockDashboard.Models;
using StockDashboard.Models.Backtest;
using StockDashboard.Models.Entities;
using StockDashboard.Models.Ml;
using StockDashboard.Repositories.Implements;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services;
using StockDashboard.Services.Ml;
using StockDashboard.Services.Patterns;
using StockDashboard.Models.Patterns;
using Microsoft.Data.Sqlite;

namespace StockDashboard.Tests;

public class MlFeatureTests
{
    /// <summary>以固定公式造 n 根 K 線：收盤 = 100 + i，開盤 = 前一天收盤，高低各 ±1，量 1000 + 10i</summary>
    internal static List<StockDataPoint> Series(int n, Func<int, double>? close = null)
    {
        close ??= i => 100 + i;
        return Enumerable.Range(0, n).Select(i => new StockDataPoint
        {
            Date = new DateTime(2024, 1, 1).AddDays(i).ToString("yyyy-MM-dd"),
            Open = i == 0 ? close(0) : close(i - 1),
            High = Math.Max(close(i), i == 0 ? close(0) : close(i - 1)) + 1,
            Low = Math.Min(close(i), i == 0 ? close(0) : close(i - 1)) - 1,
            Close = close(i),
            Volume = 1000 + 10 * i
        }).ToList();
    }

    private static double F(double[] row, string name) => row[Array.IndexOf(FeatureBuilder.Names, name)];

    [Fact]
    public void 前面資料不足的日子沒有特徵_其餘每列長度等於特徵數()
    {
        var rows = FeatureBuilder.Compute(Series(100));
        Assert.Equal(100, rows.Length);
        Assert.All(rows.Take(FeatureBuilder.MinHistory), r => Assert.Null(r));
        Assert.All(rows.Skip(FeatureBuilder.MinHistory), r => Assert.Equal(FeatureBuilder.Count, r!.Length));
        Assert.All(rows.Skip(FeatureBuilder.MinHistory), r => Assert.All(r!, v => Assert.False(double.IsInfinity(v))));
        Assert.All(FeatureBuilder.Compute(Series(FeatureBuilder.MinHistory)), r => Assert.Null(r));
    }

    [Fact]
    public void 報酬_均線乖離_量比_數值正確()
    {
        var candles = Series(100);
        var row = FeatureBuilder.Compute(candles)[80]!;

        Assert.Equal(180.0 / 175 - 1, F(row, "ret_5"), 10);
        Assert.Equal(180.0 / 120 - 1, F(row, "ret_60"), 10);
        Assert.Equal(0, F(row, "gap"), 10);                                  // 開盤 = 前收 179 → 沒跳空
        Assert.Equal((180.0 - 179) / 179, F(row, "body"), 10);
        double ma5 = (176 + 177 + 178 + 179 + 180) / 5.0;
        Assert.Equal(180 / ma5 - 1, F(row, "ma5_dev"), 10);
        Assert.Equal(1, F(row, "ma_bull"));                                  // 一路上漲 → 多頭排列
        double avgPrev5 = Enumerable.Range(75, 5).Average(i => 1000 + 10.0 * i);   // 不含當天
        Assert.Equal((1000 + 10.0 * 80) / avgPrev5 - 1, F(row, "vol_ratio_5"), 10);
        Assert.Equal(0, F(row, "dist_high_60") > -0.01 ? 0 : 1);             // 一路創高，離 60 日高點很近
        Assert.True(double.IsNaN(F(row, "twii_ret_5")));                      // 沒給大盤資料
    }

    [Fact]
    public void 不偷看未來_後面的資料改變不影響前面的特徵()
    {
        var a = Series(120);
        var b = Series(120, i => i < 100 ? 100 + i : 50 + i * 3);   // 第 100 天起走勢完全不同
        var ra = FeatureBuilder.Compute(a);
        var rb = FeatureBuilder.Compute(b);
        for (int i = FeatureBuilder.MinHistory; i < 100; i++) Assert.Equal(ra[i], rb[i]);
        Assert.NotEqual(ra[110], rb[110]);
    }

    [Fact]
    public void 大盤特徵_對齊到當天或之前最近一個大盤交易日()
    {
        var candles = Series(100);
        // 大盤少了第 80 天 (個股當天取前一天)；大盤收盤 = 1000 + 2i
        var twii = Enumerable.Range(0, 100).Where(i => i != 80).Select(i => new MarketIndexEntity
        {
            Code = "TWII", TradeDate = candles[i].Date, Open = 1000 + 2 * i, High = 1000 + 2 * i, Low = 1000 + 2 * i, Close = 1000 + 2 * i
        }).ToList();
        var rows = FeatureBuilder.Compute(candles, twii);

        Assert.Equal((1000 + 2.0 * 90) / (1000 + 2.0 * 89) - 1, F(rows[90]!, "twii_ret_1"), 10);
        Assert.False(double.IsNaN(F(rows[80]!, "twii_ret_5")));                                  // 80 日沒資料 → 用 79 日
        Assert.Equal(F(rows[90]!, "ret_20") - ((1000 + 2.0 * 90) / (1000 + 2.0 * 69) - 1), F(rows[90]!, "rel_ret_20"), 10);   // 大盤自己的 20 列前 (缺了一天，所以是第 69 天)
    }

    // ── 匯出 ──

    internal sealed class FakeLoader : ICandleLoader
    {
        public Dictionary<string, List<StockDataPoint>> Data = new();
        public Task<List<StockDataPoint>> LoadAsync(string stockId, bool adjusted) => Task.FromResult(Data.TryGetValue(stockId, out var d) ? d : new List<StockDataPoint>());
    }

    internal sealed class FakeIndex : IMarketIndexRepository
    {
        public Task<int> UpsertAsync(IEnumerable<MarketIndexEntity> rows) => Task.FromResult(0);
        public Task<IEnumerable<MarketIndexEntity>> GetAllAsync(string code) => Task.FromResult<IEnumerable<MarketIndexEntity>>(new List<MarketIndexEntity>());
        public Task<(string? FirstDate, string? LastDate, int Days)> GetSummaryAsync(string code) => Task.FromResult<(string?, string?, int)>((null, null, 0));
    }

    internal sealed class FakeScan : IPatternScanService
    {
        public Dictionary<string, List<StockDataPoint>> Candles = new();
        public List<int> SignalIndices = new();
        public Task<PatternScanResult> ScanAsync(IEnumerable<string> s, ICandlePattern p, PatternParameterValues v, int b = 10, int a = 20, IEnumerable<int>? h = null, IndicatorSettings? i = null, bool adj = false, long? m = null, string? f = null, string? t = null, int? r = null, TechnicalConditions? tc = null, double ms = 0, int bd = 0) => throw new NotSupportedException();
        public Task<PatternScanResult> ScanManyAsync(IEnumerable<string> stockIds, IReadOnlyList<(ICandlePattern Pattern, PatternParameterValues Values)> patterns, int b = 10, int a = 20, IEnumerable<int>? h = null, IndicatorSettings? i = null, bool adj = false, long? m = null, string? f = null, string? t = null, int? r = null, TechnicalConditions? tc = null, double ms = 0, int bd = 0)
        {
            var result = new PatternScanResult();
            foreach (var id in stockIds.Where(Candles.ContainsKey))
            {
                result.FullCandles[id] = Candles[id];
                foreach (int index in SignalIndices)
                    result.Matches.Add(new PatternMatch { StockId = id, PatternKey = patterns[0].Pattern.Key, PatternName = patterns[0].Pattern.Name, WindowStart = index, SignalIndex = 0, Strength = 0.5 + index / 1000.0 });
            }
            return Task.FromResult(result);
        }
    }

    private static ScanRequest Request(params string[] ids)
    {
        var bull = new BullishEngulfingPattern();
        return new ScanRequest(ids.ToList(), new() { (bull, PatternParameterValues.FromDefaults(bull.Parameters)) }, new(), null, null, null, null, new TechnicalConditions(), 0, 0, false, new IndicatorSettings());
    }

    private static List<Dictionary<string, object?>> ReadAll(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM Features ORDER BY stock_id, trade_date";
        using var reader = cmd.ExecuteReader();
        var rows = new List<Dictionary<string, object?>>();
        while (reader.Read())
        {
            var row = new Dictionary<string, object?>();
            for (int i = 0; i < reader.FieldCount; i++) row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows.Add(row);
        }
        return rows;
    }

    [Fact]
    public async Task 匯出全部交易日_標籤與回測同一套算法_後面資料不足的日子不輸出()
    {
        var path = Path.Combine(Path.GetTempPath(), $"features-{Guid.NewGuid():N}.db");
        try
        {
            var loader = new FakeLoader();
            loader.Data["2330"] = Series(100);
            var service = new FeatureExportService(new FakeScan(), loader, new FakeIndex(), new FeatureStoreRepository());
            var options = new FeatureExportOptions { Scan = Request("2330", "9999"), Mode = SampleMode.AllDays, Stride = 1, HoldDays = 5, FeeDiscount = 0.2 };

            var result = await service.ExportAsync(options, path);

            // 第 60 ~ 94 天有特徵且進場後持有 5 天不超出資料 (第 i 天訊號、第 i+1 天進場、第 i+5 天出場 → i ≤ 94)
            Assert.Equal(35, result.Rows);
            Assert.Equal(1, result.Stocks);
            Assert.Equal(1, result.StocksWithoutData);
            var rows = ReadAll(path);
            Assert.Equal(35, rows.Count);
            var first = rows[0];
            var rules = new BacktestRules { HoldDays = 5, FeeDiscount = 0.2 };
            var expected = BacktestService.SimulateTrade("2330", loader.Data["2330"], 60, rules)!;
            Assert.Equal(loader.Data["2330"][60].Date, first["trade_date"]);
            Assert.Equal(expected.NetReturnPct, (double)first["ret_net"]!, 10);
            Assert.Equal(expected.ExitDate, first["exit_date"]);
            Assert.Equal(expected.NetReturnPct > 0 ? 1L : 0L, first["win"]);
            Assert.Equal(0L, first["is_signal"]);
            Assert.NotNull(first["ret_60"]);
            Assert.Null(first["twii_ret_1"]);   // 沒有大盤資料 → NULL
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task 匯出全部交易日_間隔取樣()
    {
        var path = Path.Combine(Path.GetTempPath(), $"features-{Guid.NewGuid():N}.db");
        try
        {
            var loader = new FakeLoader();
            loader.Data["2330"] = Series(100);
            var service = new FeatureExportService(new FakeScan(), loader, new FakeIndex(), new FeatureStoreRepository());
            var result = await service.ExportAsync(new FeatureExportOptions { Scan = Request("2330"), Stride = 5, HoldDays = 5 }, path);
            // index 為 5 的倍數且 60 ≤ i ≤ 94：60, 65, …, 90 → 7 列
            Assert.Equal(7, result.Rows);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task 匯出型態訊號日_只取訊號日_記錄型態與強度()
    {
        var path = Path.Combine(Path.GetTempPath(), $"features-{Guid.NewGuid():N}.db");
        try
        {
            var series = Series(100);
            var scan = new FakeScan { SignalIndices = new() { 30, 70, 99 } };   // 30：特徵不足、99：後面沒資料
            scan.Candles["2330"] = series;
            var service = new FeatureExportService(scan, new FakeLoader(), new FakeIndex(), new FeatureStoreRepository());
            var result = await service.ExportAsync(new FeatureExportOptions { Scan = Request("2330"), Mode = SampleMode.SignalDays, HoldDays = 5 }, path);

            Assert.Equal(1, result.Rows);
            var row = Assert.Single(ReadAll(path));
            Assert.Equal(series[70].Date, row["trade_date"]);
            Assert.Equal(1L, row["is_signal"]);
            Assert.Equal("bullish-engulfing", row["pattern_key"]);
            Assert.Equal(0.57, (double)row["strength"]!, 10);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task 特徵資料庫_清單讀得到摘要()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"mlcat-{Guid.NewGuid():N}");
        try
        {
            var loader = new FakeLoader();
            loader.Data["2330"] = Series(100);
            var repo = new FeatureStoreRepository();
            var service = new FeatureExportService(new FakeScan(), loader, new FakeIndex(), repo);
            await service.ExportAsync(new FeatureExportOptions { Scan = Request("2330"), Stride = 1, HoldDays = 5 }, Path.Combine(dir, "demo.db"));

            var list = await repo.ListAsync(dir);
            var item = Assert.Single(list);
            Assert.Equal(("demo", 35), (item.Name, item.Rows));
            Assert.Equal(FeatureBuilder.Version.ToString(), item.Meta["feature_version"]);
            Assert.Equal(string.Join(",", FeatureBuilder.Names), item.Meta["features"]);
            Assert.Equal("5", item.Meta["hold_days"]);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
