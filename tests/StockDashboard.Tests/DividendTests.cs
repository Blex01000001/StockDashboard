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

public class FinMindEpsApiTests
{
    [Fact]
    public async Task 解析FinMind綜合損益表_只取EPS_季底月份對應季別()
    {
        var handler = FakeHttpHandler.Always(Fixtures.Read("finmind_financial_statements_2330.json"));
        var client = new FinMindEpsApiClient(new HttpClient(handler), null, () => new DateTime(2026, 11, 7));

        var rows = await client.GetEpsAsync("2330");

        Assert.Equal(new[] { (2023, 1), (2023, 2), (2023, 3), (2023, 4), (2024, 1) }, rows.Select(r => (r.Year, r.Quarter)));
        Assert.Equal(new[] { 7.98, 7.01, 8.14, 9.21, 8.7 }, rows.Select(r => r.Eps));   // Revenue 等其他科目不會混進來
        Assert.All(rows, r => Assert.Equal("2330", r.StockId));

        var url = handler.Requests.Single().ToString();
        Assert.Contains("dataset=TaiwanStockFinancialStatements", url);
        Assert.Contains("data_id=2330", url);
        Assert.Contains("end_date=2026-11-07", url);
    }

    [Fact]
    public void 解析_非季底月份_缺值_同一季以最後一筆為準()
    {
        var json = """
            {"msg":"success","status":200,"data":[
              {"date":"2023-05-15","type":"EPS","value":1.0},
              {"date":"2023-06-30","type":"EPS"},
              {"date":"2023-06-30","type":"EPS","value":"x"},
              {"date":"2023-06-30","type":"EPS","value":2.0},
              {"date":"2023-06-30","type":"EPS","value":3.5},
              {"date":"bad","type":"EPS","value":4.0}
            ]}
            """;
        var row = Assert.Single(FinMindEpsApiClient.Parse("1101", FinMindApiClient.ParseResponse(json, 200)));
        Assert.Equal((2023, 2, 3.5), (row.Year, row.Quarter, row.Eps));
    }

    [Fact]
    public async Task 封鎖時丟FinMindBlockedException()
    {
        var handler = FakeHttpHandler.Always(Fixtures.Read("finmind_ip_banned.json"), status: System.Net.HttpStatusCode.Forbidden);
        await Assert.ThrowsAsync<FinMindBlockedException>(() => new FinMindEpsApiClient(new HttpClient(handler)).GetEpsAsync("2330"));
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
    public void 歷史表_由新到舊_季配年度可展開Q4到Q1_合計與殖利率()
    {
        var dividends = new[]
        {
            D("111年第3季", 2.75, "2023-03-16"), D("111年第4季", 2.75, "2023-06-15"),
            D("112年第1季", 3, "2023-09-14"), D("112年第2季", 3, "2023-12-14"),
        };
        var events = new[] { Ex("2023-03-16", 500), Ex("2023-06-15", 550), Ex("2023-09-14", 600), Ex("2023-12-14", 580) };

        var table = DividendReport.BuildTable(dividends, events);

        Assert.Equal(new[] { 2023, 2022 }, table.Select(r => r.Year));
        var y2022 = table[1];
        Assert.True(y2022.Quarterly);
        Assert.Equal(new[] { "Q4", "Q3" }, y2022.Quarters.Select(q => q.Label));   // 由 Q4 到 Q1，沒有的季別略過
        var q3 = y2022.Quarters[1];
        Assert.Equal(("2023-03-16", 500.0, 2.75), (q3.ExDate, q3.PreClose, q3.Cash));
        Assert.Equal(2.75 / 500, q3.Yield!.Value, 10);
        Assert.Equal(5.5, y2022.Total.Cash);
        Assert.Equal(2.75 / 500 + 2.75 / 550, y2022.Total.Yield!.Value, 10);   // 各次殖利率加總
        Assert.Null(y2022.Total.ExDate);
        Assert.Equal(6.0, table[0].Total.Cash);
        Assert.Null(y2022.Total.Eps);          // 沒給 EPS
        Assert.Null(y2022.Total.PayoutPct);
    }

    [Fact]
    public void 歷史表_年配沒有季別行_股票股利另列_缺前收盤時殖利率為null()
    {
        var dividends = new[] { D("110年", 2, "2022-07-20", 0.5, "2022-08-01"), D("111年第1季", 1, "2022-12-01") };
        var table = DividendReport.BuildTable(dividends, new[] { Ex("2022-07-20", 40) });

        var year2021 = table.Single(r => r.Year == 2021);
        Assert.False(year2021.Quarterly);
        Assert.Empty(year2021.Quarters);
        Assert.Equal((2.0, 0.5), (year2021.Total.Cash, year2021.Total.Stock));
        Assert.Equal(2.0 / 40, year2021.Total.Yield!.Value, 10);

        var year2022 = table.Single(r => r.Year == 2022);
        var q1 = Assert.Single(year2022.Quarters);
        Assert.Equal(("Q1", 1.0, "2022-12-01"), (q1.Label, q1.Cash, q1.ExDate));
        Assert.Null(q1.Yield);   // 沒有 2022-12-01 的除息事件
        Assert.Null(q1.PreClose);
        Assert.Null(year2022.Total.Yield);
    }

    [Fact]
    public void 歷史表_只有股票股利時殖利率為null_無法解析的期間略過()
    {
        var table = DividendReport.BuildTable(new[] { D("111年第2季", 0, "", 1, "2022-08-01"), D("亂碼", 5, "2022-01-01") }, Array.Empty<StockCorporateActionEntity>());
        var row = Assert.Single(table);
        var q2 = Assert.Single(row.Quarters);
        Assert.Equal((0.0, 1.0), (q2.Cash, q2.Stock));
        Assert.Null(q2.Yield);
    }

    [Fact]
    public void 歷史表_現金配發率_單季對單季EPS_全年要四季都有EPS()
    {
        var dividends = new[] { D("112年第1季", 3, "2023-09-14"), D("112年第2季", 3, "2023-12-14"), D("112年第3季", 3, "2024-03-14"), D("112年第4季", 3, "2024-06-13") };
        var eps = new Dictionary<(int, int), double> { [(2023, 1)] = 9, [(2023, 2)] = 10, [(2023, 3)] = 12, [(2023, 4)] = 14 };

        var row = Assert.Single(DividendReport.BuildTable(dividends, Array.Empty<StockCorporateActionEntity>(), eps));

        Assert.Equal(45.0, row.Total.Eps);
        Assert.Equal(12.0 / 45 * 100, row.Total.PayoutPct!.Value, 10);
        Assert.Equal(3.0 / 9 * 100, row.Quarters.Single(q => q.Label == "Q1").PayoutPct!.Value, 10);

        eps.Remove((2023, 4));   // 缺一季：全年 EPS 不算 (避免低估)，單季仍可算
        var partial = Assert.Single(DividendReport.BuildTable(dividends, Array.Empty<StockCorporateActionEntity>(), eps));
        Assert.Null(partial.Total.Eps);
        Assert.Null(partial.Total.PayoutPct);
        Assert.Null(partial.Quarters.Single(q => q.Label == "Q4").Eps);
        Assert.NotNull(partial.Quarters.Single(q => q.Label == "Q3").PayoutPct);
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

public class DividendPriceRangeTests
{
    private static StockDividendEntity D(string period, double cash) => new() { StockId = "2330", Period = period, CashDividend = cash };

    [Fact]
    public void 估價區間_五年平均現金股利乘32_20_16()
    {
        // 民國 109~113 年各年全年 10 元 (年配)
        var dividends = Enumerable.Range(109, 5).Select(y => D($"{y}年", 10)).ToList();

        var range = DividendReport.BuildPriceRange(dividends)!;

        Assert.Equal((5, 2020, 2024, 10.0), (range.Years, range.FirstYear, range.LastYear, range.AvgCash));
        Assert.Equal((320.0, 200.0, 160.0), (range.High, range.Fair, range.Low));
    }

    [Fact]
    public void 估價區間_季配各季加總成全年再平均_只取最近五年()
    {
        var dividends = new List<StockDividendEntity> { D("100年", 99) };   // 第 6 年之前：不計入
        foreach (int y in new[] { 109, 110, 111, 112, 113 })
            for (int q = 1; q <= 4; q++) dividends.Add(D($"{y}年第{q}季", y == 113 ? 5 : 2));   // 前四年每年 8，最後一年 20

        var range = DividendReport.BuildPriceRange(dividends)!;

        Assert.Equal((8.0 * 4 + 20) / 5, range.AvgCash, 10);
        Assert.Equal(2020, range.FirstYear);
    }

    [Fact]
    public void 估價區間_最新一年季配沒配滿四季不計入_年配的最新一年照算()
    {
        var quarterly = new List<StockDividendEntity> { D("112年", 8) };
        quarterly.Add(D("113年第1季", 2)); quarterly.Add(D("113年第2季", 2));   // 只配兩季：還沒配完
        var r1 = DividendReport.BuildPriceRange(quarterly)!;
        Assert.Equal((1, 2023, 8.0), (r1.Years, r1.LastYear, r1.AvgCash));

        var annual = new[] { D("112年", 8), D("113年", 10) };
        var r2 = DividendReport.BuildPriceRange(annual)!;
        Assert.Equal((2, 2024, 9.0), (r2.Years, r2.LastYear, r2.AvgCash));
    }

    [Fact]
    public void 估價區間_平均年數可選十年_只取最近十年()
    {
        // 民國 100~113 年共 14 年，每年現金股利 = 年份 − 99 (1~14)：最近十年 (104~113 年) 是 5~14，平均 9.5；最近五年是 10~14，平均 12
        var dividends = Enumerable.Range(100, 14).Select(y => D($"{y}年", y - 99)).ToList();

        var ten = DividendReport.BuildPriceRange(dividends, 10)!;
        Assert.Equal((10, 2015, 2024, 9.5), (ten.Years, ten.FirstYear, ten.LastYear, ten.AvgCash));
        Assert.Equal((304.0, 190.0, 152.0), (ten.High, ten.Fair, ten.Low));

        var five = DividendReport.BuildPriceRange(dividends, 5)!;
        Assert.Equal((5, 2020, 12.0), (five.Years, five.FirstYear, five.AvgCash));   // 10~14 平均 12
    }

    [Fact]
    public void 估價區間_不足五年用現有年數_沒有股利或無法解析回傳null()
    {
        Assert.Equal(3, DividendReport.BuildPriceRange(new[] { D("111年", 1), D("112年", 2), D("113年", 3) })!.Years);
        Assert.Null(DividendReport.BuildPriceRange(Array.Empty<StockDividendEntity>()));
        Assert.Null(DividendReport.BuildPriceRange(new[] { D("亂碼", 5) }));
    }
}

public class PeValuationTests
{
    private static StockEpsEntity E(int year, int quarter, double eps) => new() { StockId = "2330", Year = year, Quarter = quarter, Eps = eps };

    [Fact]
    public void 本益比法_近四季EPS合計乘20_15_10()
    {
        // 最新一季 2024 Q2，往前四季 = 2023 Q3、2023 Q4、2024 Q1、2024 Q2；更早的 2023 Q2 不計入
        var range = PeValuation.Build(new[] { E(2023, 2, 100), E(2023, 3, 8), E(2023, 4, 9), E(2024, 1, 10), E(2024, 2, 13) })!;

        Assert.Equal(40.0, range.TtmEps);
        Assert.Equal((2023, 3, 2024, 2), (range.FromYear, range.FromQuarter, range.ToYear, range.ToQuarter));
        Assert.Equal((800.0, 600.0, 400.0), (range.High, range.Fair, range.Low));
    }

    [Fact]
    public void 本益比法_跨年四季_缺季或合計非正數回傳null()
    {
        var crossYear = PeValuation.Build(new[] { E(2023, 4, 1), E(2024, 1, 2), E(2024, 2, 3), E(2024, 3, 4) })!;
        Assert.Equal((2023, 4, 2024, 3), (crossYear.FromYear, crossYear.FromQuarter, crossYear.ToYear, crossYear.ToQuarter));
        Assert.Equal(10.0, crossYear.TtmEps);

        Assert.Null(PeValuation.Build(new[] { E(2024, 1, 2), E(2024, 3, 4), E(2024, 4, 5), E(2025, 1, 6) }));   // 缺 2024 Q2，四季不連續
        Assert.Null(PeValuation.Build(new[] { E(2024, 1, -5), E(2024, 2, 1), E(2024, 3, 1), E(2024, 4, 1) }));   // 合計 -2：虧損不適用
        Assert.Null(PeValuation.Build(new[] { E(2024, 1, 5), E(2024, 2, 5), E(2024, 3, 5) }));                   // 只有三季
        Assert.Null(PeValuation.Build(Array.Empty<StockEpsEntity>()));
    }
}

public class EpsReportTests
{
    private static StockEpsEntity E(int year, int quarter, double eps) => new() { StockId = "2330", Year = year, Quarter = quarter, Eps = eps };

    [Fact]
    public void 盈餘表_由新到舊_累計EPS與年增率()
    {
        var rows = EpsReport.Build(new[] { E(2023, 1, 8), E(2023, 2, 10), E(2024, 1, 10), E(2024, 2, 9) });

        Assert.Equal(new[] { (2024, 2), (2024, 1), (2023, 2), (2023, 1) }, rows.Select(r => (r.Year, r.Quarter)));
        var q2 = rows[0];
        Assert.Equal(19.0, q2.Cumulative);                 // 2024 Q1 + Q2
        Assert.Equal(-10.0, q2.YoyPct!.Value, 10);          // (9 - 10) / 10
        Assert.Equal(25.0, rows[1].YoyPct!.Value, 10);      // (10 - 8) / 8
        Assert.Null(rows[3].YoyPct);                        // 沒有 2022 Q1
        Assert.Equal(18.0, rows[2].Cumulative);
    }

    [Fact]
    public void 盈餘表_前面缺季不算累計_去年同季為0或負值的年增率()
    {
        var rows = EpsReport.Build(new[] { E(2023, 1, -2), E(2023, 2, 0), E(2024, 1, 3), E(2024, 2, 1), E(2024, 3, 5) });

        Assert.Equal(new[] { (2024, 3), (2024, 2), (2024, 1), (2023, 2), (2023, 1) }, rows.Select(r => (r.Year, r.Quarter)));
        Assert.Equal(9.0, rows[0].Cumulative);              // 2024 Q1~Q3 都有
        Assert.Equal(250.0, rows[2].YoyPct!.Value, 10);     // (3 - (-2)) / |-2| × 100 = +250%：虧轉盈是正成長
        Assert.Null(rows[1].YoyPct);                        // 去年同季 0：不能除
        Assert.Null(rows[0].YoyPct);                        // 沒有 2023 Q3
        Assert.Null(EpsReport.Build(new[] { E(2023, 2, 1), E(2023, 3, 1) }).Last().Cumulative);   // Q1 缺：Q2 累計不算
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

    private sealed class FakeEpsApi : IStockEpsApiClient
    {
        public Task<List<StockEpsEntity>> GetEpsAsync(string stockId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new List<StockEpsEntity>
            {
                new() { StockId = "ignored", Year = 2023, Quarter = 1, Eps = 7.98 },
                new() { StockId = "ignored", Year = 2023, Quarter = 9, Eps = 1 },   // 季別不合理：不寫入
            });
    }

    [Fact]
    public async Task 同步_三個來源_每檔三個請求_EPS只寫入合理季別()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        var epsRepo = new StockEpsRepository(_db.Configuration);

        var result = await new StockCorporateActionSyncService(new FakeActionApi(), new StockCorporateActionRepository(_db.Configuration), 0,
                new FakeDividendApi(), new StockDividendRepository(_db.Configuration), new FakeEpsApi(), epsRepo)
            .SyncAsync(new[] { "2330" }, null, CancellationToken.None);

        Assert.Null(result.Error);
        Assert.Equal((1, 3, 1), (result.StocksDone, result.Requests, result.EpsRowsWritten));
        var row = Assert.Single(await epsRepo.GetByStockIdAsync("2330"));
        Assert.Equal(("2330", 2023, 1, 7.98), (row.StockId, row.Year, row.Quarter, row.Eps));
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

public class EpsYearTableTests
{
    private static StockEpsEntity E(int year, int quarter, double eps) => new() { StockId = "2330", Year = year, Quarter = quarter, Eps = eps };

    [Fact]
    public void 盈餘年度表_一年一組_全年EPS與全年年增率()
    {
        var eps = new[] { E(2023, 1, 8), E(2023, 2, 10), E(2023, 3, 12), E(2023, 4, 10), E(2024, 1, 10), E(2024, 2, 12) };

        var years = EpsReport.BuildYears(eps);

        Assert.Equal(new[] { 2024, 2023 }, years.Select(y => y.Year));
        var y2023 = years[1];
        Assert.Equal(40.0, y2023.YearEps);
        Assert.Null(y2023.YearYoyPct);                                      // 沒有 2022
        Assert.Equal(new double?[] { 8, 10, 12, 10 }, y2023.Quarters.Select(q => q?.Eps));
        Assert.Equal(30.0, y2023.Quarters[2]!.Cumulative);                  // 累計 EPS 放在各季格子裡
        var y2024 = years[0];
        Assert.Null(y2024.YearEps);                                         // 只有兩季：全年不算
        Assert.Null(y2024.Quarters[2]);
        Assert.Equal(25.0, y2024.Quarters[0]!.YoyPct!.Value, 10);           // (10 - 8) / 8
    }

    [Fact]
    public void 盈餘年度表_全年年增率要連續兩年四季都有()
    {
        var eps = Enumerable.Range(1, 4).Select(q => E(2022, q, 5)).Concat(Enumerable.Range(1, 4).Select(q => E(2023, q, 6))).ToList();

        var years = EpsReport.BuildYears(eps);

        Assert.Equal((24.0, 20.0), (years[0].YearEps!.Value, years[1].YearEps!.Value));
        Assert.Equal(20.0, years[0].YearYoyPct!.Value, 10);                 // (24 - 20) / 20
        eps.Remove(eps.First(e => e.Year == 2022 && e.Quarter == 3));       // 去年缺一季：全年年增率不算
        Assert.Null(EpsReport.BuildYears(eps)[0].YearYoyPct);
    }

    [Fact]
    public void 盈餘年度表_年度小標籤與標題摘要()
    {
        // 2025：Q1 虧損、全年為正 = 轉虧為盈；2026 只有三季 = 累計至 Q3；2024 完整年度
        var eps = new List<StockEpsEntity>();
        foreach (var (y, v) in new[] { (2024, new[] { 1.0, 1, 1, 1 }), (2025, new[] { -1.5, 0.3, 0.9, 2.1 }), (2026, new[] { 1.0, 1.7, 2.17 }) })
            for (int q = 0; q < v.Length; q++) eps.Add(E(y, q + 1, v[q]));

        var years = EpsReport.BuildYears(eps);

        Assert.Equal(new EpsYearBadge("累計至 Q3", "cyan"), EpsReport.Badge(years[0], isLatest: true));
        Assert.Equal(new EpsYearBadge("轉虧為盈", "up"), EpsReport.Badge(years[1], isLatest: false));
        Assert.Equal(new EpsYearBadge("完整年度", "muted"), EpsReport.Badge(years[2], isLatest: false));
        var s = EpsReport.Summary(years)!.Value;
        Assert.Equal(("2026 前三季累計", 4.87, 3), (s.Label, Math.Round(s.Cumulative, 2), s.Quarter));
        Assert.Equal(141.1, s.YoyPct!.Value, 1);                            // (2.17 - 0.9) / 0.9
    }
}
