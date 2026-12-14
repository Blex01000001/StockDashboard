using StockDashboard.Repositories;
using StockDashboard.Tests;
using Microsoft.Extensions.DependencyInjection;
using StockDashboard.Models;
using StockDashboard.Repositories.Implements;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services;

public class FinMindBackfillRunnerTests : IDisposable
{
    private readonly TempSqliteDb _db = new();
    public void Dispose() => _db.Dispose();

    private sealed class Industries(params string[] ids) : IIndustryRepository
    {
        public Task<List<IndustryOption>> GetIndustriesAsync() => Task.FromResult(new List<IndustryOption> { new("24", "半導體業", ids.Length) });
        public Task<List<string>> GetStockIdsByIndustryAsync(string industryCode) => Task.FromResult(ids.ToList());
        public Task<string?> GetIndustryCodeAsync(string stockId) => Task.FromResult<string?>(null);
    }

    private sealed class FakeActionSync(bool block = false) : IStockCorporateActionSyncService
    {
        public List<string> Ids { get; } = new();
        public List<int?> Delays { get; } = new();   // 每次呼叫當下看到的請求間隔指定
        public List<string?> Tokens { get; } = new();   // 每次呼叫當下看到的 FinMindToken.Current
        public int LockedFirstCalls { get; set; }          // 前 N 次回傳 database is locked
        public Task<StockCorporateActionSyncResult> SyncAsync(IReadOnlyList<string> stockIds, IProgress<StockCorporateActionSyncProgress>? progress, CancellationToken cancellationToken, bool forceReload = false)
        {
            Tokens.Add(FinMindToken.Current);
            Delays.Add(FinMindToken.DelayOverrideMs);
            if (LockedFirstCalls > 0)
            {
                LockedFirstCalls--;
                return Task.FromResult(new StockCorporateActionSyncResult { Error = "SQLite Error 5: 'database is locked'." });
            }
            Ids.AddRange(stockIds);
            return Task.FromResult(new StockCorporateActionSyncResult { StocksDone = block ? 1 : stockIds.Count, Requests = 3, Blocked = block, Error = block ? "limit" : null });
        }
    }

    private sealed class FakeInstitutionalSync : IFinMindSyncService
    {
        public List<string> Ids { get; } = new();
        public Task<FinMindSyncResult> SyncAsync(IReadOnlyList<string> stockIds, bool fullReload, IProgress<FinMindSyncProgress>? progress, CancellationToken cancellationToken)
        {
            Ids.AddRange(stockIds);
            return Task.FromResult(new FinMindSyncResult { StocksDone = stockIds.Count, Requests = 2 });
        }
    }

    private readonly List<IFinMindDatasetSync> _datasets = new();   // 測試要加入的其他資料集 (要在 CreateAsync 之前加)

    private sealed class FakeDataset(string label, Func<IReadOnlyList<string>, FinMindSyncResult> sync, params string[] pending) : IFinMindDatasetSync
    {
        public List<string> Ids { get; } = new();
        public int Calls { get; private set; }
        public string Dataset => "Fake" + label;
        public string Label => label;
        public int RequestsPerStock => 1;
        public int FreshDays => 7;
        public Task<List<string>> GetPendingAsync(IReadOnlyList<string> stockIds) => Task.FromResult(stockIds.Where(pending.Contains).ToList());
        public Task<FinMindSyncResult> SyncAsync(IReadOnlyList<string> stockIds, bool fullReload, IProgress<FinMindSyncProgress>? progress, CancellationToken cancellationToken)
        {
            Calls++;
            Ids.AddRange(stockIds);
            return Task.FromResult(sync(stockIds));
        }
    }

    private async Task<(FinMindBackfillRunner Runner, FakeActionSync Action, FakeInstitutionalSync Inst, StockCorporateActionRepository Repo)> CreateAsync(bool block = false, params string[] ids)
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        var repo = new StockCorporateActionRepository(_db.Configuration);
        var action = new FakeActionSync(block);
        var inst = new FakeInstitutionalSync();
        var services = new ServiceCollection()
            .AddSingleton<IIndustryRepository>(new Industries(ids))
            .AddSingleton<IStockCorporateActionRepository>(repo)
            .AddSingleton<IInstitutionalRepository>(new InstitutionalRepository(_db.Configuration))
            .AddSingleton<IStockCorporateActionSyncService>(action)
            .AddSingleton<IFinMindSyncService>(inst)
            .AddSingleton<IEnumerable<IFinMindDatasetSync>>(_datasets)
            .BuildServiceProvider();
        return (new FinMindBackfillRunner(services.GetRequiredService<IServiceScopeFactory>()), action, inst, repo);
    }

    private static async Task WaitAsync(FinMindBackfillRunner runner)
    {
        for (int i = 0; i < 200 && runner.IsRunning; i++) await Task.Delay(25);
        Assert.False(runner.IsRunning);
    }

    [Fact]
    public async Task 回補_兩個階段只做還沒同步的_ETF排最後()
    {
        var (runner, action, inst, repo) = await CreateAsync(false, "2330", "0050", "2317", "1101");
        await repo.LogSyncedAsync("2317", DateTime.Now.AddDays(-10));   // 90 天內已同步 → 除權除息略過

        runner.Start(autoResume: false);
        await WaitAsync(runner);

        Assert.Equal(new[] { "1101", "2330", "0050" }, action.Ids);        // 2317 略過；一般股票在前、ETF (00 開頭) 在後
        Assert.Equal(new[] { "1101", "2317", "2330", "0050" }, inst.Ids);   // 三大法人沒有紀錄 → 全做
        Assert.True(runner.LastResult!.Completed);
        Assert.Equal((3, 4, 5), (runner.LastResult.ActionStocks, runner.LastResult.InstitutionalStocks, runner.LastResult.Requests));
    }

    [Fact]
    public async Task 回補_額度用完就停止_不做下一個階段()
    {
        var (runner, action, inst, _) = await CreateAsync(true, "2330", "2317");

        runner.Start(autoResume: false);
        await WaitAsync(runner);

        Assert.True(runner.LastResult!.Blocked);
        Assert.NotNull(runner.LastResult.BlockedAt);
        Assert.False(runner.LastResult.Completed);
        Assert.Empty(inst.Ids);
    }

    [Fact]
    public async Task 只回補單一資料集_不碰除權除息與三大法人_帶Token_額度用完後再按接著做()
    {
        bool block = true;
        var holding = new FakeDataset("股權分散表", ids => block ? new FinMindSyncResult { StocksDone = 1, Requests = 1, Blocked = true, Error = "limit" } : new FinMindSyncResult { StocksDone = ids.Count, Requests = ids.Count }, "2330", "2317");
        var other = new FakeDataset("月營收", ids => new FinMindSyncResult { StocksDone = ids.Count }, "2330");
        _datasets.Add(other); _datasets.Add(holding);
        var (runner, action, inst, _) = await CreateAsync(false, "2330", "2317");

        runner.StartDataset(holding.Dataset, autoResume: false, memberToken: "abc");
        await WaitAsync(runner);
        Assert.True(runner.LastResult!.Blocked);
        Assert.False(runner.LastResult.Completed);

        block = false;
        runner.StartDataset(holding.Dataset, autoResume: false);
        await WaitAsync(runner);

        Assert.True(runner.LastResult!.Completed);
        Assert.Equal(2, holding.Calls);
        Assert.Equal(0, other.Calls);
        Assert.Empty(action.Ids);
        Assert.Empty(inst.Ids);
        Assert.Null(FinMindToken.Current);
    }

    [Fact]
    public async Task 剩餘檔數_依同步紀錄計算()
    {
        var (runner, _, _, repo) = await CreateAsync(false, "2330", "2317");
        await repo.LogSyncedAsync("2330", DateTime.Now);

        var remaining = await runner.GetRemainingAsync();

        Assert.Equal((2, 1, 2), (remaining.Total, remaining.Actions, remaining.Institutional));
        Assert.Empty(remaining.Datasets);
    }

    [Fact]
    public async Task 會員回補_只有帶Token的那次回補用Token_結束後不留下()
    {
        var (runner, action, _, _) = await CreateAsync(false, "2330");
        runner.Start(autoResume: false);
        await WaitAsync(runner);
        runner.Start(autoResume: false, memberToken: " abc ");
        await WaitAsync(runner);
        runner.Start(autoResume: false);   // 沒重新輸入就是匿名
        await WaitAsync(runner);

        Assert.Equal(new string?[] { null, "abc", null }, action.Tokens);
        Assert.Null(FinMindToken.Current);
    }

    [Fact]
    public async Task 回補_請求間隔只在該次回補生效_匿名會員共用()
    {
        Assert.Equal(2000, FinMindToken.DelayMs(2000));
        var (runner, action, _, _) = await CreateAsync(false, "2330");
        runner.Start(autoResume: false, memberToken: "abc", delayMs: 300);
        await WaitAsync(runner);
        runner.Start(autoResume: false);
        await WaitAsync(runner);

        Assert.Equal(new int?[] { 300, null }, action.Delays);
        Assert.Null(FinMindToken.DelayOverrideMs);
        FinMindToken.DelayOverrideMs = 300;
        try { Assert.Equal(300, FinMindToken.DelayMs(2000)); }
        finally { FinMindToken.DelayOverrideMs = null; }
    }

    [Fact]
    public async Task 全部重新下載_忽略90天規則_只做除權除息_做完清掉標記()
    {
        var (runner, action, inst, repo) = await CreateAsync(false, "2330", "2317");
        await repo.LogSyncedAsync("2330", DateTime.Now.AddDays(-10));   // 一般回補會略過，重新下載要重抓

        runner.StartActionReload(autoResume: false);
        await WaitAsync(runner);

        Assert.Equal(new[] { "2317", "2330" }, action.Ids.OrderBy(i => i));
        Assert.Empty(inst.Ids);   // 不做三大法人
        Assert.True(runner.LastResult!.Completed);
        Assert.Null(await repo.GetReloadCutoffAsync());
        Assert.Null(await runner.GetActionReloadStatusAsync());
    }

    [Fact]
    public async Task 全部重新下載_中斷後續傳_只做還沒重抓的()
    {
        var (runner, action, _, repo) = await CreateAsync(true, "2330", "2317");
        await repo.LogSyncedAsync("2330", DateTime.Now.AddDays(-10));
        await repo.LogSyncedAsync("2317", DateTime.Now.AddDays(-10));

        runner.StartActionReload(autoResume: false);   // 額度用完而停止
        await WaitAsync(runner);
        Assert.True(runner.LastResult!.Blocked);
        var status = await runner.GetActionReloadStatusAsync();
        Assert.Equal(2, status!.Value.Pending);   // 標記留著

        await repo.LogSyncedAsync("2317", DateTime.Now);   // 模擬 2317 已重抓完
        Assert.Equal(1, (await runner.GetActionReloadStatusAsync())!.Value.Pending);
        action.Ids.Clear();
        runner.StartActionReload(autoResume: false);
        await WaitAsync(runner);

        Assert.Equal(new[] { "2330" }, action.Ids);   // 2317 不重抓
    }

    [Fact]
    public async Task 全部重新下載_可取消標記()
    {
        var (runner, _, _, repo) = await CreateAsync(true, "2330");
        runner.StartActionReload(autoResume: false);
        await WaitAsync(runner);
        Assert.NotNull(await runner.GetActionReloadStatusAsync());

        await runner.CancelActionReloadAsync();

        Assert.Null(await runner.GetActionReloadStatusAsync());
    }

    [Fact]
    public async Task 回補_資料庫被鎖定_稍等後重試而不是直接中斷()
    {
        var (runner, action, _, _) = await CreateAsync(false, "2330");
        action.LockedFirstCalls = 1;

        runner.Start(autoResume: false);
        for (int i = 0; i < 400 && runner.IsRunning; i++) await Task.Delay(25);

        Assert.False(runner.IsRunning);
        Assert.Null(runner.LastResult!.Error);
        Assert.True(runner.LastResult.Completed);
        Assert.Equal(new[] { "2330" }, action.Ids);
    }

    [Fact]
    public async Task Token處理器_有Token才加Authorization標頭()
    {
        var inner = new CaptureHandler();
        using var http = new HttpClient(new FinMindTokenHandler { InnerHandler = inner });

        await http.GetAsync("http://localhost/x");
        Assert.Null(inner.Last!.Headers.Authorization);

        FinMindToken.Current = "tok123";
        try { await http.GetAsync("http://localhost/x"); }
        finally { FinMindToken.Current = null; }
        Assert.Equal("Bearer tok123", inner.Last!.Headers.Authorization!.ToString());
    }

    [Fact]
    public async Task Token處理器_連線錯誤會重試_成功就回傳且保留Token標頭()
    {
        var inner = new FlakyHandler(failures: 2);
        using var http = new HttpClient(new FinMindTokenHandler { InnerHandler = inner, RetryDelays = [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero] });
        FinMindToken.Current = "tok";
        try { using var r = await http.GetAsync("http://localhost/x?a=1"); Assert.True(r.IsSuccessStatusCode); }
        finally { FinMindToken.Current = null; }

        Assert.Equal(3, inner.Calls);
        Assert.Equal("Bearer tok", inner.LastAuth);
    }

    [Fact]
    public async Task Token處理器_重試用完仍失敗_訊息包含內層錯誤與重試次數()
    {
        var inner = new FlakyHandler(failures: 99);
        using var http = new HttpClient(new FinMindTokenHandler { InnerHandler = inner, RetryDelays = [TimeSpan.Zero, TimeSpan.Zero] });

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("http://localhost/x"));

        Assert.Equal(3, inner.Calls);
        Assert.Contains("connection reset", ex.Message);
        Assert.Contains("已重試 2 次", ex.Message);
    }

    private sealed class FlakyHandler(int failures) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string? LastAuth { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            LastAuth = request.Headers.Authorization?.ToString();
            if (Calls <= failures) throw new HttpRequestException("An error occurred while sending the request.", new IOException("connection reset"));
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        }
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public HttpRequestMessage? Last { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Last = request;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        }
    }

    [Fact]
    public async Task 回補_其他資料集接在三大法人後面_只做待辦的檔_會員等級不足的略過不影響後面()
    {
        var revenue = new FakeDataset("月營收", ids => new FinMindSyncResult { StocksDone = ids.Count, Requests = ids.Count }, "2330");
        var holding = new FakeDataset("股權分散表", _ => new FinMindSyncResult { LevelDenied = true, Requests = 1, Error = "股權分散表：需要更高等級" }, "2330", "2317");
        var margin = new FakeDataset("融資融券", ids => new FinMindSyncResult { StocksDone = ids.Count, Requests = ids.Count }, "2330", "2317");
        _datasets.AddRange(new IFinMindDatasetSync[] { revenue, holding, margin });
        var (runner, _, inst, _) = await CreateAsync(false, "2330", "2317");

        runner.Start(autoResume: false);
        await WaitAsync(runner);

        var result = runner.LastResult!;
        Assert.True(result.Completed);
        Assert.Equal(new[] { "2330" }, revenue.Ids);                 // 2317 不在待辦
        Assert.Equal(new[] { "2317", "2330" }, margin.Ids);          // 被略過的股權分散表不擋後面的
        Assert.Equal(1, result.DatasetStocks["月營收"]);
        Assert.Equal(2, result.DatasetStocks["融資融券"]);
        Assert.Contains("股權分散表", Assert.Single(result.Denied));

        // 剩餘檔數 (股權分散表沒做成功，仍是待辦)
        var remaining = await runner.GetRemainingAsync();
        Assert.Equal(new[] { 1, 2, 2 }, remaining.Datasets.Select(d => d.Pending));
        Assert.False(remaining.AllDone);
    }

    [Fact]
    public async Task 回補_其他資料集達上限就停止_後面的不做()
    {
        var revenue = new FakeDataset("月營收", ids => new FinMindSyncResult { StocksDone = 1, Requests = 1, Blocked = true, Error = "limit" }, "2330", "2317");
        var margin = new FakeDataset("融資融券", ids => new FinMindSyncResult { StocksDone = ids.Count }, "2330");
        _datasets.AddRange(new IFinMindDatasetSync[] { revenue, margin });
        var (runner, _, _, _) = await CreateAsync(false, "2330", "2317");

        runner.Start(autoResume: false);
        await WaitAsync(runner);

        Assert.True(runner.LastResult!.Blocked);
        Assert.False(runner.LastResult.Completed);
        Assert.Equal(1, runner.LastResult.DatasetStocks["月營收"]);
        Assert.Equal(0, margin.Calls);
    }
}
