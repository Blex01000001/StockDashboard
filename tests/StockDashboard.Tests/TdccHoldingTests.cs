using Microsoft.Extensions.Logging.Abstractions;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Implements;
using StockDashboard.Services;

namespace StockDashboard.Tests;

public class TdccHoldingTests : IDisposable
{
    private readonly TempSqliteDb _db = new();
    public void Dispose() => _db.Dispose();

    private const string Csv = "﻿資料日期,證券代號,持股分級,人數,股數,占集保庫存數比例%\r\n" +
        "20261211,2330,1,640000,100000,0.50\r\n" +
        "20261211,2330,15,1200,23900000000,92.10\r\n" +
        "20261211,2330,16,0,0,0.00\r\n" +
        "20261211,2330,17,700000,25900000000,100.00\r\n" +
        "20261211,0050,\"15\",\"1,234\",\"5,000\",12.5\r\n" +
        "壞日期,2330,1,1,1,1\r\n";

    private static TdccHoldingApiClient Client(FakeHttpHandler h) => new(new HttpClient(h));

    [Fact]
    public void 解析_分級對應FinMind原文_略過差異數調整與壞列()
    {
        var rows = TdccHoldingApiClient.ParseCsv(Csv, 200);
        Assert.Equal(new[] { ("0050", "more than 1,000,001"), ("2330", "1-999"), ("2330", "more than 1,000,001"), ("2330", "total") }, rows.Select(r => (r.StockId, r.Level)).OrderBy(x => x.StockId).ThenBy(x => x.Level == "1-999" ? 0 : x.Level.StartsWith("more") ? 1 : 2));
        var big = rows.Single(r => r.StockId == "2330" && r.Level.StartsWith("more"));
        Assert.Equal("2026-12-11", big.Date);
        Assert.Equal(23900000000, big.Units);
        Assert.Equal(92.1, big.Percent);
        Assert.Equal(1234, rows.Single(r => r.StockId == "0050").People);   // 千分位逗號與引號
        Assert.Equal(400001, StockDashboard.Services.LlmExport.LlmDataBuilder.LevelLower(TdccHoldingApiClient.LevelNames[12]));
    }

    [Fact]
    public void 解析_錯誤頁或HTTP錯誤丟例外()
    {
        Assert.Throws<InvalidOperationException>(() => TdccHoldingApiClient.ParseCsv("<html>error</html>", 200));
        Assert.Throws<InvalidOperationException>(() => TdccHoldingApiClient.ParseCsv(Csv, 503));
    }

    [Fact]
    public async Task 同步_第二次同一週不再寫入_新的一週才寫入()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        var repo = new StockHoldingLevelRepository(_db.Configuration);
        var week1 = FakeHttpHandler.Always(Csv, "text/csv");
        var first = await new TdccHoldingSyncService(Client(week1), repo).SyncAsync(default);
        Assert.Null(first.Error);
        Assert.False(first.AlreadyLatest);
        Assert.Equal(4, first.RowsWritten);
        Assert.Equal("2026-12-11", await repo.GetLatestDateAsync());

        var again = await new TdccHoldingSyncService(Client(week1), repo).SyncAsync(default);
        Assert.True(again.AlreadyLatest);
        Assert.Equal(0, again.RowsWritten);

        var week2 = FakeHttpHandler.Always(Csv.Replace("20261211", "20261218"), "text/csv");
        var next = await new TdccHoldingSyncService(Client(week2), repo).SyncAsync(default);
        Assert.False(next.AlreadyLatest);
        Assert.Equal(4, next.RowsWritten);
        Assert.Equal(2, (await repo.GetByStockIdAsync("2330")).Select(r => r.Date).Distinct().Count());
    }

    [Fact]
    public async Task 同步_連線失敗回報錯誤不丟例外()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        var handler = FakeHttpHandler.Always("", "text/csv", System.Net.HttpStatusCode.ServiceUnavailable);
        var r = await new TdccHoldingSyncService(Client(handler), new StockHoldingLevelRepository(_db.Configuration)).SyncAsync(default);
        Assert.NotNull(r.Error);
    }
}
