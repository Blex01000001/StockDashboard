using StockDashboard.Models.Entities;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Implements;
using StockDashboard.Services;

namespace StockDashboard.Tests;

public class FinMindDividendApiTests
{
    [Fact]
    public async Task 解析FinMind股利政策_欄位對應()
    {
        var handler = FakeHttpHandler.Always(Fixtures.Read("finmind_dividend_policy_2330.json"));
        var client = new FinMindDividendApiClient(new HttpClient(handler), null, () => new DateTime(2026, 11, 7));

        var rows = await client.GetDividendsAsync("2330");

        Assert.Equal(new[] { "111年第3季", "111年第4季", "112年第1季" }, rows.Select(r => r.Period));
        Assert.All(rows, r => Assert.Equal("2330", r.StockId));
        Assert.Equal(("2023-03-16", "", 0.0), (rows[0].CashExDate, rows[0].StockExDate, rows[0].StockDividend));
        Assert.Equal(2.74982072, rows[0].CashDividend, 8);
        Assert.Equal((3.0, "2023-09-14"), (rows[2].CashDividend, rows[2].CashExDate));

        var url = handler.Requests.Single().ToString();
        Assert.Contains("dataset=TaiwanStockDividend", url);
        Assert.Contains("data_id=2330", url);
        Assert.Contains("start_date=2003-01-01", url);
        Assert.Contains("end_date=2026-11-07", url);
    }

    [Fact]
    public void 解析_盈餘加公積_缺期間或全為0的略過_同期間以最後一筆為準()
    {
        var json = """
            {"msg":"success","status":200,"data":[
              {"year":"110年","CashEarningsDistribution":1.5,"CashStatutorySurplus":0.5,"StockEarningsDistribution":0.3,"StockStatutorySurplus":0.2,"CashExDividendTradingDate":"2022-07-20","StockExDividendTradingDate":"2022-08-01"},
              {"year":"111年","CashEarningsDistribution":0,"StockEarningsDistribution":0},
              {"CashEarningsDistribution":3},
              {"year":"112年","CashEarningsDistribution":"2.5"},
              {"year":"112年","CashEarningsDistribution":4}
            ]}
            """;
        var rows = FinMindDividendApiClient.Parse("1101", FinMindApiClient.ParseResponse(json, 200));

        Assert.Equal(new[] { "110年", "112年" }, rows.Select(r => r.Period));
        Assert.Equal((2.0, 0.5, "2022-07-20", "2022-08-01"), (rows[0].CashDividend, rows[0].StockDividend, rows[0].CashExDate, rows[0].StockExDate));
        Assert.Equal(4.0, rows[1].CashDividend);
    }

    [Fact]
    public async Task 封鎖時丟FinMindBlockedException()
    {
        var handler = FakeHttpHandler.Always(Fixtures.Read("finmind_ip_banned.json"), status: System.Net.HttpStatusCode.Forbidden);
        await Assert.ThrowsAsync<FinMindBlockedException>(() => new FinMindDividendApiClient(new HttpClient(handler)).GetDividendsAsync("2330"));
    }
}

public class DividendReportTests
{
    private static StockDividendEntity D(string period, double cash, string cashEx, double stock = 0, string stockEx = "") =>
        new() { StockId = "2330", Period = period, CashDividend = cash, CashExDate = cashEx, StockDividend = stock, StockExDate = stockEx };

    private static StockCorporateActionEntity Ex(string exDate, double pre) => new() { StockId = "2330", ExDate = exDate, PreClose = pre, RefPrice = pre - 1 };

    [Theory]
    [InlineData("111年第3季", 2022, 3)]
    [InlineData("112年第1季", 2023, 1)]
    [InlineData("111年", 2022, null)]
    [InlineData("111年下半年", 2022, null)]
    public void 解析期間_民國年轉西元_沒有季別為null(string period, int year, int? quarter) =>
        Assert.Equal((year, quarter), DividendReport.ParsePeriod(period));

    [Fact]
    public void 解析期間_無法辨識回傳null() => Assert.Null(DividendReport.ParsePeriod("abc"));

    [Fact]
    public void 歷史表_依所屬季別分Q1到Q4_合計與殖利率()
    {
        var dividends = new[]
        {
            D("111年第3季", 2.75, "2023-03-16"), D("111年第4季", 2.75, "2023-06-15"),
            D("112年第1季", 3, "2023-09-14"), D("112年第2季", 3, "2023-12-14"),
        };
        var events = new[] { Ex("2023-03-16", 500), Ex("2023-06-15", 550), Ex("2023-09-14", 600), Ex("2023-12-14", 580) };

        var table = DividendReport.BuildTable(dividends, events);

        Assert.Equal(new[] { 2022, 2023 }, table.Select(r => r.Year));
        var y2022 = table[0];
        Assert.Null(y2022.Quarters[0]); Assert.Null(y2022.Quarters[1]);
        Assert.Equal(2.75, y2022.Quarters[2]!.Cash);
        Assert.Equal(2.75 / 500, y2022.Quarters[2]!.Yield!.Value, 10);
        Assert.Equal(5.5, y2022.Total.Cash);
        Assert.Equal(2.75 / 500 + 2.75 / 550, y2022.Total.Yield!.Value, 10);   // 各次殖利率加總
        Assert.Equal(6.0, table[1].Total.Cash);
        Assert.Equal(3.0 / 600, table[1].Quarters[0]!.Yield!.Value, 10);
    }

    [Fact]
    public void 歷史表_年配只計入合計_股票股利另列_缺前收盤時殖利率為null()
    {
        var dividends = new[] { D("110年", 2, "2022-07-20", 0.5, "2022-08-01"), D("111年第1季", 1, "2022-12-01") };
        var table = DividendReport.BuildTable(dividends, new[] { Ex("2022-07-20", 40) });

        var year2021 = table.Single(r => r.Year == 2021);
        Assert.All(year2021.Quarters, q => Assert.Null(q));
        Assert.Equal((2.0, 0.5), (year2021.Total.Cash, year2021.Total.Stock));
        Assert.Equal(2.0 / 40, year2021.Total.Yield!.Value, 10);

        var year2022 = table.Single(r => r.Year == 2022);
        Assert.Equal(1.0, year2022.Quarters[0]!.Cash);
        Assert.Null(year2022.Quarters[0]!.Yield);   // 沒有 2022-12-01 的除息事件
        Assert.Null(year2022.Total.Yield);
    }

    [Fact]
    public void 歷史表_只有股票股利時殖利率為null_無法解析的期間略過()
    {
        var table = DividendReport.BuildTable(new[] { D("111年第2季", 0, "", 1, "2022-08-01"), D("亂碼", 5, "2022-01-01") }, Array.Empty<StockCorporateActionEntity>());
        var row = Assert.Single(table);
        Assert.Equal((0.0, 1.0), (row.Quarters[1]!.Cash, row.Quarters[1]!.Stock));
        Assert.Null(row.Quarters[1]!.Yield);
    }

    [Fact]
    public void 標記_日線對到同一天_圖上沒有的日期略過_同天息權合併()
    {
        var dates = new[] { "2026-06-09", "2026-06-10", "2026-06-11" };
        var markers = DividendReport.BuildMarkers(new[]
        {
            D("115年第1季", 2.5, "2026-06-10", 0.5, "2026-06-10"),
            D("114年第4季", 1, "2026-03-01"),            // 早於顯示範圍
            D("115年第2季", 9, "2026-06-12"),            // 晚於最後一根
        }, dates, ChartPeriod.Day);

        var m = Assert.Single(markers);
        Assert.Equal(("2026-06-10", 2.5, 0.5), (m.Date, m.Cash, m.Stock));
    }

    [Fact]
    public void 標記_月線年線對到該月該年那一根_同一根的相加()
    {
        var monthDates = new[] { "2026-05-29", "2026-06-30" };
        var month = DividendReport.BuildMarkers(new[] { D("a", 1, "2026-06-10"), D("b", 2, "2026-06-20") }, monthDates, ChartPeriod.Month);
        var m = Assert.Single(month);
        Assert.Equal(("2026-06-30", 3.0), (m.Date, m.Cash));

        var year = DividendReport.BuildMarkers(new[] { D("a", 1, "2025-06-10") }, new[] { "2025-12-31", "2026-06-30" }, ChartPeriod.Year);
        Assert.Equal("2025-12-31", Assert.Single(year).Date);
    }
}

public class StockDividendSyncTests : IDisposable
{
    private readonly TempSqliteDb _db = new();
    public void Dispose() => _db.Dispose();

    private sealed class FakeActionApi : IStockCorporateActionApiClient
    {
        public Task<List<StockCorporateActionEntity>> GetActionsAsync(string stockId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new List<StockCorporateActionEntity> { new() { StockId = stockId, ExDate = "2023-03-16", PreClose = 500, RefPrice = 497.25 } });
    }

    private sealed class FakeDividendApi(Exception? error = null) : IStockDividendApiClient
    {
        public List<string> Requested { get; } = new();
        public Task<List<StockDividendEntity>> GetDividendsAsync(string stockId, CancellationToken cancellationToken = default)
        {
            Requested.Add(stockId);
            if (error != null) throw error;
            return Task.FromResult(new List<StockDividendEntity>
            {
                new() { StockId = "ignored", Period = "111年第3季", CashDividend = 2.75, CashExDate = "2023-03-16" },
                new() { StockId = "ignored", Period = "", CashDividend = 1 },   // 沒有期間：不寫入
            });
        }
    }

    [Fact]
    public async Task 同步_每檔多一個股利請求_寫入有效列_代號以要求的為準()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        var repo = new StockCorporateActionRepository(_db.Configuration);
        var dividendRepo = new StockDividendRepository(_db.Configuration);
        var dividendApi = new FakeDividendApi();

        var result = await new StockCorporateActionSyncService(new FakeActionApi(), repo, 0, dividendApi, dividendRepo)
            .SyncAsync(new[] { "2330", "0050" }, null, CancellationToken.None);

        Assert.Null(result.Error);
        Assert.Equal((2, 2, 4, 2), (result.StocksDone, result.RowsWritten, result.Requests, result.DividendRowsWritten));
        var rows = (await dividendRepo.GetByStockIdAsync("2330")).ToList();
        var row = Assert.Single(rows);
        Assert.Equal(("2330", "111年第3季", 2.75, "2023-03-16", ""), (row.StockId, row.Period, row.CashDividend, row.CashExDate, row.StockExDate));
    }

    [Fact]
    public async Task 同步_股利封鎖時停止_該檔不算完成_除權息事件已寫入()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        var repo = new StockCorporateActionRepository(_db.Configuration);
        var dividendApi = new FakeDividendApi(new FinMindBlockedException("ip banned"));

        var result = await new StockCorporateActionSyncService(new FakeActionApi(), repo, 0, dividendApi, new StockDividendRepository(_db.Configuration))
            .SyncAsync(new[] { "2330", "0050" }, null, CancellationToken.None);

        Assert.True(result.Blocked);
        Assert.Equal(0, result.StocksDone);
        Assert.Equal(new[] { "2330" }, dividendApi.Requested);
        Assert.Single(await repo.GetByStockIdAsync("2330"));
    }

    [Fact]
    public async Task 股利表_重複寫入同期間覆蓋()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        var repo = new StockDividendRepository(_db.Configuration);
        await repo.UpsertAsync(new[] { new StockDividendEntity { StockId = "2330", Period = "111年第3季", CashDividend = 2 } });
        await repo.UpsertAsync(new[] { new StockDividendEntity { StockId = "2330", Period = "111年第3季", CashDividend = 2.75, CashExDate = "2023-03-16" } });

        var row = Assert.Single(await repo.GetByStockIdAsync("2330"));
        Assert.Equal((2.75, "2023-03-16"), (row.CashDividend, row.CashExDate));
    }
}
