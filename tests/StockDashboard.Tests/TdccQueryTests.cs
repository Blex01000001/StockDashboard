using Microsoft.Extensions.Logging.Abstractions;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Implements;
using StockDashboard.Services;

namespace StockDashboard.Tests;

public class TdccQueryTests : IDisposable
{
    private readonly TempSqliteDb _db = new();
    public void Dispose() => _db.Dispose();

    private const string Page = "<form><input type=\"hidden\" name=\"SYNC_TOKEN\" value=\"abc&amp;1\"/><input type=\"text\" name=\"stockNo\"/>" +
        "<select name=\"scaDate\"><option value=\"20261211\">20261211</option><option value=\"20261204\">20261204</option><option value=\"20261127\">20261127</option></select></form>";

    private const string Result = "<table><tr><th>序</th><th>級距</th></tr>" +
        "<tr><td>1</td><td>1-999</td><td>640,000</td><td>100,000</td><td>0.50</td></tr>" +
        "<tr><td>15</td><td>1,000,001以上</td><td>1,200</td><td>23,900,000,000</td><td>92.10</td></tr>" +
        "<tr><td>16</td><td>差異數調整</td><td>0</td><td>0</td><td>0.00</td></tr>" +
        "<tr><td>17</td><td>合　計</td><td>700,000</td><td>25,900,000,000</td><td>100.00</td></tr></table>";

    [Fact]
    public void 解析_日期與隱藏欄位與表格()
    {
        Assert.Equal(new[] { "2026-12-11", "2026-12-04", "2026-11-27" }, TdccQueryApiClient.ParseAvailableDates(Page));
        Assert.Equal("abc&1", TdccQueryApiClient.ParseHiddenInputs(Page)["SYNC_TOKEN"]);
        var rows = TdccQueryApiClient.ParseTable(Result, 200, "2330", "2026-12-11");
        Assert.Equal(new[] { "1-999", "more than 1,000,001", "total" }, rows.Select(r => r.Level));
        Assert.Equal(23900000000, rows[1].Units);
        Assert.Equal(92.1, rows[1].Percent);
        Assert.Equal(640000, rows[0].People);
    }

    [Fact]
    public void 解析_沒有表格或HTTP錯誤丟例外()
    {
        Assert.Throws<InvalidOperationException>(() => TdccQueryApiClient.ParseTable("<html>查無資料</html>", 200, "2330", "2026-12-11"));
        Assert.Throws<InvalidOperationException>(() => TdccQueryApiClient.ParseTable(Result, 503, "2330", "2026-12-11"));
    }

    private sealed class FakeQuery : ITdccQueryApiClient
    {
        public List<string> Asked { get; } = new();
        public string? FailOn { get; init; }
        public Task<List<string>> GetAvailableDatesAsync(string stockId, CancellationToken ct = default) => Task.FromResult(new List<string> { "2026-12-11", "2026-12-04", "2026-11-27" });
        public Task<List<StockDashboard.Models.Entities.StockHoldingLevelEntity>> GetWeekAsync(string stockId, string date, CancellationToken ct = default)
        {
            Asked.Add(date);
            if (date == FailOn) throw new InvalidOperationException("被擋");
            return Task.FromResult(TdccQueryApiClient.ParseTable(Result, 200, stockId, date));
        }
    }

    [Fact]
    public async Task 回補_略過已有的週並寫入其餘()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        var repo = new StockHoldingLevelRepository(_db.Configuration);
        await repo.UpsertAsync(TdccQueryApiClient.ParseTable(Result, 200, "2330", "2026-12-04"));
        var api = new FakeQuery();
        var r = await new TdccHoldingBackfillService(api, repo, 0).BackfillAsync("2330", null, default);
        Assert.Null(r.Error);
        Assert.Equal((3, 2, 1), (r.WeeksAvailable, r.WeeksWritten, r.WeeksSkipped));
        Assert.Equal(new[] { "2026-12-11", "2026-11-27" }, api.Asked);
        Assert.Equal(3, (await repo.GetByStockIdAsync("2330")).Select(x => x.Date).Distinct().Count());
    }

    [Fact]
    public async Task 回補_出錯立即停止且保留已存()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        var repo = new StockHoldingLevelRepository(_db.Configuration);
        var api = new FakeQuery { FailOn = "2026-12-04" };
        var r = await new TdccHoldingBackfillService(api, repo, 0).BackfillAsync("2330", null, default);
        Assert.Equal("被擋", r.Error);
        Assert.Equal(1, r.WeeksWritten);
        Assert.Equal(new[] { "2026-12-11", "2026-12-04" }, api.Asked);   // 不重試、不繼續
        Assert.Single((await repo.GetByStockIdAsync("2330")).Select(x => x.Date).Distinct());
        Assert.NotNull((await new TdccHoldingBackfillService(api, repo, 0).BackfillAsync("../x", null, default)).Error);
    }
}
