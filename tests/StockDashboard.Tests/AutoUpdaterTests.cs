using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Implements;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services;

namespace StockDashboard.Tests;

/// <summary>開站自動更新「一天最多成功一次」：成功就記日期，失敗／被中斷不記。</summary>
public class AutoUpdaterTests : IDisposable
{
    private readonly TempSqliteDb _db = new();
    public void Dispose() => _db.Dispose();

    private sealed class FakeRunner : IDailyUpdateRunner
    {
        public int StartCount;
        public bool CanStart = true;
        public DailyUpdateResult? Next = new();
        public bool IsRunning { get; private set; }
        public DailyUpdateProgress? Progress => null;
        public DailyUpdateResult? LastResult { get; private set; }
        public event Action? Changed { add { } remove { } }
        public bool Start() { if (!CanStart) return false; StartCount++; LastResult = Next; return true; }
        public void Stop() { }
    }

    private sealed class FixedTime : TimeProvider
    {
        public DateTimeOffset Now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private async Task<(MarketDailyAutoUpdater Updater, FakeRunner Runner, FixedTime Time)> CreateAsync()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        _db.Execute("INSERT INTO DailyMarketSyncLog (TradeDate, HasData, CheckedAt) VALUES ('2026-12-10', 1, '2026-12-10 16:00:00')");
        var config = _db.Configuration;
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddScoped<IPriceCoverageRepository, StockPriceRepository>();
        services.AddScoped<IAutoUpdateLogRepository, AutoUpdateLogRepository>();
        var provider = services.BuildServiceProvider();
        var runner = new FakeRunner();
        // 2026-12-14 20:00 UTC = 台北 2026-12-15 04:00 (跨日，驗證用台北日期)
        var time = new FixedTime { Now = new DateTimeOffset(2026, 12, 14, 20, 0, 0, TimeSpan.Zero) };
        var updater = new MarketDailyAutoUpdater(provider.GetRequiredService<IServiceScopeFactory>(), runner, config,
            NullLogger<MarketDailyAutoUpdater>.Instance, time);
        return (updater, runner, time);
    }

    [Fact]
    public async Task 同一天第二次開站_略過()
    {
        var (updater, runner, _) = await CreateAsync();
        Assert.True(await updater.RunOnceAsync(CancellationToken.None));
        Assert.False(await updater.RunOnceAsync(CancellationToken.None));
        Assert.Equal(1, runner.StartCount);
        var log = new AutoUpdateLogRepository(_db.Configuration);
        Assert.Equal("2026-12-15", await log.GetLastSuccessDateAsync(MarketDailyAutoUpdater.LogName));   // 台北日期
    }

    [Fact]
    public async Task 隔天開站_再更新一次()
    {
        var (updater, runner, time) = await CreateAsync();
        await updater.RunOnceAsync(CancellationToken.None);
        time.Now = time.Now.AddDays(1);
        Assert.True(await updater.RunOnceAsync(CancellationToken.None));
        Assert.Equal(2, runner.StartCount);
    }

    [Fact]
    public async Task 上次失敗或部分失敗_下次開站再試()
    {
        var (updater, runner, _) = await CreateAsync();
        var failed = new DailyUpdateResult();
        failed.Steps.Add(new DailyStepResult("日線", DailyStepStatus.Done, "ok"));
        failed.Steps.Add(new DailyStepResult("三大法人", DailyStepStatus.Failed, "被封鎖"));
        runner.Next = failed;
        Assert.False(await updater.RunOnceAsync(CancellationToken.None));

        runner.Next = new DailyUpdateResult { Cancelled = true };
        Assert.False(await updater.RunOnceAsync(CancellationToken.None));

        runner.Next = new DailyUpdateResult();
        Assert.True(await updater.RunOnceAsync(CancellationToken.None));
        Assert.Equal(3, runner.StartCount);
    }

    [Fact]
    public async Task 已有其他同步在跑_不記成功()
    {
        var (updater, runner, _) = await CreateAsync();
        runner.CanStart = false;
        Assert.False(await updater.RunOnceAsync(CancellationToken.None));
        runner.CanStart = true;
        Assert.True(await updater.RunOnceAsync(CancellationToken.None));
    }
}
