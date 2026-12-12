using StockDashboard.Repositories;
using StockDashboard.Tests;
using Microsoft.Extensions.Configuration;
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
    }

    private sealed class FakeActionSync(bool block = false) : IStockCorporateActionSyncService
    {
        public List<string> Ids { get; } = new();
        public List<string?> Tokens { get; } = new();   // 每次呼叫當下看到的 FinMindToken.Current
        public int LockedFirstCalls { get; set; }          // 前 N 次回傳 database is locked
        public Task<StockCorporateActionSyncResult> SyncAsync(IReadOnlyList<string> stockIds, IProgress<StockCorporateActionSyncProgress>? progress, CancellationToken cancellationToken, bool forceReload = false)
        {
            Tokens.Add(FinMindToken.Current);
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

    private async Task<(FinMindBackfillRunner Runner, FakeActionSync Action, FakeInstitutionalSync Inst, StockCorporateActionRepository Repo)> CreateAsync(bool block = false, params string[] ids) =>
        await CreateAsync(null, block, ids);

    private async Task<(FinMindBackfillRunner Runner, FakeActionSync Action, FakeInstitutionalSync Inst, StockCorporateActionRepository Repo)> CreateAsync(string? token, bool block, params string[] ids)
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
            .BuildServiceProvider();
        return (new FinMindBackfillRunner(services.GetRequiredService<IServiceScopeFactory>(),
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["FinMind:Token"] = token }).Build()), action, inst, repo);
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
    public async Task 剩餘檔數_依同步紀錄計算()
    {
        var (runner, _, _, repo) = await CreateAsync(false, "2330", "2317");
        await repo.LogSyncedAsync("2330", DateTime.Now);

        var remaining = await runner.GetRemainingAsync();

        Assert.Equal(new FinMindBackfillRemaining(2, 1, 2), remaining);
    }

    [Fact]
    public async Task 會員回補_只有指定useToken才帶Token_沒設定Token時維持匿名()
    {
        var (runner, action, _, _) = await CreateAsync("abc", false, "2330");
        Assert.True(runner.HasToken);
        runner.Start(autoResume: false);
        await WaitAsync(runner);
        runner.Start(autoResume: false, useToken: true);
        await WaitAsync(runner);
        Assert.Equal(new string?[] { null }, action.Tokens.Take(1));   // 一般回補不帶
        Assert.Equal("abc", action.Tokens.Last());                     // 第二次 (會員回補) 帶 Token
        Assert.Null(FinMindToken.Current);                              // 不影響呼叫端

        var (noToken, action2, _, _) = await CreateAsync(null, false, "2330");
        Assert.False(noToken.HasToken);
        noToken.Start(autoResume: false, useToken: true);
        await WaitAsync(noToken);
        Assert.Null(action2.Tokens.Single());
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

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public HttpRequestMessage? Last { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Last = request;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        }
    }
}
