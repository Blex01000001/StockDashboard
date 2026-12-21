using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Implements;
using StockDashboard.Services;

namespace StockDashboard.Tests;

public sealed class DailyUpdateServiceTests : IDisposable
{
    private readonly TempSqliteDb _db = new();
    public void Dispose() => _db.Dispose();

    private static readonly DateTime Now = new(2026, 12, 2, 18, 0, 0);

    private sealed class FakeMarket : IMarketDailySyncService
    {
        public MarketDailySyncResult Result { get; set; } = new() { DaysWithData = 2, RowsWritten = 2500, Requests = 2 };
        public Exception? Throw { get; set; }
        public int Calls { get; private set; }
        public Task<MarketDailySyncResult> SyncRecentAsync(IProgress<MarketDailySyncProgress>? progress, CancellationToken ct) { Calls++; return Result_(); }
        private Task<MarketDailySyncResult> Result_() => Throw != null ? Task.FromException<MarketDailySyncResult>(Throw) : Task.FromResult(Result);
        public Task<MarketDailySyncResult> SyncAsync(DateTime from, DateTime to, IProgress<MarketDailySyncProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
        public Task<MarketDailySyncResult> BackfillAsync(IProgress<MarketDailySyncProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeInstitutional : IInstitutionalSyncService
    {
        public InstitutionalSyncResult Result { get; set; } = new() { DaysWithData = 2, RowsWritten = 3000, Requests = 4 };
        public (DateTime From, DateTime To)? Range { get; private set; }
        public int Calls { get; private set; }
        public Task<InstitutionalSyncResult> SyncAsync(DateTime from, DateTime to, IProgress<InstitutionalSyncProgress>? progress, CancellationToken ct)
        {
            Calls++;
            Range = (from, to);
            return Task.FromResult(Result);
        }
    }

    private sealed class FakeIndex : IMarketIndexSyncService
    {
        public MarketIndexSyncResult Twii { get; set; } = new() { RowsWritten = 1700, FirstDate = "2020-01-02", LastDate = "2026-12-02" };
        public MarketIndexSyncResult Sox { get; set; } = new() { RowsWritten = 1750, FirstDate = "2020-01-02", LastDate = "2026-12-01" };
        public List<string> Calls { get; } = new();
        public Task<MarketIndexSyncResult> SyncTwiiAsync(CancellationToken ct) { Calls.Add("TWII"); return Task.FromResult(Twii); }
        public Task<MarketIndexSyncResult> SyncSoxAsync(CancellationToken ct) { Calls.Add("SOX"); return Task.FromResult(Sox); }
        public Task<MarketIndexSyncResult> SyncOtcAsync(CancellationToken ct) { Calls.Add("OTC"); return Task.FromResult(new MarketIndexSyncResult()); }
        public Task<MarketIndexSyncResult> SyncUsdTwdAsync(CancellationToken ct) { Calls.Add("USDTWD"); return Task.FromResult(new MarketIndexSyncResult()); }
    }

    private (DailyUpdateService Service, FakeMarket Market, FakeInstitutional Inst, FakeIndex Index) Build()
    {
        var market = new FakeMarket();
        var inst = new FakeInstitutional();
        var index = new FakeIndex();
        return (new DailyUpdateService(market, inst, new InstitutionalRepository(_db.Configuration), index, () => Now), market, inst, index);
    }

    private async Task InitAsync() => await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);

    [Fact]
    public async Task 四步依序執行_全部成功()
    {
        await InitAsync();
        var (service, market, inst, index) = Build();

        var result = await service.RunAsync(null, CancellationToken.None);

        Assert.Equal(new[] { "全市場日線", "三大法人", "加權指數", "費半", "櫃買指數", "美元兌台幣" }, result.Steps.Select(s => s.Name));
        Assert.All(result.Steps, s => Assert.Equal(DailyStepStatus.Done, s.Status));
        Assert.False(result.HasError);
        Assert.False(result.Cancelled);
        Assert.Equal((1, 1), (market.Calls, inst.Calls));
        Assert.Equal(new[] { "TWII", "SOX", "OTC", "USDTWD" }, index.Calls);
        Assert.Contains("寫入 2500 筆", result.Steps[0].Summary);
        Assert.Contains("寫入 1700 筆", result.Steps[2].Summary);
    }

    [Fact]
    public async Task 已是最新_日線與三大法人顯示已是最新()
    {
        await InitAsync();
        var (service, market, inst, _) = Build();
        market.Result = new MarketDailySyncResult();           // 0 個請求
        inst.Result = new InstitutionalSyncResult();

        var result = await service.RunAsync(null, CancellationToken.None);

        Assert.Equal("已是最新", result.Steps[0].Summary);
        Assert.StartsWith("已是最新", result.Steps[1].Summary);
    }

    [Fact]
    public async Task 三大法人範圍_沒有資料補最近7天_有資料從最後一天補起_超過30天只補30天()
    {
        await InitAsync();
        var (service, _, inst, _) = Build();

        await service.RunAsync(null, CancellationToken.None);
        Assert.Equal((new DateTime(2026, 11, 25), new DateTime(2026, 12, 2)), inst.Range);   // 沒有資料：最近 7 天

        var repo = new InstitutionalRepository(_db.Configuration);
        await repo.UpsertTradingAsync(new[] { new InstitutionalDailyEntity { StockId = "2330", TradeDate = "2026-11-27", TotalNet = 1 } });
        await service.RunAsync(null, CancellationToken.None);
        Assert.Equal((new DateTime(2026, 11, 27), new DateTime(2026, 12, 2)), inst.Range);   // 從最後一個有資料的日期補起

        await repo.UpsertTradingAsync(new[] { new InstitutionalDailyEntity { StockId = "2330", TradeDate = "2026-11-27", TotalNet = 1 } });
        _db.Execute("DELETE FROM InstitutionalDaily; INSERT INTO InstitutionalDaily (StockId, TradeDate, TotalNet) VALUES ('2330', '2026-08-01', 1);");
        var clipped = await service.RunAsync(null, CancellationToken.None);
        Assert.Equal((new DateTime(2026, 11, 2), new DateTime(2026, 12, 2)), inst.Range);    // 最多補 30 天
        Assert.Contains("只補最近 30 天", clipped.Steps[1].Summary);
    }

    [Fact]
    public async Task 日線出錯_三大法人略過_Yahoo那組照常執行()
    {
        await InitAsync();
        var (service, market, inst, index) = Build();
        market.Result = new MarketDailySyncResult { Error = "2026-12-01：證交所回應 HTTP 403 Forbidden" };

        var result = await service.RunAsync(null, CancellationToken.None);

        Assert.Equal(new[] { DailyStepStatus.Failed, DailyStepStatus.Skipped, DailyStepStatus.Done, DailyStepStatus.Done, DailyStepStatus.Done, DailyStepStatus.Done }, result.Steps.Select(s => s.Status));
        Assert.Contains("403", result.Steps[0].Summary);
        Assert.Equal(0, inst.Calls);                      // 同一個來源出錯：不再請求證交所
        Assert.Equal(new[] { "TWII", "SOX", "OTC", "USDTWD" }, index.Calls);
        Assert.True(result.HasError);
    }

    [Fact]
    public async Task 加權指數出錯_費半略過_證交所那組不受影響()
    {
        await InitAsync();
        var (service, _, _, index) = Build();
        index.Twii = new MarketIndexSyncResult { Error = "Yahoo 回應請求過多 (HTTP 429)，請稍後再試" };

        var result = await service.RunAsync(null, CancellationToken.None);

        Assert.Equal(new[] { DailyStepStatus.Done, DailyStepStatus.Done, DailyStepStatus.Failed, DailyStepStatus.Skipped, DailyStepStatus.Done, DailyStepStatus.Skipped }, result.Steps.Select(s => s.Status));
        Assert.Equal(new[] { "TWII", "OTC" }, index.Calls);       // 費半、匯率沒有再請求 (同一個 Yahoo)；櫃買來自櫃買中心，照常執行
    }

    [Fact]
    public async Task Yahoo單一代號查無資料_不影響同組後面的步驟()
    {
        await InitAsync();
        var (service, _, _, index) = Build();
        index.Sox = new MarketIndexSyncResult { Error = "Yahoo 回應錯誤：No data found, symbol may be delisted", SymbolMissing = true };

        var result = await service.RunAsync(null, CancellationToken.None);

        Assert.Equal(new[] { DailyStepStatus.Done, DailyStepStatus.Done, DailyStepStatus.Done, DailyStepStatus.Failed, DailyStepStatus.Done, DailyStepStatus.Done }, result.Steps.Select(s => s.Status));
        Assert.Equal(new[] { "TWII", "SOX", "OTC", "USDTWD" }, index.Calls);
    }

    [Fact]
    public async Task 服務丟例外_該步驟失敗_不整個崩潰()
    {
        await InitAsync();
        var (service, market, _, _) = Build();
        market.Throw = new InvalidOperationException("資料庫鎖定");

        var result = await service.RunAsync(null, CancellationToken.None);

        Assert.Equal(DailyStepStatus.Failed, result.Steps[0].Status);
        Assert.Equal("資料庫鎖定", result.Steps[0].Summary);
        Assert.Equal(DailyStepStatus.Skipped, result.Steps[1].Status);
    }

    [Fact]
    public async Task 步驟停止後_後面的步驟都不執行()
    {
        await InitAsync();
        var (service, market, inst, index) = Build();
        market.Result = new MarketDailySyncResult { Cancelled = true };

        var result = await service.RunAsync(null, CancellationToken.None);

        Assert.True(result.Cancelled);
        Assert.Equal(new[] { DailyStepStatus.Cancelled, DailyStepStatus.Skipped, DailyStepStatus.Skipped, DailyStepStatus.Skipped, DailyStepStatus.Skipped, DailyStepStatus.Skipped }, result.Steps.Select(s => s.Status));
        Assert.Equal(0, inst.Calls);
        Assert.Empty(index.Calls);
    }

    [Fact]
    public async Task 一開始就取消_全部略過()
    {
        await InitAsync();
        var (service, market, _, _) = Build();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await service.RunAsync(null, cts.Token);

        Assert.True(result.Cancelled);
        Assert.All(result.Steps, s => Assert.Equal(DailyStepStatus.Skipped, s.Status));
        Assert.Equal(0, market.Calls);
    }
}

public class TwseSyncGateTests
{
    [Fact]
    public void 一次只允許一個_釋放後才能再取得_狀態改變時通知()
    {
        var gate = new TwseSyncGate();
        int changes = 0;
        gate.Changed += () => changes++;

        Assert.True(gate.TryEnter("全市場日線"));
        Assert.Equal("全市場日線", gate.Current);
        Assert.False(gate.TryEnter("一鍵更新"));          // 已被佔用
        Assert.Equal("全市場日線", gate.Current);

        gate.Exit();
        Assert.Null(gate.Current);
        Assert.True(gate.TryEnter("一鍵更新"));
        Assert.Equal(3, changes);                         // 進入、離開、再進入 (被拒絕的不通知)
    }

    [Fact]
    public async Task 一鍵更新背景執行者_執行中再按忽略_跑完釋放閘門並留下結果()
    {
        var release = new TaskCompletionSource();
        var services = new ServiceCollection();
        services.AddSingleton<ITwseSyncGate, TwseSyncGate>();
        services.AddScoped<IDailyUpdateService>(_ => new SlowUpdate(release.Task));
        using var provider = services.BuildServiceProvider();
        var gate = provider.GetRequiredService<ITwseSyncGate>();
        var runner = new DailyUpdateRunner(provider.GetRequiredService<IServiceScopeFactory>(), gate);

        Assert.True(runner.Start());
        Assert.True(runner.IsRunning);
        Assert.Equal(DailyUpdateRunner.GateName, gate.Current);
        Assert.False(runner.Start());                     // 執行中再按：忽略

        // 其他證交所同步在跑時，一鍵更新不能開始
        release.SetResult();
        for (int i = 0; i < 100 && runner.IsRunning; i++) await Task.Delay(20);
        Assert.False(runner.IsRunning);
        Assert.Null(gate.Current);
        Assert.NotNull(runner.LastResult);
        Assert.False(runner.LastResult!.HasError);

        Assert.True(gate.TryEnter("全市場日線"));
        Assert.False(runner.Start());                     // 閘門被佔用
        Assert.False(runner.IsRunning);
    }

    private sealed class SlowUpdate(Task gate) : IDailyUpdateService
    {
        public async Task<DailyUpdateResult> RunAsync(IProgress<DailyUpdateProgress>? progress, CancellationToken ct)
        {
            progress?.Report(new DailyUpdateProgress("全市場日線", "下載中"));
            await gate;
            var r = new DailyUpdateResult();
            r.Steps.Add(new DailyStepResult("全市場日線", DailyStepStatus.Done, "ok"));
            return r;
        }
    }
}

public class CommandLineModeTests
{
    [Fact]
    public void 命令列參數對應模式_沒指定回傳null()
    {
        Assert.Equal("update", CommandLineMode.GetMode(new[] { "--update" }));
        Assert.Equal("backfill", CommandLineMode.GetMode(new[] { "--urls", "x", "--BACKFILL" }));
        Assert.Null(CommandLineMode.GetMode(Array.Empty<string>()));
        Assert.Null(CommandLineMode.GetMode(new[] { "--launch-profile", "http" }));
    }

    private sealed class FakeUpdate(DailyUpdateResult result) : IDailyUpdateService
    {
        public Task<DailyUpdateResult> RunAsync(IProgress<DailyUpdateProgress>? progress, CancellationToken ct)
        {
            progress?.Report(new DailyUpdateProgress("全市場日線", "下載中"));
            progress?.Report(new DailyUpdateProgress("全市場日線", "下載中"));   // 重複訊息只印一次
            return Task.FromResult(result);
        }
    }

    private static DailyUpdateResult Result(bool cancelled, params DailyStepResult[] steps)
    {
        var r = new DailyUpdateResult { Cancelled = cancelled };
        r.Steps.AddRange(steps);
        return r;
    }

    [Fact]
    public async Task 一鍵更新_全部成功_結束碼0_印出每一步結果()
    {
        var writer = new StringWriter();
        var code = await CommandLineMode.UpdateAsync(new FakeUpdate(Result(false,
            new DailyStepResult("全市場日線", DailyStepStatus.Done, "已是最新"), new DailyStepResult("費半", DailyStepStatus.Done, "寫入 5 筆"))), writer, CancellationToken.None);

        Assert.Equal(CommandLineMode.Success, code);
        var text = writer.ToString();
        Assert.Contains("[完成] 全市場日線：已是最新", text);
        Assert.Contains("更新完成", text);
        Assert.Equal(1, text.Split("全市場日線：下載中").Length - 1);   // 相同的進度訊息不重複印
    }

    [Fact]
    public async Task 一鍵更新_有步驟失敗結束碼1_被中斷結束碼2()
    {
        var failed = await CommandLineMode.UpdateAsync(new FakeUpdate(Result(false,
            new DailyStepResult("全市場日線", DailyStepStatus.Failed, "中斷：403"), new DailyStepResult("三大法人", DailyStepStatus.Skipped, "略過"))), new StringWriter(), CancellationToken.None);
        Assert.Equal(CommandLineMode.Failed, failed);

        var cancelled = await CommandLineMode.UpdateAsync(new FakeUpdate(Result(true, new DailyStepResult("全市場日線", DailyStepStatus.Cancelled, "已停止"))), new StringWriter(), CancellationToken.None);
        Assert.Equal(CommandLineMode.Cancelled, cancelled);
    }

    private sealed class FakeBackfill(MarketDailySyncResult result) : IMarketDailySyncService
    {
        public Task<MarketDailySyncResult> BackfillAsync(IProgress<MarketDailySyncProgress>? progress, CancellationToken ct)
        {
            progress?.Report(new MarketDailySyncProgress(20, 100, "2026-11-03", "x", 20, 25000));
            progress?.Report(new MarketDailySyncProgress(21, 100, "2026-11-02", "x", 21, 26000));   // 不是 20 的倍數：不印
            return Task.FromResult(result);
        }
        public Task<MarketDailySyncResult> SyncAsync(DateTime from, DateTime to, IProgress<MarketDailySyncProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
        public Task<MarketDailySyncResult> SyncRecentAsync(IProgress<MarketDailySyncProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(false, null, 0)]
    [InlineData(true, null, 2)]
    [InlineData(false, "HTTP 403", 1)]
    public async Task 回補_結束碼依結果_進度每20個平日印一行(bool cancelled, string? error, int expected)
    {
        var writer = new StringWriter();
        var code = await CommandLineMode.BackfillAsync(new FakeBackfill(new MarketDailySyncResult { Cancelled = cancelled, Error = error, DaysTotal = 100 }), writer, CancellationToken.None);

        Assert.Equal(expected, code);
        Assert.Contains("20/100 個平日", writer.ToString());
        Assert.DoesNotContain("21/100", writer.ToString());
    }
}

public sealed class DailyUpdateOtcStepTests : IDisposable
{
    private readonly TempSqliteDb _db = new();
    public void Dispose() => _db.Dispose();

    private sealed class FakeOtc : IFinMindPriceSyncService
    {
        public FinMindPriceSyncResult Result { get; set; } = new() { StocksDone = 2, RowsWritten = 30, Requests = 2 };
        public int Calls { get; private set; }
        public Task<FinMindPriceSyncResult> SyncAsync(IReadOnlyList<string> stockIds, IProgress<FinMindPriceSyncProgress>? progress, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<FinMindPriceSyncResult> SyncStalledAsync(IProgress<FinMindPriceSyncProgress>? progress, CancellationToken cancellationToken) { Calls++; return Task.FromResult(Result); }
    }

    private sealed class OkMarket : IMarketDailySyncService
    {
        public Task<MarketDailySyncResult> SyncRecentAsync(IProgress<MarketDailySyncProgress>? progress, CancellationToken ct) => Task.FromResult(new MarketDailySyncResult { Requests = 0 });
        public Task<MarketDailySyncResult> SyncAsync(DateTime from, DateTime to, IProgress<MarketDailySyncProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
        public Task<MarketDailySyncResult> BackfillAsync(IProgress<MarketDailySyncProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class OkInst : IInstitutionalSyncService
    {
        public Task<InstitutionalSyncResult> SyncAsync(DateTime from, DateTime to, IProgress<InstitutionalSyncProgress>? progress, CancellationToken ct) => Task.FromResult(new InstitutionalSyncResult());
    }

    private sealed class OkIndex : IMarketIndexSyncService
    {
        public Task<MarketIndexSyncResult> SyncTwiiAsync(CancellationToken ct) => Task.FromResult(new MarketIndexSyncResult());
        public Task<MarketIndexSyncResult> SyncSoxAsync(CancellationToken ct) => Task.FromResult(new MarketIndexSyncResult());
        public Task<MarketIndexSyncResult> SyncOtcAsync(CancellationToken ct) => Task.FromResult(new MarketIndexSyncResult());
        public Task<MarketIndexSyncResult> SyncUsdTwdAsync(CancellationToken ct) => Task.FromResult(new MarketIndexSyncResult());
    }

    private async Task<DailyUpdateResult> RunAsync(FakeOtc otc)
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        var service = new DailyUpdateService(new OkMarket(), new OkInst(), new InstitutionalRepository(_db.Configuration), new OkIndex(), () => new DateTime(2026, 12, 2, 18, 0, 0), otc);
        return await service.RunAsync(null, CancellationToken.None);
    }

    [Fact]
    public async Task 第五步上櫃日線()
    {
        var otc = new FakeOtc();
        var result = await RunAsync(otc);

        Assert.Equal("上櫃日線", result.Steps[^1].Name);
        Assert.Equal(DailyStepStatus.Done, result.Steps[^1].Status);
        Assert.Contains("寫入 30 筆", result.Steps[^1].Summary);
        Assert.Equal(1, otc.Calls);
    }

    [Fact]
    public async Task 上櫃日線失敗不影響前面步驟_只標記失敗()
    {
        var result = await RunAsync(new FakeOtc { Result = new() { Error = "ip banned", Blocked = true } });

        Assert.Equal(DailyStepStatus.Failed, result.Steps[^1].Status);
        Assert.All(result.Steps.Take(4), s => Assert.Equal(DailyStepStatus.Done, s.Status));
    }
}

public sealed class StalledStocksTests : IDisposable
{
    private readonly TempSqliteDb _db = new();
    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task 找出最近停止更新的股票()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        var repo = new StockPriceRepository(_db.Configuration);
        StockDailyPriceEntity P(string id, string date) => new() { StockId = id, TradeDate = date, Volume = 1, ClosePrice = 1 };
        await repo.UpsertPricesAsync(new[]
        {
            P("2330", "2026-12-02"),               // 最新：不算
            P("6423", "2026-01-21"), P("6423", "2026-11-20"),   // 落後 12 天：算
            P("9999", "2026-11-25"),               // 落後 7 天：算，且排在 6423 前面 (較近停)
            P("1111", "2025-01-01"),               // 太久以前：不算
        });

        Assert.Equal(new[] { "9999", "6423" }, await repo.GetStalledStockIdsAsync(60, 30, 1));
        Assert.Equal(new[] { "9999" }, await repo.GetStalledStockIdsAsync(60, 1, 1));
    }

    [Fact]
    public async Task 只有最新一天沒成交的不算停止更新()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        var repo = new StockPriceRepository(_db.Configuration);
        StockDailyPriceEntity P(string id, string date) => new() { StockId = id, TradeDate = date, Volume = 1, ClosePrice = 1 };
        await repo.UpsertPricesAsync(new[]
        {
            P("2330", "2026-12-18"), P("2330", "2026-12-21"),
            P("2891B", "2026-12-18"),                            // 只缺 12-21 一個交易日：不算 (特別股常整天沒成交)
            P("6423", "2026-12-17"),                             // 缺 12-18 與 12-21 兩個交易日：算
        });

        Assert.Equal(new[] { "6423" }, await repo.GetStalledStockIdsAsync(60, 30));
    }
}
