using Microsoft.Extensions.Logging.Abstractions;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Implements;
using StockDashboard.Services;

namespace StockDashboard.Tests;

public class AnnouncementTests : IDisposable
{
    private readonly TempSqliteDb _db = new();
    public void Dispose() => _db.Dispose();

    [Theory]
    [InlineData("公告本公司112年度現金股利除息基準日", true)]
    [InlineData("代子公司公告除權交易日", true)]
    [InlineData("董事會決議股利分派案", true)]
    [InlineData("董事會決議112年度盈餘分派", true)]
    [InlineData("董事會決議盈餘分派及召開股東常會", false)]   // 混合公告不濾
    [InlineData("董事會決議發行公司債、股利分派", false)]
    [InlineData("公告本公司董事會決議辦理現金增資", false)]
    [InlineData("", false)]
    public void 過濾_只濾除權息固定公告(string subject, bool expected) => Assert.Equal(expected, AnnouncementFilter.IsExRightsDividend(subject));

    [Fact]
    public void 民國日期與時間轉換()
    {
        Assert.Equal("2025-12-15", AnnouncementFilter.ParseRocDate("1141215"));
        Assert.Equal("2003-01-02", AnnouncementFilter.ParseRocDate("92/01/02"));
        Assert.Null(AnnouncementFilter.ParseRocDate("abc"));
        Assert.Equal("09:30:15", AnnouncementFilter.ParseTime("93015"));
        Assert.Equal("13:05:00", AnnouncementFilter.ParseTime("13:05"));
        Assert.Equal("", AnnouncementFilter.ParseTime(null));
    }

    [Fact]
    public void 證交所JSON解析_欄位名稱前後空白與壞列()
    {
        const string json = "[{\"出表日期\":\"1141215\",\"發言日期\":\"1141215\",\"發言時間\":\"93015\",\"公司代號\":\"2330\",\"公司名稱\":\"台積電\",\"主旨 \":\"公告董事會決議資本支出\",\"說明\":\"內容\"}," +
                            "{\"發言日期\":\"bad\",\"公司代號\":\"1101\",\"主旨\":\"x\"}]";
        var rows = TwseAnnouncementApiClient.Parse(json);
        var r = Assert.Single(rows);
        Assert.Equal(("2330", "2025-12-15", "09:30:15", "twse", "內容"), (r.StockId, r.Date, r.Time, r.Source, r.Content));
        Assert.Throws<InvalidOperationException>(() => TwseAnnouncementApiClient.Parse("<html>blocked</html>"));
        Assert.Throws<InvalidOperationException>(() => TwseAnnouncementApiClient.Parse("{}"));
    }

    private const string MopsPage = "<table><tr><th>公司代號</th></tr>" +
        "<tr><td>2330</td><td>台積電</td><td>114/12/15</td><td>09:30:15</td><td>公告董事會決議資本支出</td><td><input type=\"button\"/></td></tr>" +
        "<tr><td>2330</td><td>台積電</td><td>114/12/10</td><td>18:00:00</td><td>公告除息基準日</td><td></td></tr></table>";

    [Fact]
    public void 觀測站表格解析_被擋或改版丟例外_查無資料回空()
    {
        var rows = MopsAnnouncementApiClient.ParseTable(MopsPage, 200, "2330");
        Assert.Equal(2, rows.Count);
        Assert.Equal(("2025-12-15", "09:30:15", "公告董事會決議資本支出"), (rows[0].Date, rows[0].Time, rows[0].Subject));
        Assert.Empty(MopsAnnouncementApiClient.ParseTable("<div>查無資料</div>", 200, "2330"));
        Assert.Throws<InvalidOperationException>(() => MopsAnnouncementApiClient.ParseTable("<html>THE PAGE CANNOT BE ACCESSED</html>", 200, "2330"));
        Assert.Throws<InvalidOperationException>(() => MopsAnnouncementApiClient.ParseTable("<html>???</html>", 200, "2330"));
        Assert.Throws<InvalidOperationException>(() => MopsAnnouncementApiClient.ParseTable(MopsPage, 503, "2330"));
    }

    private static StockAnnouncementEntity A(string id, string date, string time, string subject, string source = "twse") =>
        new() { StockId = id, Date = date, Time = time, Subject = subject, Source = source };

    private sealed class FakeTwse : ITwseAnnouncementApiClient
    {
        public Task<List<StockAnnouncementEntity>> GetTodayAsync(CancellationToken ct = default) => Task.FromResult(new List<StockAnnouncementEntity>
        {
            A("2330", "2026-12-15", "09:00:00", "公告董事會決議資本支出"),
            A("2330", "2026-12-15", "10:00:00", "公告除息基準日"),
            A("1101", "2026-12-15", "11:00:00", "公告召開法說會")
        });
    }

    [Fact]
    public async Task 每日同步_濾除權息且重跑不重複()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        var repo = new StockAnnouncementRepository(_db.Configuration);
        var svc = new AnnouncementSyncService(new FakeTwse(), repo);
        var r1 = await svc.SyncTodayAsync(default);
        Assert.Equal((3, 1, 2), (r1.Fetched, r1.Filtered, r1.Inserted));
        var r2 = await svc.SyncTodayAsync(default);
        Assert.Equal(0, r2.Inserted);
        Assert.Single(await repo.GetByStockIdAsync("2330"));
    }

    private sealed class FakeMops : IMopsAnnouncementApiClient
    {
        public List<int> Asked { get; } = new();
        public int? FailYear { get; init; }
        public Task<List<StockAnnouncementEntity>> GetYearAsync(string stockId, int year, CancellationToken ct = default)
        {
            Asked.Add(year);
            if (year == FailYear) throw new InvalidOperationException("被擋");
            return Task.FromResult(new List<StockAnnouncementEntity> { A(stockId, $"{year}-03-01", "09:00:00", "公告某事項", "mops"), A(stockId, $"{year}-06-01", "09:00:00", "公告除權基準日", "mops") });
        }
    }

    [Fact]
    public async Task 回補_略過已補年度_今年重抓_濾除權息()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        var repo = new StockAnnouncementRepository(_db.Configuration);
        await repo.InsertNewAsync(new[] { A("2330", "2025-03-01", "09:00:00", "舊資料", "mops"), A("2330", "2026-01-05", "09:00:00", "今年舊資料", "mops") });
        var api = new FakeMops();
        var r = await new AnnouncementBackfillService(api, repo, 0, 2024, () => new DateTime(2026, 12, 15)).BackfillAsync("2330", null, default);
        Assert.Null(r.Error);
        Assert.Equal(new[] { 2026, 2024 }, api.Asked);   // 2025 已補過略過；2026 是今年一律重抓
        Assert.Equal((3, 2, 1, 2, 2), (r.YearsTotal, r.YearsFetched, r.YearsSkipped, r.Inserted, r.Filtered));
    }

    [Fact]
    public async Task 回補_出錯立即停止且保留已存()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        var repo = new StockAnnouncementRepository(_db.Configuration);
        var api = new FakeMops { FailYear = 2025 };
        var svc = new AnnouncementBackfillService(api, repo, 0, 2024, () => new DateTime(2026, 12, 15));
        var r = await svc.BackfillAsync("2330", null, default);
        Assert.Equal("被擋", r.Error);
        Assert.Equal(new[] { 2026, 2025 }, api.Asked);   // 不重試、不繼續
        Assert.Single(await repo.GetByStockIdAsync("2330"));
        Assert.NotNull((await svc.BackfillAsync("../x", null, default)).Error);
    }
}
