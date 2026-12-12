using System.Text.Json;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Implements;
using StockDashboard.Services;
using Xunit;

namespace StockDashboard.Tests;

public class RevenueMarginTests : IDisposable
{
    private readonly TempSqliteDb _db = new();
    public void Dispose() => _db.Dispose();

    private static StockMonthRevenueEntity Rev(int y, int m, long revenue) =>
        new() { StockId = "2330", RevenueYear = y, RevenueMonth = m, Revenue = revenue, ReportDate = $"{y}-{m:00}-01" };

    [Fact]
    public void 月營收_月增率年增率與累計()
    {
        var rows = RevenueReport.BuildMonthly(new[]
        {
            Rev(2023, 12, 100), Rev(2024, 1, 80), Rev(2024, 2, 100), Rev(2023, 1, 50), Rev(2023, 2, 50), Rev(2025, 2, 120),
        });
        Assert.Equal((2025, 2), (rows[0].Year, rows[0].Month));   // 由新到舊
        Assert.Null(rows[0].MomPct);                               // 缺 2025/01
        Assert.Equal(20.0, rows[0].YoyPct);                        // 120 vs 100
        Assert.Null(rows[0].YtdRevenue);                           // 2025/01 缺

        var feb24 = rows.Single(r => r.Year == 2024 && r.Month == 2);
        Assert.Equal(25.0, feb24.MomPct);                          // 100 vs 80
        Assert.Equal(100.0, feb24.YoyPct);                         // 100 vs 50
        Assert.Equal(180, feb24.YtdRevenue);
        Assert.Equal(80.0, feb24.YtdYoyPct);                       // 180 vs 100

        var jan24 = rows.Single(r => r.Year == 2024 && r.Month == 1);
        Assert.Equal(-20.0, jan24.MomPct);                         // 跨年：對 2023/12
    }

    [Fact]
    public void 三率_營收為零或科目缺漏時為null()
    {
        var rows = RevenueReport.BuildMargins(new[]
        {
            new StockIncomeEntity { StockId = "2330", Year = 2024, Quarter = 1, Revenue = 1000, GrossProfit = 530, OperatingIncome = 420, NetIncome = -100 },
            new StockIncomeEntity { StockId = "2330", Year = 2024, Quarter = 2, Revenue = 0, GrossProfit = 10 },
            new StockIncomeEntity { StockId = "2330", Year = 2024, Quarter = 3, Revenue = 500 },
            new StockIncomeEntity { StockId = "2330", Year = 2024, Quarter = 4 },   // 全空：略過
        });
        Assert.Equal(3, rows.Count);
        var q3 = rows[0]; var q2 = rows[1]; var q1 = rows[2];
        Assert.Equal((53.0, 42.0, -10.0), (q1.GrossMargin!.Value, q1.OperatingMargin!.Value, q1.NetMargin!.Value));
        Assert.Null(q2.GrossMargin);
        Assert.Null(q3.GrossMargin);
        Assert.Equal(500, q3.Revenue);
    }

    [Fact]
    public void 解析_綜合損益表取營收毛利營業利益稅後淨利()
    {
        string json = @"{""status"":200,""data"":[
            {""date"":""2024-03-31"",""stock_id"":""2330"",""type"":""Revenue"",""value"":1000},
            {""date"":""2024-03-31"",""stock_id"":""2330"",""type"":""GrossProfit"",""value"":530},
            {""date"":""2024-03-31"",""stock_id"":""2330"",""type"":""OperatingIncome"",""value"":420},
            {""date"":""2024-03-31"",""stock_id"":""2330"",""type"":""IncomeAfterTaxes"",""value"":380},
            {""date"":""2024-03-31"",""stock_id"":""2330"",""type"":""EPS"",""value"":9.5},
            {""date"":""2024-05-15"",""stock_id"":""2330"",""type"":""Revenue"",""value"":7}]}";
        var data = FinMindApiClient.ParseResponse(json, 200);
        var row = Assert.Single(FinMindEpsApiClient.ParseIncome("2330", data));   // 非季底月份略過
        Assert.Equal((2024, 1, 1000d, 530d, 420d, 380d), (row.Year, row.Quarter, row.Revenue, row.GrossProfit, row.OperatingIncome, row.NetIncome));
        Assert.Single(FinMindEpsApiClient.Parse("2330", data));   // EPS 解析不受影響
    }

    [Fact]
    public async Task 損益表_寫入覆蓋並可查詢()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        var repo = new StockIncomeRepository(_db.Configuration);
        await repo.UpsertAsync(new[] { new StockIncomeEntity { StockId = "2330", Year = 2024, Quarter = 1, Revenue = 1, GrossProfit = 2 } });
        await repo.UpsertAsync(new[] { new StockIncomeEntity { StockId = "2330", Year = 2024, Quarter = 1, Revenue = 10, NetIncome = 3 } });
        var row = Assert.Single(await repo.GetByStockIdAsync("2330"));
        Assert.Equal((10d, (double?)null, 3d), (row.Revenue!.Value, row.GrossProfit, row.NetIncome!.Value));
    }

    private sealed class FakeStatementApi : IStockEpsApiClient
    {
        public Task<List<StockEpsEntity>> GetEpsAsync(string stockId, CancellationToken cancellationToken = default) => throw new InvalidOperationException("應呼叫 GetStatementsAsync");
        public Task<(List<StockEpsEntity> Eps, List<StockIncomeEntity> Income)> GetStatementsAsync(string stockId, CancellationToken cancellationToken = default) =>
            Task.FromResult((new List<StockEpsEntity> { new() { Year = 2024, Quarter = 1, Eps = 5 } },
                new List<StockIncomeEntity> { new() { Year = 2024, Quarter = 1, Revenue = 100, GrossProfit = 50 }, new() { Year = 2024, Quarter = 7, Revenue = 1 } }));
    }

    private sealed class NoActionApi : IStockCorporateActionApiClient
    {
        public Task<List<StockCorporateActionEntity>> GetActionsAsync(string stockId, CancellationToken cancellationToken = default) => Task.FromResult(new List<StockCorporateActionEntity>());
    }

    [Fact]
    public async Task 同步_EPS與損益同一個請求()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        var incomeRepo = new StockIncomeRepository(_db.Configuration);
        var result = await new StockCorporateActionSyncService(new NoActionApi(), new StockCorporateActionRepository(_db.Configuration), 0,
                null, null, new FakeStatementApi(), new StockEpsRepository(_db.Configuration), incomeRepo)
            .SyncAsync(new[] { "2330" }, null, CancellationToken.None);

        Assert.Null(result.Error);
        Assert.Equal((2, 1, 1), (result.Requests, result.EpsRowsWritten, result.IncomeRowsWritten));   // 除權息 1 + 財報 1
        Assert.Single(await incomeRepo.GetByStockIdAsync("2330"));                                      // 季別 7 不寫入
    }

    [Fact]
    public void 圖表_月營收與三率由舊到新()
    {
        var revenue = RevenueReport.BuildMonthly(new[] { Rev(2024, 1, 200_000_000), Rev(2024, 2, 300_000_000) });
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(DetailChartOptions.Revenue(revenue)));
        Assert.Equal("2024/01", doc.RootElement.GetProperty("xAxis").GetProperty("data")[0].GetString());
        Assert.Equal(2.0, doc.RootElement.GetProperty("series")[0].GetProperty("data")[0].GetDouble());   // 億元
        Assert.Null(DetailChartOptions.Revenue(Array.Empty<RevenueRow>()));

        var margins = RevenueReport.BuildMargins(new[] { new StockIncomeEntity { StockId = "x", Year = 2024, Quarter = 1, Revenue = 100, GrossProfit = 40 } });
        using var doc2 = JsonDocument.Parse(JsonSerializer.Serialize(DetailChartOptions.Margins(margins)));
        Assert.Equal("2024 Q1", doc2.RootElement.GetProperty("xAxis").GetProperty("data")[0].GetString());
        Assert.Equal(40.0, doc2.RootElement.GetProperty("series")[0].GetProperty("data")[0].GetDouble());
        Assert.Null(DetailChartOptions.Margins(Array.Empty<MarginRow>()));
    }
}

public class FinancialReportTests
{
    private static StockFinancialItemEntity Item(string date, string type, double v, string origin = "") =>
        new() { StockId = "2330", Date = date, Type = type, Value = v, OriginName = origin };

    [Fact]
    public void 資產負債表_比率與權益推算()
    {
        var rows = FinancialReport.BuildBalance(new[]
        {
            Item("2024-03-31", "TotalAssets", 1000), Item("2024-03-31", "Liabilities", 400),
            Item("2024-03-31", "CurrentAssets", 600), Item("2024-03-31", "CurrentLiabilities", 300),
            Item("2024-06-30", "X", 1, "資產總額"), Item("2024-06-30", "Y", 5, "負債總額"), Item("2024-06-30", "Z", 3, "權益總額"),
            Item("2024-05-15", "TotalAssets", 9),   // 非季底：略過
        });
        Assert.Equal(2, rows.Count);
        Assert.Equal((2024, 2), (rows[0].Year, rows[0].Quarter));   // 由新到舊；中文原名比對
        Assert.Equal((1d, 5d, 3d), (rows[0].TotalAssets!.Value, rows[0].Liabilities!.Value, rows[0].Equity!.Value));
        Assert.Equal((600d, 40d, 200d), (rows[1].Equity!.Value, rows[1].DebtRatio!.Value, rows[1].CurrentRatio!.Value));
    }

    [Fact]
    public void 現金流量表_年初累計換算成單季()
    {
        var rows = FinancialReport.BuildCashFlow(new[]
        {
            Item("2024-03-31", "CashFlowsFromOperatingActivities", 100), Item("2024-03-31", "CashProvidedByInvestingActivities", -40),
            Item("2024-06-30", "CashFlowsFromOperatingActivities", 250), Item("2024-06-30", "CashProvidedByInvestingActivities", -50),
            Item("2024-12-31", "CashFlowsFromOperatingActivities", 900),   // Q3 累計缺：Q4 單季不算
        });
        Assert.Equal(2, rows.Count);   // Q4 單季算不出來 (缺 Q3 累計)：整列略過
        var q2 = rows[0]; var q1 = rows[1];
        Assert.Equal((150d, -10d, 140d), (q2.Operating!.Value, q2.Investing!.Value, q2.FreeCashFlow!.Value));
        Assert.Equal(60d, q1.FreeCashFlow);
    }

    [Fact]
    public void 圖表_資產負債表與現金流量表()
    {
        var bal = FinancialReport.BuildBalance(new[] { Item("2024-03-31", "TotalAssets", 5e8), Item("2024-03-31", "Liabilities", 2e8) });
        using var doc = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(DetailChartOptions.Balance(bal)));
        Assert.Equal(2.0, doc.RootElement.GetProperty("series")[0].GetProperty("data")[0].GetDouble());
        Assert.Equal(3.0, doc.RootElement.GetProperty("series")[1].GetProperty("data")[0].GetDouble());
        Assert.Null(DetailChartOptions.Balance(Array.Empty<BalanceRow>()));
        Assert.Null(DetailChartOptions.CashFlow(Array.Empty<CashFlowRow>()));
    }
}
