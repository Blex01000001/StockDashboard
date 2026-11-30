using Microsoft.Extensions.Logging.Abstractions;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Implements;
using StockDashboard.Services;

namespace StockDashboard.Tests;

public class ChartEventAlignerTests
{
    // 2026-02-27 (五) 之後是週末，下一個交易日是 03-02 (一)
    private static readonly string[] Dates = { "2026-02-25", "2026-02-26", "2026-02-27", "2026-03-02", "2026-03-03" };

    private static ChartEventEntity Event(string date, string title = "事件") => new() { EventDate = date, Title = title };

    [Fact]
    public void 交易日當天_標在當天()
    {
        var m = Assert.Single(ChartEventAligner.Align(new[] { Event("2026-02-26") }, Dates));
        Assert.Equal(("2026-02-26", "2026-02-26"), (m.Date, m.EventDate));
    }

    [Fact]
    public void 非交易日_對齊到下一個交易日_保留原日期()
    {
        var m = Assert.Single(ChartEventAligner.Align(new[] { Event("2026-02-28", "美國打擊伊朗") }, Dates));   // 週六
        Assert.Equal(("2026-03-02", "2026-02-28", "美國打擊伊朗"), (m.Date, m.EventDate, m.Title));
    }

    [Fact]
    public void 早於第一天或晚於最後一天_不顯示()
    {
        var markers = ChartEventAligner.Align(new[] { Event("2026-02-24"), Event("2026-03-04"), Event("2026-03-03") }, Dates);
        var m = Assert.Single(markers);
        Assert.Equal("2026-03-03", m.Date);
    }

    [Fact]
    public void 沒有交易日_回傳空清單()
    {
        Assert.Empty(ChartEventAligner.Align(new[] { Event("2026-03-02") }, Array.Empty<string>()));
    }

    [Fact]
    public void 同一天多個事件_全部保留_依日期排序()
    {
        var markers = ChartEventAligner.Align(new[] { Event("2026-03-03", "B"), Event("2026-02-28", "A"), Event("2026-03-02", "C") }, Dates);
        Assert.Equal(new[] { "A", "C", "B" }, markers.Select(m => m.Title));
        Assert.Equal(new[] { "2026-03-02", "2026-03-02", "2026-03-03" }, markers.Select(m => m.Date));
    }
}

public sealed class ChartEventRepositoryTests : IDisposable
{
    private readonly TempSqliteDb _db = new();

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task 第一次建表時寫入三筆預設事件_之後刪光也不會補回來()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        var repo = new ChartEventRepository(_db.Configuration);

        var events = (await repo.GetAllAsync()).ToList();
        Assert.Equal(new[] { "2025-04-07", "2026-02-28", "2026-11-12" }, events.Select(e => e.EventDate));
        Assert.All(events, e => Assert.Null(e.StockId));

        foreach (var e in events) Assert.True(await repo.DeleteAsync(e.Id));
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);   // 重新啟動
        Assert.Empty(await repo.GetAllAsync());
    }

    [Fact]
    public async Task 查詢指定股票_包含全部股票的事件與該股票專屬事件_不含其他股票()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        var repo = new ChartEventRepository(_db.Configuration);
        foreach (var e in (await repo.GetAllAsync()).ToList()) await repo.DeleteAsync(e.Id);

        await repo.AddAsync(new ChartEventEntity { EventDate = "2026-01-01", Title = "全部", StockId = null });
        await repo.AddAsync(new ChartEventEntity { EventDate = "2026-01-02", Title = "空字串視為全部", StockId = "" });
        await repo.AddAsync(new ChartEventEntity { EventDate = "2026-01-03", Title = "只有2330", StockId = "2330" });
        await repo.AddAsync(new ChartEventEntity { EventDate = "2026-01-04", Title = "只有0050", StockId = "0050" });

        var for2330 = await repo.GetForStocksAsync(new[] { "2330" });
        Assert.Equal(new[] { "全部", "空字串視為全部", "只有2330" }, for2330.Select(e => e.Title));

        var forBoth = await repo.GetForStocksAsync(new[] { "2330", "0050" });
        Assert.Equal(4, forBoth.Count());

        var forNone = await repo.GetForStocksAsync(Array.Empty<string>());   // 沒有股票時只剩全部股票的事件
        Assert.Equal(new[] { "全部", "空字串視為全部" }, forNone.Select(e => e.Title));
    }

    [Fact]
    public async Task 新增回傳Id_備註可為空_刪除不存在的Id回傳false()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        var repo = new ChartEventRepository(_db.Configuration);

        long id = await repo.AddAsync(new ChartEventEntity { EventDate = "2026-05-01", Title = "測試" });
        var added = (await repo.GetAllAsync()).Single(e => e.Id == id);
        Assert.Equal(("2026-05-01", "測試", null, null), (added.EventDate, added.Title, added.Note, added.StockId));

        Assert.True(await repo.DeleteAsync(id));
        Assert.False(await repo.DeleteAsync(id));
    }

    [Fact]
    public async Task 資料表不存在時_GetForStocksOrEmpty回傳空清單_不丟例外()
    {
        // 沒有呼叫 DatabaseInitializer：ChartEvent 表不存在 → 查詢失敗，圖表本身不該受影響
        var repo = new ChartEventRepository(_db.Configuration);
        Assert.Empty(await repo.GetForStocksOrEmptyAsync(new[] { "2330" }));
    }
}
