using Microsoft.Extensions.Logging.Abstractions;
using StockDashboard.Models;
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

    private static MarketIndexEntity Taiex(string date, double close) =>
        new() { Code = "TWII", TradeDate = date, Open = close, High = close, Low = close, Close = close };

    [Fact]
    public void 當天大盤漲跌幅_收盤對前一個指數交易日_小數1位()
    {
        // 週六事件對齊到 03-02：大盤 02-27 收 20000、03-02 收 18060 → -9.7%
        var taiex = new[] { Taiex("2026-02-26", 19000), Taiex("2026-02-27", 20000), Taiex("2026-03-02", 18060), Taiex("2026-03-03", 19000) };
        var markers = ChartEventAligner.Align(new[] { Event("2026-02-28"), Event("2026-03-03") }, Dates, taiex);

        Assert.Equal(new double?[] { -9.7, 5.2 }, markers.Select(m => m.TwiiChangePct));
    }

    [Fact]
    public void 大盤沒有該日資料_或是第一筆沒有前一日_或沒給大盤資料_漲跌幅為null()
    {
        var taiex = new[] { Taiex("2026-02-25", 100), Taiex("2026-02-27", 110) };   // 02-26 沒有資料
        var markers = ChartEventAligner.Align(new[] { Event("2026-02-25"), Event("2026-02-26"), Event("2026-02-27") }, Dates, taiex);
        Assert.Equal(new double?[] { null, null, 10.0 }, markers.Select(m => m.TwiiChangePct));   // 02-27 的前一個指數交易日是 02-25

        Assert.Null(Assert.Single(ChartEventAligner.Align(new[] { Event("2026-02-27") }, Dates)).TwiiChangePct);
    }

    private static MarketIndexEntity Sox(string date, double close) =>
        new() { Code = "SOX", TradeDate = date, Open = close, High = close, Low = close, Close = close };

    [Fact]
    public void 費半漲跌幅_事件日當天的美股_不是美股交易日取其後第一個_用事件原日期不是台股對齊日()
    {
        // 美股：02-26 收 100、02-27 收 90 (週五)、03-02 收 99 (週一)；事件 02-28 (週六) → 03-02：+10.0%，對前一個美股交易日 02-27
        var sox = new[] { Sox("2026-02-26", 100), Sox("2026-02-27", 90), Sox("2026-03-02", 99), Sox("2026-03-03", 99) };
        var markers = ChartEventAligner.Align(new[] { Event("2026-02-27"), Event("2026-02-28") }, Dates, sox: sox);

        Assert.Equal(new double?[] { -10.0, 10.0 }, markers.Select(m => m.SoxChangePct));
        Assert.Equal(new[] { "2026-02-27", "2026-03-02" }, markers.Select(m => m.SoxDate));
        Assert.All(markers, m => Assert.Null(m.TwiiChangePct));   // 沒給加權指數
    }

    [Fact]
    public void 費半漲跌幅_第一筆沒有前一日_或資料沒涵蓋到事件日_為null()
    {
        var sox = new[] { Sox("2026-03-02", 100), Sox("2026-03-03", 110) };
        // 02-26：最近的美股交易日是 03-02 (第一筆，沒有前一日) → null；03-03 → +10.0%；
        var markers = ChartEventAligner.Align(new[] { Event("2026-02-26"), Event("2026-03-03") }, Dates, sox: sox);
        Assert.Equal(new double?[] { null, 10.0 }, markers.Select(m => m.SoxChangePct));

        // 資料只到 02-10 之前很遠：事件 03-02 之後沒有美股資料，或離事件日超過 7 天，都不顯示
        var old = new[] { Sox("2026-01-02", 100), Sox("2026-01-05", 101), Sox("2026-03-20", 90) };
        var gap = Assert.Single(ChartEventAligner.Align(new[] { Event("2026-02-26") }, Dates, sox: old));
        Assert.Null(gap.SoxChangePct);
        Assert.Null(gap.SoxDate);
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
    public async Task 第一次建表時寫入全部預設事件_之後刪光也不會補回來()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        var repo = new ChartEventRepository(_db.Configuration);

        var events = (await repo.GetAllAsync()).ToList();
        Assert.Equal(new[] { "2020-03-12", "2021-05-12", "2022-02-24", "2025-04-07", "2025-04-10", "2026-02-28", "2026-11-12" }, events.Select(e => e.EventDate));
        Assert.All(events, e => Assert.Null(e.StockId));
        Assert.Single(events, e => e.EventDate == "2025-04-07");   // 對等關稅只有一筆 (v2 沒有重複加)

        foreach (var e in events) Assert.True(await repo.DeleteAsync(e.Id));
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);   // 重新啟動
        Assert.Empty(await repo.GetAllAsync());
    }

    [Fact]
    public async Task 舊資料庫只有最早三筆事件_升級後補上新事件_不重複_使用者刪掉的舊事件不會補回()
    {
        // 模擬升級前：已有 ChartEvent 表，內容是第一版的三筆，使用者已刪掉 2026-11-12；沒有 AppSeedLog
        _db.Execute(@"
            CREATE TABLE ChartEvent (Id INTEGER PRIMARY KEY AUTOINCREMENT, EventDate TEXT NOT NULL, Title TEXT NOT NULL, Note TEXT, StockId TEXT);
            INSERT INTO ChartEvent (EventDate, Title, Note) VALUES ('2025-04-07', '對等關稅 32%', 'x'), ('2026-02-28', '美國打擊伊朗', 'y');");

        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);   // 再啟動一次也不會重複
        var repo = new ChartEventRepository(_db.Configuration);

        var dates = (await repo.GetAllAsync()).Select(e => e.EventDate).ToList();
        Assert.Equal(new[] { "2020-03-12", "2021-05-12", "2022-02-24", "2025-04-07", "2025-04-10", "2026-02-28" }, dates);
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
    public async Task 修改事件_更新日期標題說明與股票代號_其他事件不受影響_不存在的Id回傳false()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        var repo = new ChartEventRepository(_db.Configuration);
        long id = await repo.AddAsync(new ChartEventEntity { EventDate = "2026-05-01", Title = "舊標題", Note = "舊說明", StockId = null });
        long otherId = await repo.AddAsync(new ChartEventEntity { EventDate = "2026-05-02", Title = "別的事件" });

        Assert.True(await repo.UpdateAsync(new ChartEventEntity { Id = id, EventDate = "2026-06-03", Title = "新標題", Note = null, StockId = "2330" }));

        var all = (await repo.GetAllAsync()).ToDictionary(e => e.Id);
        var edited = all[id];
        Assert.Equal(("2026-06-03", "新標題", null, "2330"), (edited.EventDate, edited.Title, edited.Note, edited.StockId));
        Assert.Equal(("2026-05-02", "別的事件"), (all[otherId].EventDate, all[otherId].Title));
        Assert.False(await repo.UpdateAsync(new ChartEventEntity { Id = 99999, EventDate = "2026-01-01", Title = "不存在" }));
    }

    [Fact]
    public void 加權指數頁預設勾選成交量附圖()
    {
        var state = new TaiexChartState();
        Assert.Contains("volume", state.Display.SubCharts);
    }

    [Fact]
    public async Task 資料表不存在時_GetForStocksOrEmpty回傳空清單_不丟例外()
    {
        // 沒有呼叫 DatabaseInitializer：ChartEvent 表不存在 → 查詢失敗，圖表本身不該受影響
        var repo = new ChartEventRepository(_db.Configuration);
        Assert.Empty(await repo.GetForStocksOrEmptyAsync(new[] { "2330" }));
    }
}

public sealed class IndexChartServiceTests : IDisposable
{
    private readonly TempSqliteDb _db = new();
    public void Dispose() => _db.Dispose();

    private StockChartService Service()
    {
        var c = _db.Configuration;
        return new StockChartService(new StockPriceRepository(c), new StockNameRepository(c), new InstitutionalRepository(c),
            new OilPriceRepository(c), new MarketIndexRepository(c), new StockCorporateActionRepository(c));
    }

    [Fact]
    public async Task 加權指數頁_有資料時組成主圖_沒有資料回傳null()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        var service = Service();
        Assert.Null(await service.LoadIndexAsync("TWII", "加權指數", 0, new StockDashboard.Models.Patterns.IndicatorSettings()));

        await new MarketIndexRepository(_db.Configuration).UpsertAsync(new[]
        {
            new MarketIndexEntity { Code = "TWII", TradeDate = "2026-11-02", Open = 100, High = 110, Low = 90, Close = 105, Volume = 7 },
            new MarketIndexEntity { Code = "TWII", TradeDate = "2026-11-03", Open = 105, High = 120, Low = 100, Close = 118, Volume = 8 },
            new MarketIndexEntity { Code = "SOX", TradeDate = "2026-11-02", Open = 1, High = 2, Low = 1, Close = 2 }   // 其他代號不混入
        });

        var data = await service.LoadIndexAsync("TWII", "加權指數", 0, new StockDashboard.Models.Patterns.IndicatorSettings());
        Assert.NotNull(data);
        Assert.Equal("加權指數", data!.Label);
        Assert.Equal(new[] { "2026-11-02", "2026-11-03" }, data.Candles.Select(c => c.Date));
        Assert.Equal(new[] { 105.0, 118.0 }, data.Candles.Select(c => c.Close));
        Assert.Equal(8L, data.Candles[1].Volume);
        Assert.Empty(data.Institutional);                    // 指數沒有三大法人
        Assert.Equal(2.0, data.Candles[1].SoxClose);         // 費半附圖照常對齊 (美股 11-02 → 台股 11-03)；指數自己的代號不混入

        // 月線：同月的日線合併成一根 (日期取該月最後交易日)，加權指數日線仍留在 Twii (事件當天漲跌幅用)
        var month = await service.LoadIndexAsync("TWII", "加權指數（月K）", 0, new StockDashboard.Models.Patterns.IndicatorSettings(), ChartPeriod.Month);
        var m = Assert.Single(month!.Candles);
        Assert.Equal(("2026-11-03", 100.0, 120.0, 90.0, 118.0, 15L), (m.Date, m.Open, m.High, m.Low, m.Close, m.Volume));
        Assert.Equal(2, month.Twii.Count);
    }
}

public class PeriodAggregatorTests
{
    private static StockDataPoint Day(string date, double o, double h, double l, double c, long v) =>
        new() { Date = date, Open = o, High = h, Low = l, Close = c, Volume = v };

    private static readonly List<StockDataPoint> Daily = new()
    {
        Day("2025-03-31", 10, 11, 9, 10, 100),
        Day("2025-04-01", 10, 12, 9, 11, 200),
        Day("2025-04-07", 11, 13, 5, 6, 300),     // 期間最低 5
        Day("2025-04-30", 6, 8, 6, 7, 400),
        Day("2026-01-02", 7, 9, 7, 8, 500)
    };

    [Fact]
    public void 日線_原樣回傳()
    {
        Assert.Equal(Daily.Select(d => d.Date), PeriodAggregator.Aggregate(Daily, ChartPeriod.Day).Select(d => d.Date));
    }

    [Fact]
    public void 月線_開首日_收末日_高取最大_低取最小_量加總_日期為期間最後交易日()
    {
        var months = PeriodAggregator.Aggregate(Daily, ChartPeriod.Month);

        Assert.Equal(new[] { "2025-03-31", "2025-04-30", "2026-01-02" }, months.Select(m => m.Date));
        var april = months[1];
        Assert.Equal((10.0, 13.0, 5.0, 7.0, 900L), (april.Open, april.High, april.Low, april.Close, april.Volume));
    }

    [Fact]
    public void 年線_跨月合併()
    {
        var years = PeriodAggregator.Aggregate(Daily, ChartPeriod.Year);

        Assert.Equal(new[] { "2025-04-30", "2026-01-02" }, years.Select(y => y.Date));
        Assert.Equal((10.0, 13.0, 5.0, 7.0, 1000L), (years[0].Open, years[0].High, years[0].Low, years[0].Close, years[0].Volume));
    }

    [Fact]
    public void 不修改原始日線()
    {
        PeriodAggregator.Aggregate(Daily, ChartPeriod.Month);
        Assert.Equal(5, Daily.Count);
        Assert.Equal(100L, Daily[0].Volume);
    }

    [Fact]
    public void 事件對應到該月_該年的K棒_漲跌幅不變_不在顯示範圍的月份不顯示()
    {
        var markers = new List<ChartEventMarker>
        {
            new() { Date = "2025-04-07", EventDate = "2025-04-07", Title = "關稅", TwiiChangePct = -9.7 },
            new() { Date = "2025-02-03", EventDate = "2025-02-03", Title = "太早", TwiiChangePct = 1.0 }   // 2025-02 不在月線範圍內
        };
        var monthDates = new[] { "2025-03-31", "2025-04-30", "2026-01-02" };

        var month = Assert.Single(ChartEventAligner.Remap(markers, monthDates, ChartPeriod.Month));
        Assert.Equal(("2025-04-30", "2025-04-07", -9.7), (month.Date, month.EventDate, month.TwiiChangePct));

        var year = ChartEventAligner.Remap(markers, new[] { "2025-04-30", "2026-01-02" }, ChartPeriod.Year);
        Assert.Equal(new[] { "2025-04-30", "2025-04-30" }, year.Select(m => m.Date));   // 兩個都在 2025 年
    }
}
