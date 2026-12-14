using Microsoft.Extensions.Logging.Abstractions;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Implements;
using StockDashboard.Services;
using Xunit;

namespace StockDashboard.Tests;

public sealed class DailyUpdateFinMindTests : IDisposable
{
    private readonly TempSqliteDb _db = new();
    public void Dispose() => _db.Dispose();

    [Theory]
    [InlineData("2026-12-05", "2026-11-11")]   // 11 日前：上個月的 11 日
    [InlineData("2026-12-11", "2026-12-11")]
    [InlineData("2026-12-31", "2026-12-11")]
    [InlineData("2027-01-03", "2026-12-11")]   // 跨年
    public void 月資料_每月11日起才算新的一輪(string today, string expected) =>
        Assert.Equal(DateTime.Parse(expected), ReleaseCalendar.MonthlySince(DateTime.Parse(today)));

    [Theory]
    [InlineData("2027-01-10", "2026-11-15")]
    [InlineData("2027-03-31", "2026-11-15")]
    [InlineData("2027-04-01", "2027-04-01")]
    [InlineData("2027-05-15", "2027-04-01")]
    [InlineData("2027-05-16", "2027-05-16")]
    [InlineData("2027-08-14", "2027-05-16")]
    [InlineData("2027-08-15", "2027-08-15")]
    [InlineData("2027-11-14", "2027-08-15")]
    [InlineData("2027-12-31", "2027-11-15")]
    public void 季資料_財報公布期限後才算新的一輪(string today, string expected) =>
        Assert.Equal(DateTime.Parse(expected), ReleaseCalendar.QuarterlySince(DateTime.Parse(today)));

    private sealed class OkMarket : IMarketDailySyncService
    {
        public Task<MarketDailySyncResult> SyncRecentAsync(IProgress<MarketDailySyncProgress>? progress, CancellationToken ct) => Task.FromResult(new MarketDailySyncResult());
        public Task<MarketDailySyncResult> SyncAsync(DateTime from, DateTime to, IProgress<MarketDailySyncProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
        public Task<MarketDailySyncResult> BackfillAsync(IProgress<MarketDailySyncProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class OkInst : IInstitutionalSyncService
    {
        public Task<InstitutionalSyncResult> SyncAsync(DateTime from, DateTime to, IProgress<InstitutionalSyncProgress>? progress, CancellationToken ct) => Task.FromResult(new InstitutionalSyncResult());
    }

    private sealed class Index(string? soxError = null) : IMarketIndexSyncService
    {
        public Task<MarketIndexSyncResult> SyncTwiiAsync(CancellationToken ct) => Task.FromResult(new MarketIndexSyncResult());
        public Task<MarketIndexSyncResult> SyncSoxAsync(CancellationToken ct) => Task.FromResult(new MarketIndexSyncResult { Error = soxError });
        public Task<MarketIndexSyncResult> SyncOtcAsync(CancellationToken ct) => Task.FromResult(new MarketIndexSyncResult());
        public Task<MarketIndexSyncResult> SyncUsdTwdAsync(CancellationToken ct) => Task.FromResult(new MarketIndexSyncResult());
    }

    private sealed class FakeOil : IYahooOilSyncService
    {
        public int Calls;
        public Task<OilPriceSyncResult> SyncAsync(CancellationToken ct) { Calls++; return Task.FromResult(new OilPriceSyncResult { RowsWritten = 5, FirstDate = "2026-12-01", LastDate = "2026-12-05" }); }
    }

    private sealed class FakeFinMind(FinMindDailyUpdateResult result) : IFinMindDailyUpdateService
    {
        public int Calls;
        public Task<FinMindDailyUpdateResult> RunAsync(IProgress<string>? progress, CancellationToken ct) { Calls++; return Task.FromResult(result); }
    }

    private async Task<DailyUpdateResult> RunAsync(IMarketIndexSyncService index, FakeOil oil, FakeFinMind finMind)
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        var service = new DailyUpdateService(new OkMarket(), new OkInst(), new InstitutionalRepository(_db.Configuration), index,
            () => new DateTime(2026, 12, 12, 18, 0, 0), null, oil, finMind);
        return await service.RunAsync(null, CancellationToken.None);
    }

    [Fact]
    public async Task 一鍵更新_含原油與FinMind財報籌碼()
    {
        var oil = new FakeOil();
        var finMind = new FakeFinMind(new(10, 3, false, false, null, new() { "月營收 3 檔" }));
        var result = await RunAsync(new Index(), oil, finMind);

        Assert.Equal(new[] { "全市場日線", "三大法人", "加權指數", "費半", "櫃買指數", "美元兌台幣", "Brent 原油", "FinMind 財報與籌碼" }, result.Steps.Select(s => s.Name));
        Assert.All(result.Steps, s => Assert.Equal(DailyStepStatus.Done, s.Status));
        Assert.Contains("月營收 3 檔", result.Steps[^1].Summary);
        Assert.Equal((1, 1), (oil.Calls, finMind.Calls));
    }

    [Fact]
    public async Task Yahoo前一步出錯_原油略過_FinMind不受影響()
    {
        var oil = new FakeOil();
        var finMind = new FakeFinMind(new(0, 0, false, false, null, new()));
        var result = await RunAsync(new Index("blocked"), oil, finMind);

        Assert.Equal(DailyStepStatus.Failed, result.Steps.Single(s => s.Name == "費半").Status);
        Assert.Equal(DailyStepStatus.Skipped, result.Steps.Single(s => s.Name == "Brent 原油").Status);
        Assert.Equal(0, oil.Calls);
        Assert.Equal(DailyStepStatus.Done, result.Steps[^1].Status);
        Assert.Contains("都已是最新", result.Steps[^1].Summary);
    }

    [Fact]
    public async Task FinMind額度用完_標記失敗並說明下次接著做()
    {
        var finMind = new FakeFinMind(new(300, 120, false, true, "limit", new() { "月營收 120 檔" }));
        var result = await RunAsync(new Index(), new FakeOil(), finMind);

        Assert.Equal(DailyStepStatus.Failed, result.Steps[^1].Status);
        Assert.Contains("下次接著做", result.Steps[^1].Summary);
    }
}
