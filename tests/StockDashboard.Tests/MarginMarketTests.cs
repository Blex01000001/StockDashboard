using StockDashboard.Models.Entities;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Implements;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services;

namespace StockDashboard.Tests;

/// <summary>全市場每日融資融券 (證交所 MI_MARGN＋櫃買中心)：解析 (fixtures 是 2026-12 的實際回應節錄) 與同步。</summary>
public class MarginMarketTests : IDisposable
{
    private readonly TempSqliteDb _db = new();
    public void Dispose() => _db.Dispose();

    private static readonly DateTime D1218 = new(2026, 12, 18);

    [Fact]
    public void 證交所_欄位對應_融券買進是回補_略過合計()
    {
        var rows = MarginMarketApiClient.ParseTwse(Fixtures.Read("mi_margn_20261218.json"), D1218);

        Assert.Equal(new[] { "1101", "1102", "1213" }, rows.Select(r => r.StockId));
        var r1101 = rows[0];
        Assert.Equal("2026-12-18", r1101.TradeDate);
        Assert.Equal((566, 2211, 5), (r1101.MarginBuy!.Value, r1101.MarginSell!.Value, r1101.MarginCashRepay!.Value));
        Assert.Equal((40643, 38993, 1880795), (r1101.MarginPrevBalance!.Value, r1101.MarginBalance!.Value, r1101.MarginLimit!.Value));
        Assert.Equal((12, 2, 0), (r1101.ShortSell!.Value, r1101.ShortBuy!.Value, r1101.ShortCashRepay!.Value));   // 前日 5 + 賣 12 - 買 2 = 15
        Assert.Equal((5, 15, 3), (r1101.ShortPrevBalance!.Value, r1101.ShortBalance!.Value, r1101.OffsetLoanAndShort!.Value));
        Assert.Equal(0, rows[2].MarginBalance);   // 註記 OX、全 0 的列照存
    }

    [Fact]
    public void 證交所_非交易日_空清單_欄位改版丟例外()
    {
        Assert.Empty(MarginMarketApiClient.ParseTwse("{\"stat\":\"很抱歉，沒有符合條件的資料\"}", D1218));
        var ex = Assert.Throws<InvalidOperationException>(() => MarginMarketApiClient.ParseTwse(
            "{\"stat\":\"OK\",\"tables\":[{\"fields\":[\"代號\",\"名稱\",\"買賣\"],\"data\":[[\"1101\",\"台泥\",\"1\"]]}]}", D1218));
        Assert.Contains("欄位", ex.Message);
        Assert.Throws<InvalidOperationException>(() => MarginMarketApiClient.ParseTwse("<html>blocked</html>", D1218));
    }

    [Fact]
    public void 櫃買_欄位對應()
    {
        var rows = MarginMarketApiClient.ParseTpex(Fixtures.Read("tpex_margin_20261217.json"), new DateTime(2026, 12, 17));

        Assert.Equal(3, rows.Count);
        var r = rows.Single(x => x.StockId == "00679B");
        Assert.Equal("2026-12-17", r.TradeDate);
        Assert.Equal((8, 557, 0), (r.MarginBuy!.Value, r.MarginSell!.Value, r.MarginCashRepay!.Value));
        Assert.Equal((3471, 2922, 1411173), (r.MarginPrevBalance!.Value, r.MarginBalance!.Value, r.MarginLimit!.Value));
        Assert.Equal((1, 0, 0), (r.ShortSell!.Value, r.ShortBuy!.Value, r.ShortCashRepay!.Value));
        Assert.Equal((9, 10, 0), (r.ShortPrevBalance!.Value, r.ShortBalance!.Value, r.OffsetLoanAndShort!.Value));
    }

    [Fact]
    public void 櫃買_非交易日空清單_欄位改版丟例外()
    {
        Assert.Empty(MarginMarketApiClient.ParseTpex(Fixtures.Read("tpex_margin_no_data.json"), D1218));
        Assert.Throws<InvalidOperationException>(() => MarginMarketApiClient.ParseTpex("{\"tables\":[{\"fields\":[\"代號\"],\"data\":[[\"1\"]]}]}", D1218));
    }

    [Fact]
    public async Task 請求網址帶日期()
    {
        var handler = FakeHttpHandler.Always(Fixtures.Read("mi_margn_20261218.json"));
        await new MarginMarketApiClient(new HttpClient(handler)).GetTwseAsync(D1218);
        Assert.Contains("date=20261218", handler.Requests.Single().ToString());
        Assert.Contains("selectType=STOCK", handler.Requests.Single().ToString());

        var handler2 = FakeHttpHandler.Always(Fixtures.Read("tpex_margin_no_data.json"));
        await new MarginMarketApiClient(new HttpClient(handler2)).GetTpexAsync(D1218);
        Assert.Contains("date=2026/12/18", Uri.UnescapeDataString(handler2.Requests.Single().ToString()));
    }

    private sealed class FakeClient : IMarginMarketApiClient
    {
        public HashSet<string> TwseDays { get; } = new();
        public HashSet<string> TpexDays { get; } = new();
        public bool Throw { get; set; }
        public List<string> Calls { get; } = new();

        private static StockMarginDailyEntity Row(string id, DateTime d) => new() { StockId = id, TradeDate = d.ToString("yyyy-MM-dd"), MarginBalance = 10 };

        public Task<List<StockMarginDailyEntity>> GetTwseAsync(DateTime date, CancellationToken ct = default)
        {
            Calls.Add("twse " + date.ToString("MM-dd"));
            if (Throw) throw new HttpRequestException("blocked");
            return Task.FromResult(TwseDays.Contains(date.ToString("yyyy-MM-dd")) ? new List<StockMarginDailyEntity> { Row("2330", date) } : new());
        }

        public Task<List<StockMarginDailyEntity>> GetTpexAsync(DateTime date, CancellationToken ct = default)
        {
            Calls.Add("tpex " + date.ToString("MM-dd"));
            return Task.FromResult(TpexDays.Contains(date.ToString("yyyy-MM-dd")) ? new List<StockMarginDailyEntity> { Row("6488", date) } : new());
        }
    }

    private async Task<StockMarginRepository> InitAsync()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        return new StockMarginRepository(_db.Configuration);
    }

    [Fact]
    public async Task 同步_從最新日期隔天補到今天_假日略過_兩個市場一起寫入()
    {
        var repo = await InitAsync();
        await repo.UpsertAsync(new[] { new StockMarginDailyEntity { StockId = "2330", TradeDate = "2026-12-16" } });
        var fake = new FakeClient();
        foreach (var d in new[] { "2026-12-17", "2026-12-18" }) { fake.TwseDays.Add(d); fake.TpexDays.Add(d); }   // 12-21 (週一) 還沒公布
        var service = new MarginMarketSyncService(fake, repo, 0, () => new DateTime(2026, 12, 21, 12, 0, 0));

        var r = await service.SyncRecentAsync(null, default);

        Assert.Null(r.Error);
        Assert.Equal((2, 4, "2026-12-18"), (r.DaysWithData, r.RowsWritten, r.LastDate));
        Assert.Equal(5, r.Requests);   // 17、18 各 2 個 + 21 (證交所沒資料不再問櫃買) 1 個；週末不問
        Assert.Equal("2026-12-18", await repo.GetLastDateAsync());
        Assert.Single(await repo.GetByStockIdAsync("6488"), x => x.TradeDate == "2026-12-17");
    }

    [Fact]
    public async Task 同步_已是最新不發請求_錯誤立即停止保留已寫入()
    {
        var repo = await InitAsync();
        var fake = new FakeClient();
        await repo.UpsertAsync(new[] { new StockMarginDailyEntity { StockId = "2330", TradeDate = "2026-12-21" } });
        var latest = await new MarginMarketSyncService(fake, repo, 0, () => new DateTime(2026, 12, 21)).SyncRecentAsync(null, default);
        Assert.Equal(0, latest.Requests);

        fake.Throw = true;
        var failed = await new MarginMarketSyncService(fake, repo, 0, () => new DateTime(2026, 12, 23)).SyncRecentAsync(null, default);
        Assert.Contains("blocked", failed.Error);
        Assert.Single(fake.Calls);   // 第一個請求失敗就停，不重試
    }

    [Fact]
    public async Task 同步_櫃買沒資料就整天不寫入並停止()
    {
        var repo = await InitAsync();
        var fake = new FakeClient();
        fake.TwseDays.Add("2026-12-18");   // 只有證交所有
        var service = new MarginMarketSyncService(fake, repo, 0, () => new DateTime(2026, 12, 18));

        var r = await service.SyncRecentAsync(null, default);

        Assert.Equal(0, r.DaysWithData);
        Assert.Null(await repo.GetLastDateAsync());
    }

    [Fact]
    public async Task 同步_沒有資料時最多補7天()
    {
        var repo = await InitAsync();
        var fake = new FakeClient();
        var service = new MarginMarketSyncService(fake, repo, 0, () => new DateTime(2026, 12, 21));
        await service.SyncRecentAsync(null, default);
        Assert.Equal("twse 12-14", fake.Calls[0]);   // 12-14 (週一) 起，週末略過
    }

    // ── 歷史回補 ──

    private static List<StockMarginDailyEntity> Many(string date, int n) =>
        Enumerable.Range(0, n).Select(i => new StockMarginDailyEntity { StockId = $"S{i:D4}", TradeDate = date, MarginBalance = 1 }).ToList();

    [Fact]
    public async Task 回補_由新到舊_略過抓齊的日期_假日與櫃買缺資料不寫入()
    {
        var repo = await InitAsync();
        await repo.UpsertAsync(Many("2026-12-18", 600));    // 抓齊 → 略過
        await repo.UpsertAsync(Many("2026-12-17", 3));      // FinMind 零星資料 → 重抓覆蓋
        var fake = new FakeClient();
        foreach (var d in new[] { "2026-12-17", "2026-12-16" }) fake.TwseDays.Add(d);
        fake.TpexDays.Add("2026-12-17");                    // 12-16 櫃買沒資料；12-15 假日
        var service = new MarginMarketBackfillService(fake, repo, 0, () => new DateTime(2026, 12, 18));

        var r = await service.BackfillAsync(1, null, default);

        Assert.Null(r.Error);
        Assert.Equal((1, 1, 1, 2), (r.DaysWritten, r.DaysSkipped, r.OtcMissing, r.RowsWritten));
        Assert.Equal("2026-12-17", r.OldestDate);
        Assert.Equal("twse 12-17", fake.Calls[0]);          // 12-18 抓齊略過，由新到舊從 12-17 開始
        Assert.Equal(2, (await repo.GetByStockIdAsync("2330")).Count() + (await repo.GetByStockIdAsync("6488")).Count());
        Assert.Contains("2026-12-17", (await repo.GetCompleteDatesAsync(1)));
    }

    [Fact]
    public async Task 回補_錯誤立即停止_取消回報已停止()
    {
        var repo = await InitAsync();
        var fake = new FakeClient { Throw = true };
        var failed = await new MarginMarketBackfillService(fake, repo, 0, () => new DateTime(2026, 12, 18)).BackfillAsync(1, null, default);
        Assert.Contains("blocked", failed.Error);
        Assert.Single(fake.Calls);

        var cts = new CancellationTokenSource();
        cts.Cancel();
        var stopped = await new MarginMarketBackfillService(new FakeClient(), repo, 0, () => new DateTime(2026, 12, 18)).BackfillAsync(1, null, cts.Token);
        Assert.True(stopped.Cancelled);
        Assert.Null(stopped.Error);
    }
}
