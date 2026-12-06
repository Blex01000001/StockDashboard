using System.Text.Json;
using StockDashboard.Models.Ml;
using StockDashboard.Services.Ml;

namespace StockDashboard.Tests;

public class MlModelTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ml");

    private static MlPaths Paths(string modelDir) => new(Path.Combine(Path.GetTempPath(), "unused"), modelDir, "ml");

    [Fact]
    public void 目錄讀得到固定資料模型_可用()
    {
        var model = Assert.Single(new ModelCatalog(Paths(Fixtures)).List());
        Assert.Equal("demo_model", model.Id);
        Assert.True(model.Usable, model.Problem);
        Assert.Equal(8, model.Meta.Features.Count);
        Assert.Equal(("lightgbm", 10, 1), (model.Meta.ModelType, model.Meta.HoldDays, model.Meta.Onnx.OutputIndex));
        Assert.Equal(model.Id, new ModelCatalog(Paths(Fixtures)).Find("DEMO_MODEL")?.Id);
    }

    [Fact]
    public void ONNX_打分與_Python_一致_含缺值與特徵子集順序()
    {
        var model = new ModelCatalog(Paths(Fixtures)).List()[0];
        using var scorer = new OnnxModelScorer(model);
        var cases = JsonSerializer.Deserialize<List<Case>>(File.ReadAllText(Path.Combine(model.Dir, "expected.json")))!;
        Assert.Equal(40, cases.Count);

        // 組成完整特徵向量：模型用到的 8 個放對位置，其餘填 123 (模型不該用到它們，填什麼都不影響分數)
        var rows = cases.Select(c =>
        {
            var row = Enumerable.Repeat(123.0, FeatureBuilder.Count).ToArray();
            foreach (var (name, value) in c.Values) row[Array.IndexOf(FeatureBuilder.Names, name)] = value ?? double.NaN;
            return row;
        }).ToList();
        var scores = scorer.Score(rows);

        for (int i = 0; i < cases.Count; i++) Assert.Equal(cases[i].Expected, scores[i], 5);
        Assert.True(scores.Distinct().Count() > 5);   // 不是每列都同一個值
    }

    private sealed record Case(Dictionary<string, double?> Values, double Expected)
    {
        [System.Text.Json.Serialization.JsonPropertyName("values")] public Dictionary<string, double?> Values { get; init; } = Values;
        [System.Text.Json.Serialization.JsonPropertyName("expected")] public double Expected { get; init; } = Expected;
    }

    private static string CopyModel(Action<string> tamper)
    {
        var root = Path.Combine(Path.GetTempPath(), $"models-{Guid.NewGuid():N}");
        var dir = Path.Combine(root, "m1");
        Directory.CreateDirectory(dir);
        foreach (var f in Directory.GetFiles(Path.Combine(Fixtures, "demo_model"))) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)));
        tamper(dir);
        return root;
    }

    [Fact]
    public void 不能用的模型_說明原因()
    {
        string Problem(Action<string> tamper)
        {
            var root = CopyModel(tamper);
            try { return new ModelCatalog(Paths(root)).List().Single().Problem ?? "(可用)"; }
            finally { Directory.Delete(root, true); }
        }
        string Replace(string dir, string from, string to) { var p = Path.Combine(dir, "meta.json"); File.WriteAllText(p, File.ReadAllText(p).Replace(from, to)); return p; }

        Assert.Contains("特徵版本", Problem(d => Replace(d, "\"feature_version\": 1", "\"feature_version\": 99")));
        Assert.Contains("找不到", Problem(d => File.Delete(Path.Combine(d, "model.onnx"))));
        Assert.Contains("不在目前的特徵清單", Problem(d => Replace(d, "\"rsi_6\"", "\"rsi_999\"")));
        Assert.Contains("讀取失敗", Problem(d => File.WriteAllText(Path.Combine(d, "meta.json"), "{ 壞掉")));
    }

    [Fact]
    public void 沒有模型資料夾_回傳空清單()
    {
        Assert.Empty(new ModelCatalog(Paths(Path.Combine(Path.GetTempPath(), $"nope-{Guid.NewGuid():N}"))).List());
    }

    [Fact]
    public void 模型提供者_同一模型回傳同一個實例()
    {
        var model = new ModelCatalog(Paths(Fixtures)).List()[0];
        var provider = new ModelScorerProvider();
        Assert.Same(provider.Get(model), provider.Get(model));
    }
}

public class MlUiLauncherTests
{
    [Fact]
    public void 找不到啟動腳本_回傳失敗說明_不丟例外()
    {
        var paths = new MlPaths(Path.GetTempPath(), Path.GetTempPath(), Path.Combine(Path.GetTempPath(), $"noml-{Guid.NewGuid():N}"), uiPort: 59123);
        using var launcher = new MlUiLauncher(paths);

        var (ok, message) = launcher.Start();

        Assert.False(ok);
        Assert.Contains("找不到啟動腳本", message);
        Assert.False(launcher.OwnsRunningProcess);
        Assert.False(launcher.IsReachable());
        Assert.Equal("http://localhost:59123", launcher.Url);
        launcher.Stop();   // 沒有啟動過也不會出錯
    }
}
