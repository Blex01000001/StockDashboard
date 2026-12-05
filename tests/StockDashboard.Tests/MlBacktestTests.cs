using StockDashboard.Models;
using StockDashboard.Models.Backtest;
using StockDashboard.Models.Ml;
using StockDashboard.Models.Patterns;
using StockDashboard.Services;
using StockDashboard.Services.Ml;
using StockDashboard.Services.Patterns;

namespace StockDashboard.Tests;

public class MlBacktestTests
{
    /// <summary>替身打分器：特徵 ret_1 &gt; 0 給 0.8 分、否則 0.2 分 (可預測，不必載入真的 ONNX)</summary>
    private sealed class FakeScorer(ModelInfo model) : IModelScorer
    {
        private static readonly int Ret1 = Array.IndexOf(FeatureBuilder.Names, "ret_1");
        public int Calls;
        public ModelInfo Model { get; } = model;
        public double[] Score(IReadOnlyList<double[]> rows) { Calls++; return rows.Select(r => r[Ret1] > 0 ? 0.8 : 0.2).ToArray(); }
    }

    private sealed class FakeProvider(FakeScorer scorer) : IModelScorerProvider
    {
        public IModelScorer Get(ModelInfo model) => scorer;
    }

    private sealed class NameRepo : StockDashboard.Repositories.Interfaces.IStockNameRepository
    {
        public Task<Dictionary<string, string>> GetStockNamesAsync(IEnumerable<string> stockIds) => Task.FromResult(stockIds.ToDictionary(i => i, i => $"名稱{i}"));
        public Task<string?> GetStockNameAsync(string stockId) => Task.FromResult<string?>($"名稱{stockId}");
        public Task<IEnumerable<StockDashboard.Models.Entities.StockNameEntity>> GetAllStocksAsync() => throw new NotSupportedException();
        public Task<StockNameSummary> GetSummaryAsync() => throw new NotSupportedException();
        public Task<int> UpsertStocksAsync(IEnumerable<StockDashboard.Models.Entities.StockNameEntity> stocks) => throw new NotSupportedException();
    }

    // 收盤鋸齒向上：偶數日上漲 (ret_1 > 0 → 0.8 分)、奇數日下跌 (0.2 分)
    private static List<StockDataPoint> Zigzag(int n = 100) => MlFeatureTests.Series(n, i => 100 + i * 0.5 + (i % 2 == 0 ? 2 : 0));

    private static ModelInfo Model(string? problem = null) => new()
    {
        Id = "m", Dir = "m", Problem = problem,
        Meta = new ModelMeta { Name = "測試模型", FeatureVersion = FeatureBuilder.Version, Features = new() { "ret_1" } }
    };

    private static ScanRequest Request(string? from = null, string? to = null, params string[] ids)
    {
        var bull = new BullishEngulfingPattern();
        return new ScanRequest(ids.Length == 0 ? new List<string> { "2330" } : ids.ToList(), new() { (bull, PatternParameterValues.FromDefaults(bull.Parameters)) }, new(),
            null, from, to, null, new TechnicalConditions(), 0, 0, false, new IndicatorSettings());
    }

    private static (ModelSignalService Service, FakeScorer Scorer) Make(Dictionary<string, List<StockDataPoint>> data)
    {
        var loader = new MlFeatureTests.FakeLoader { Data = data };
        var scorer = new FakeScorer(Model());
        return (new ModelSignalService(loader, new MlFeatureTests.FakeIndex(), new NameRepo(), new FakeProvider(scorer)), scorer);
    }

    [Fact]
    public async Task 模型單獨_分數達門檻的日子是訊號_沒有冷卻就每個符合的日子都算()
    {
        var series = Zigzag();
        var (service, _) = Make(new() { ["2330"] = series });

        var result = await service.ScanAsync(Request(), Model(), 0.5, 0);

        // 偶數日 (index ≥ 60) 分數 0.8：60, 62, …, 98
        Assert.Equal(Enumerable.Range(30, 20).Select(k => k * 2).OrderBy(i => i), result.Matches.Select(m => m.SignalIndex).OrderBy(i => i));
        var first = result.Matches.OrderBy(m => m.SignalIndex).First();
        Assert.Equal((series[60].Date, 0.8, "名稱2330", "測試模型", 0), (first.SignalDate, first.Strength, first.StockName, first.PatternName, first.WindowStart));
        Assert.Same(series, result.FullCandles["2330"]);
    }

    [Fact]
    public async Task 模型單獨_冷卻期內的訊號略過_從上一個保留的訊號算起()
    {
        var (service, _) = Make(new() { ["2330"] = Zigzag() });
        var result = await service.ScanAsync(Request(), Model(), 0.5, 10);
        // 60 保留 → 62 ~ 70 略過 → 72 保留 → 84 → 96
        Assert.Equal(new[] { 60, 72, 84, 96 }, result.Matches.Select(m => m.SignalIndex).OrderBy(i => i));
    }

    [Fact]
    public async Task 模型單獨_日期範圍_沒資料的股票_門檻太高都沒訊號()
    {
        var series = Zigzag();
        var (service, _) = Make(new() { ["2330"] = series });

        var ranged = await service.ScanAsync(Request(series[80].Date, series[90].Date), Model(), 0.5, 0);
        Assert.Equal(new[] { 80, 82, 84, 86, 88, 90 }, ranged.Matches.Select(m => m.SignalIndex).OrderBy(i => i));

        var none = await service.ScanAsync(Request(null, null, "2330", "9999"), Model(), 0.9, 0);
        Assert.Empty(none.Matches);
        Assert.Equal(new[] { "9999" }, none.StocksWithoutData);
    }

    [Fact]
    public async Task 型態加模型_只留分數達門檻的型態訊號_特徵不足的排除_分數取代強度()
    {
        var series = Zigzag();
        var (service, scorer) = Make(new());
        var scan = new PatternScanResult();
        foreach (int index in new[] { 30, 60, 61, 62 })   // 30：特徵不足；61 奇數日分數 0.2
            scan.Matches.Add(new PatternMatch { StockId = "2330", PatternName = "型態", WindowStart = index, SignalIndex = 0, Strength = 0.1 });
        scan.FullCandles["2330"] = series;

        int excluded = await service.FilterAsync(scan, Model(), 0.5);

        Assert.Equal(2, excluded);
        Assert.Equal(new[] { 60, 62 }, scan.Matches.Select(m => m.WindowStart).OrderBy(i => i));
        Assert.All(scan.Matches, m => Assert.Equal(0.8, m.Strength));
        Assert.Equal(1, scorer.Calls);   // 同一檔股票一次批次打分
    }

    [Fact]
    public async Task 回測_模型單獨_進出場規則與型態回測相同_並記錄來源說明()
    {
        var series = Zigzag();
        var (signals, _) = Make(new() { ["2330"] = series });
        var service = new BacktestService(new MlFeatureTests.FakeScan(), signals);

        var result = await service.RunAsync(Request(), new BacktestRules { HoldDays = 3, FeeDiscount = 0 },
            new SignalSourceOptions { Source = SignalSource.Model, Model = Model(), Threshold = 0.5, CooldownDays = 10 });

        Assert.Equal(4, result.SignalCount);
        Assert.Contains("測試模型", result.SourceText);
        var trade = result.Trades.OrderBy(t => t.SignalDate).First();
        Assert.Equal(series[60].Date, trade.SignalDate);
        Assert.Equal(series[61].Date, trade.EntryDate);
        Assert.Equal(series[61].Open, trade.EntryPrice);
        Assert.Equal(series[63].Date, trade.ExitDate);            // 持有 3 日：進場日算第 1 天
        Assert.Equal(series[63].Close, trade.ExitPrice);
        Assert.Equal(0.8, trade.Strength);
    }

    [Fact]
    public async Task 回測_型態加模型_記錄被排除筆數()
    {
        var series = Zigzag();
        var scan = new MlFeatureTests.FakeScan { SignalIndices = new() { 60, 61, 62 } };
        scan.Candles["2330"] = series;
        var (signals, _) = Make(new());
        var service = new BacktestService(scan, signals);

        var result = await service.RunAsync(Request(), new BacktestRules { HoldDays = 3 },
            new SignalSourceOptions { Source = SignalSource.PatternAndModel, Model = Model(), Threshold = 0.5 });

        Assert.Equal(2, result.SignalCount);
        Assert.Equal(1, result.ExcludedByModel);
        Assert.Contains("手寫型態＋模型", result.SourceText);
    }

    [Fact]
    public async Task 回測_手寫型態來源不受影響_沒選模型或模型不能用就拒絕()
    {
        var scan = new MlFeatureTests.FakeScan { SignalIndices = new() { 60 } };
        scan.Candles["2330"] = Zigzag();
        var (signals, _) = Make(new());
        var service = new BacktestService(scan, signals);

        var plain = await service.RunAsync(Request(), new BacktestRules { HoldDays = 3 });
        Assert.Equal(("手寫型態", 1, 0), (plain.SourceText, plain.SignalCount, plain.ExcludedByModel));

        var noModel = await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunAsync(Request(), new BacktestRules(), new SignalSourceOptions { Source = SignalSource.Model }));
        Assert.Contains("選擇", noModel.Message);
        var bad = await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunAsync(Request(), new BacktestRules(),
            new SignalSourceOptions { Source = SignalSource.Model, Model = Model("特徵版本不同") }));
        Assert.Contains("特徵版本不同", bad.Message);
    }
}
