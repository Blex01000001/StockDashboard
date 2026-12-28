using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Implements;
using StockDashboard.Services;

namespace StockDashboard.Tests;

/// <summary>FinMind 個股資料集 (月營收、財報、本益比、融資融券、股權分散表) 的解析、寫入與同步。</summary>
public class FinMindDatasetTests : IDisposable
{
    private readonly TempSqliteDb _db = new();
    public void Dispose() => _db.Dispose();

    private static string Wrap(string rows) => $"{{\"msg\":\"success\",\"status\":200,\"data\":[{rows}]}}";
    private static FinMindDatasetClient Client(FakeHttpHandler handler) => new(new HttpClient(handler));
    private static readonly DateTime Now = new(2026, 12, 12, 10, 0, 0);

    private async Task InitAsync() => await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);

    // ── 月營收 ──

    private const string RevenueJson = @"
        {""date"":""2026-02-01"",""stock_id"":""2330"",""country"":""Taiwan"",""revenue"":293_000,""revenue_month"":1,""revenue_year"":2026},
        {""date"":""2026-03-01"",""stock_id"":""2330"",""country"":""Taiwan"",""revenue"":260000,""revenue_month"":2,""revenue_year"":2026},
        {""date"":""2026-03-01"",""stock_id"":""2330"",""country"":""Taiwan"",""revenue"":1,""revenue_month"":13,""revenue_year"":2026}";

    [Fact]
    public async Task 月營收_以營收年月為鍵_略過不合法的月份()
    {
        var handler = FakeHttpHandler.Always(Wrap(RevenueJson.Replace("293_000", "293000")));
        var rows = await Client(handler).GetMonthRevenueAsync("2330", new DateTime(2026, 1, 1), new DateTime(2026, 3, 31));

        Assert.Equal(new[] { (2026, 1), (2026, 2) }, rows.Select(r => (r.RevenueYear, r.RevenueMonth)));
        Assert.Equal(293000, rows[0].Revenue);
        Assert.Equal("2026-02-01", rows[0].ReportDate);
        var url = handler.Requests.Single().ToString();
        Assert.Contains("dataset=TaiwanStockMonthRevenue", url);
        Assert.Contains("data_id=2330", url);
    }

    [Fact]
    public async Task 月營收_同年月覆蓋_不重複()
    {
        await InitAsync();
        var repo = new StockMonthRevenueRepository(_db.Configuration);
        await repo.UpsertAsync(new[] { new StockMonthRevenueEntity { StockId = "2330", RevenueYear = 2026, RevenueMonth = 1, Revenue = 100, ReportDate = "2026-02-01" } });
        await repo.UpsertAsync(new[]
        {
            new StockMonthRevenueEntity { StockId = "2330", RevenueYear = 2026, RevenueMonth = 1, Revenue = 120, ReportDate = "2026-02-01" },
            new StockMonthRevenueEntity { StockId = "2330", RevenueYear = 2026, RevenueMonth = 2, Revenue = 90, ReportDate = "2026-03-01" },
        });

        var rows = (await repo.GetByStockIdAsync("2330")).ToList();
        Assert.Equal(new long[] { 120, 90 }, rows.Select(r => r.Revenue));
    }

    private (MonthRevenueSyncService Service, FakeHttpHandler Handler, StockMonthRevenueRepository Repo) RevenueService(FakeHttpHandler? handler = null)
    {
        handler ??= FakeHttpHandler.Always(Wrap(RevenueJson.Replace("293_000", "293000")));
        var repo = new StockMonthRevenueRepository(_db.Configuration);
        return (new MonthRevenueSyncService(Client(handler), repo, new FinMindSyncLogRepository(_db.Configuration), 0, () => Now), handler, repo);
    }

    [Fact]
    public async Task 月營收同步_第一次從2005年_之後從上次往前90天_已最新的略過()
    {
        await InitAsync();
        var (service, handler, repo) = RevenueService();

        var first = await service.SyncAsync(new[] { "2330" }, false, null, default);
        Assert.Equal(1, first.StocksDone);
        Assert.Equal(2, first.RowsWritten);
        Assert.Contains("start_date=2005-01-01", handler.Requests[0].ToString());
        Assert.Contains("end_date=2026-12-12", handler.Requests[0].ToString());
        Assert.Equal(2, (await repo.GetByStockIdAsync("2330")).Count());

        Assert.Empty(await service.GetPendingAsync(new[] { "2330" }));          // 剛同步過
        Assert.Equal(new[] { "2317" }, await service.GetPendingAsync(new[] { "2330", "2317" }));

        // 一個月後再同步：從上次 (2026-12-12) 往前 90 天
        var later = new MonthRevenueSyncService(Client(handler), repo, new FinMindSyncLogRepository(_db.Configuration), 0, () => Now.AddDays(30));
        Assert.Equal(new[] { "2330" }, await later.GetPendingAsync(new[] { "2330" }));
        await later.SyncAsync(new[] { "2330" }, false, null, default);
        Assert.Contains("start_date=2026-09-13", handler.Requests[1].ToString());
    }

    [Fact]
    public async Task 同步_封鎖與會員等級不足_各自標記並停止()
    {
        await InitAsync();
        var blocked = RevenueService(FakeHttpHandler.Always("{\"msg\":\"Requests reach the upper limit\",\"status\":402}"));
        var r1 = await blocked.Service.SyncAsync(new[] { "2330", "2317" }, false, null, default);
        Assert.True(r1.Blocked);
        Assert.Equal(0, r1.StocksDone);
        Assert.Single(blocked.Handler.Requests);

        var level = RevenueService(FakeHttpHandler.Always("{\"msg\":\"Your level is register. Please update your user level.\",\"status\":400}", status: HttpStatusCode.BadRequest));
        var r2 = await level.Service.SyncAsync(new[] { "2330", "2317" }, false, null, default);
        Assert.True(r2.LevelDenied);
        Assert.False(r2.Blocked);
        Assert.Contains("月營收", r2.Error);
        Assert.Single(level.Handler.Requests);
    }

    // ── 資產負債表、現金流量表 ──

    private const string BalanceJson = @"
        {""date"":""2026-09-30"",""stock_id"":""2330"",""type"":""TotalAssets"",""value"":6500000000000.0,""origin_name"":""資產總額""},
        {""date"":""2026-09-30"",""stock_id"":""2330"",""type"":""Liabilities"",""value"":2100000000000,""origin_name"":""負債總額""},
        {""date"":""2026-06-30"",""stock_id"":""2330"",""type"":""TotalAssets"",""value"":6200000000000,""origin_name"":""資產總額""},
        {""date"":""2026-06-30"",""stock_id"":""2330"",""type"":""Bad"",""value"":null,""origin_name"":""無值""}";

    [Fact]
    public async Task 財報_長格式解析_依日期科目排序_略過沒有值的列()
    {
        var handler = FakeHttpHandler.Always(Wrap(BalanceJson));
        var balance = await Client(handler).GetBalanceSheetAsync("2330", new DateTime(2026, 1, 1), new DateTime(2026, 12, 1));
        Assert.Equal(new[] { ("2026-06-30", "TotalAssets"), ("2026-09-30", "Liabilities"), ("2026-09-30", "TotalAssets") }, balance.Select(r => (r.Date, r.Type)));
        Assert.Equal("資產總額", balance[0].OriginName);
        Assert.Equal(6500000000000.0, balance[2].Value);
        Assert.Contains("dataset=TaiwanStockBalanceSheet", handler.Requests.Single().ToString());

        var cashHandler = FakeHttpHandler.Always(Wrap(BalanceJson));
        await Client(cashHandler).GetCashFlowAsync("2330", new DateTime(2026, 1, 1), new DateTime(2026, 12, 1));
        Assert.Contains("dataset=TaiwanStockCashFlowsStatement", cashHandler.Requests.Single().ToString());
    }

    [Fact]
    public async Task 財報_兩張表分開存_同科目覆蓋()
    {
        await InitAsync();
        var repo = new StockFinancialRepository(_db.Configuration);
        var item = new StockFinancialItemEntity { StockId = "2330", Date = "2026-09-30", Type = "TotalAssets", Value = 1, OriginName = "資產總額" };
        await repo.UpsertBalanceSheetAsync(new[] { item });
        item.Value = 2;
        await repo.UpsertBalanceSheetAsync(new[] { item });
        await repo.UpsertCashFlowAsync(new[] { new StockFinancialItemEntity { StockId = "2330", Date = "2026-09-30", Type = "NetCashFlow", Value = 5 } });

        var balance = (await repo.GetBalanceSheetAsync("2330")).ToList();
        Assert.Equal(2, Assert.Single(balance).Value);
        var cash = (await repo.GetCashFlowAsync("2330")).ToList();
        Assert.Equal("NetCashFlow", Assert.Single(cash).Type);
    }

    [Fact]
    public async Task 財報同步_寫入並記錄_當季已同步視為最新_下一季公布後才重抓()
    {
        await InitAsync();
        var repo = new StockFinancialRepository(_db.Configuration);
        var log = new FinMindSyncLogRepository(_db.Configuration);
        var handler = FakeHttpHandler.Always(Wrap(BalanceJson));
        var balance = new BalanceSheetSyncService(Client(handler), repo, log, 0, () => Now);
        var cash = new CashFlowSyncService(Client(handler), repo, log, 0, () => Now);

        var result = await balance.SyncAsync(new[] { "2330" }, false, null, default);
        Assert.Equal(1, result.StocksDone);
        Assert.Equal(3, result.RowsWritten);
        Assert.Empty(await balance.GetPendingAsync(new[] { "2330" }));
        Assert.Equal(new[] { "2330" }, await cash.GetPendingAsync(new[] { "2330" }));   // 兩個資料集各自記錄

        await cash.SyncAsync(new[] { "2330" }, false, null, default);
        Assert.Equal(3, (await repo.GetCashFlowAsync("2330")).Count());

        // 每季只更新一次：2026-11-15 之後同步過，到 2027-04-01 (年報公布期限後) 前都視為最新
        var stillFresh = new BalanceSheetSyncService(Client(handler), repo, log, 0, () => Now.AddDays(31));
        Assert.Empty(await stillFresh.GetPendingAsync(new[] { "2330" }));
        var later = new BalanceSheetSyncService(Client(handler), repo, log, 0, () => new DateTime(2027, 4, 2));
        Assert.Equal(new[] { "2330" }, await later.GetPendingAsync(new[] { "2330" }));
        await later.SyncAsync(new[] { "2330" }, false, null, default);
        Assert.Contains("start_date=2026-05-26", handler.Requests.Last().ToString());   // 上次 12-12 往前 200 天
    }

    // ── 本益比、殖利率、股價淨值比 ──

    private const string PerJson = @"
        {""date"":""2026-12-10"",""stock_id"":""2330"",""dividend_yield"":1.52,""PER"":24.3,""PBR"":6.8},
        {""date"":""2026-12-09"",""stock_id"":""2330"",""dividend_yield"":""1.50"",""PER"":0,""PBR"":6.7},
        {""stock_id"":""2330"",""PER"":1}";

    [Fact]
    public async Task 本益比_解析欄位_虧損的0原樣保留_缺日期略過()
    {
        var handler = FakeHttpHandler.Always(Wrap(PerJson));
        var rows = await Client(handler).GetValuationAsync("2330", new DateTime(2026, 12, 1), new DateTime(2026, 12, 12));

        Assert.Equal(new[] { "2026-12-09", "2026-12-10" }, rows.Select(r => r.TradeDate));
        Assert.Equal(0, rows[0].Per);
        Assert.Equal(1.50, rows[0].DividendYield);   // 字串數字也能讀
        Assert.Equal(24.3, rows[1].Per);
        Assert.Equal(6.8, rows[1].Pbr);
        Assert.Contains("dataset=TaiwanStockPER", handler.Requests.Single().ToString());
    }

    [Fact]
    public async Task 本益比同步_寫入_7天內最新_往前重抓7天()
    {
        await InitAsync();
        var repo = new StockValuationRepository(_db.Configuration);
        var log = new FinMindSyncLogRepository(_db.Configuration);
        var handler = FakeHttpHandler.Always(Wrap(PerJson));
        var service = new ValuationSyncService(Client(handler), repo, log, 0, () => Now);

        var result = await service.SyncAsync(new[] { "2330" }, false, null, default);
        Assert.Equal(2, result.RowsWritten);
        Assert.Contains("start_date=2005-01-01", handler.Requests[0].ToString());
        Assert.Empty(await service.GetPendingAsync(new[] { "2330" }));

        var later = new ValuationSyncService(Client(handler), repo, log, 0, () => Now.AddDays(8));
        Assert.Equal(new[] { "2330" }, await later.GetPendingAsync(new[] { "2330" }));
        await later.SyncAsync(new[] { "2330" }, false, null, default);
        Assert.Contains("start_date=2026-12-05", handler.Requests[1].ToString());
        Assert.Equal(2, (await repo.GetByStockIdAsync("2330")).Count());   // 同日覆蓋，不重複
    }

    [Fact]
    public async Task 本益比回補略過ETF_其他資料集不受影響()
    {
        await InitAsync();
        var log = new FinMindSyncLogRepository(_db.Configuration);
        var per = new ValuationSyncService(Client(FakeHttpHandler.Always(Wrap(PerJson))), new StockValuationRepository(_db.Configuration), log, 0, () => Now);

        Assert.Equal(new[] { "2330", "6188" }, await per.GetPendingAsync(new[] { "2330", "00878", "6188", "00902" }));
    }

    // ── 融資融券 ──

    private const string MarginJson = @"
        {""date"":""2026-12-10"",""stock_id"":""2330"",""MarginPurchaseBuy"":1200,""MarginPurchaseCashRepayment"":30,""MarginPurchaseLimit"":6000000,""MarginPurchaseSell"":1500,""MarginPurchaseTodayBalance"":170000,""MarginPurchaseYesterdayBalance"":170330,""Note"":"""",""OffsetLoanAndShort"":12,""ShortSaleBuy"":10,""ShortSaleCashRepayment"":0,""ShortSaleLimit"":6000000,""ShortSaleSell"":25,""ShortSaleTodayBalance"":3100,""ShortSaleYesterdayBalance"":3085},
        {""date"":""2026-12-09"",""stock_id"":""2330"",""MarginPurchaseBuy"":1,""MarginPurchaseTodayBalance"":""100""}";

    [Fact]
    public async Task 融資融券_欄位對應_缺的欄位是null()
    {
        var handler = FakeHttpHandler.Always(Wrap(MarginJson));
        var rows = await Client(handler).GetMarginAsync("2330", new DateTime(2026, 12, 1), new DateTime(2026, 12, 12));

        Assert.Equal(new[] { "2026-12-09", "2026-12-10" }, rows.Select(r => r.TradeDate));
        Assert.Equal(100, rows[0].MarginBalance);        // 字串數字也能讀
        Assert.Null(rows[0].ShortBalance);
        var d = rows[1];
        Assert.Equal((1200, 1500, 30), (d.MarginBuy!.Value, d.MarginSell!.Value, d.MarginCashRepay!.Value));
        Assert.Equal((170330, 170000, 6000000), (d.MarginPrevBalance!.Value, d.MarginBalance!.Value, d.MarginLimit!.Value));
        Assert.Equal((25, 10, 0), (d.ShortSell!.Value, d.ShortBuy!.Value, d.ShortCashRepay!.Value));
        Assert.Equal((3085, 3100, 12), (d.ShortPrevBalance!.Value, d.ShortBalance!.Value, d.OffsetLoanAndShort!.Value));
        Assert.Contains("dataset=TaiwanStockMarginPurchaseShortSale", handler.Requests.Single().ToString());
    }

    [Fact]
    public async Task 融資融券同步_寫入_同日覆蓋_7天內最新()
    {
        await InitAsync();
        var repo = new StockMarginRepository(_db.Configuration);
        var log = new FinMindSyncLogRepository(_db.Configuration);
        var handler = FakeHttpHandler.Always(Wrap(MarginJson));
        var service = new MarginSyncService(Client(handler), repo, log, 0, () => Now);

        await service.SyncAsync(new[] { "2330" }, false, null, default);
        await service.SyncAsync(new[] { "2330" }, true, null, default);   // 完整重新下載：同日覆蓋
        var rows = (await repo.GetByStockIdAsync("2330")).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal(170000, rows[1].MarginBalance);
        Assert.Empty(await service.GetPendingAsync(new[] { "2330" }));
    }

    // ── 股權分散表 ──

    private const string HoldingJson = @"
        {""date"":""2026-12-05"",""stock_id"":""2330"",""HoldingSharesLevel"":""1-999"",""people"":650000,""percent"":0.45,""unit"":120000000},
        {""date"":""2026-12-05"",""stock_id"":""2330"",""HoldingSharesLevel"":""more than 1,000,001"",""people"":1500,""percent"":92.1,""unit"":23900000000},
        {""date"":""2026-11-28"",""stock_id"":""2330"",""HoldingSharesLevel"":""1-999"",""people"":""640000"",""percent"":0.44,""unit"":119000000},
        {""date"":""2026-11-28"",""stock_id"":""2330"",""people"":1}";

    [Fact]
    public async Task 股權分散表_依日期分級排序_缺分級略過()
    {
        var handler = FakeHttpHandler.Always(Wrap(HoldingJson));
        var rows = await Client(handler).GetHoldingLevelsAsync("2330", new DateTime(2026, 11, 1), new DateTime(2026, 12, 12));

        Assert.Equal(new[] { ("2026-11-28", "1-999"), ("2026-12-05", "1-999"), ("2026-12-05", "more than 1,000,001") }, rows.Select(r => (r.Date, r.Level)));
        Assert.Equal(640000, rows[0].People);   // 字串數字也能讀
        Assert.Equal(92.1, rows[2].Percent);
        Assert.Equal(23900000000, rows[2].Units);
        Assert.Contains("dataset=TaiwanStockHoldingSharesPer", handler.Requests.Single().ToString());
    }

    [Fact]
    public async Task 股權分散表同步_寫入_同分級覆蓋_往前重抓14天()
    {
        await InitAsync();
        var repo = new StockHoldingLevelRepository(_db.Configuration);
        var log = new FinMindSyncLogRepository(_db.Configuration);
        var handler = FakeHttpHandler.Always(Wrap(HoldingJson));
        var service = new HoldingLevelSyncService(Client(handler), repo, log, 0, () => Now);

        var result = await service.SyncAsync(new[] { "2330" }, false, null, default);
        Assert.Equal(3, result.RowsWritten);
        Assert.Contains($"start_date={Now.Date.AddYears(-5):yyyy-MM-dd}", handler.Requests[0].ToString());   // 只抓近 5 年

        var later = new HoldingLevelSyncService(Client(handler), repo, log, 0, () => Now.AddDays(8));
        await later.SyncAsync(new[] { "2330" }, false, null, default);
        Assert.Contains("start_date=2026-11-28", handler.Requests[1].ToString());
        Assert.Equal(3, (await repo.GetByStockIdAsync("2330")).Count());
    }
}
