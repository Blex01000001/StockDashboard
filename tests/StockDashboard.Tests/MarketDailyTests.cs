using Microsoft.Extensions.Logging.Abstractions;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Implements;
using StockDashboard.Services;

namespace StockDashboard.Tests;

/// <summary>證交所 MI_INDEX (逐日全市場收盤行情) 的解析：用使用者提供的 2004 / 2008 / 2015 / 2025 年實際回應</summary>
public class MarketDailyParseTests
{
    private static List<StockDailyPriceEntity> Parse(string fixture) => TwseApiClient.ParseMarketDaily(Fixtures.Read(fixture));

    [Theory]
    [InlineData("mi_index_20040213.json", "2004-02-13", 689)]   // 710 列，其中 21 列當天沒有成交 ("--")
    [InlineData("mi_index_20080102.json", "2008-01-02", 711)]
    [InlineData("mi_index_20150105.json", "2015-01-05", 903)]
    [InlineData("mi_index_20250103.json", "2025-01-03", 1263)]
    public void 四個年代的實際回應都能解析_日期與筆數正確_略過沒有成交的證券(string fixture, string date, int count)
    {
        var rows = Parse(fixture);

        Assert.Equal(count, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Equal(date, r.TradeDate);
            Assert.NotNull(r.ClosePrice);
            Assert.NotNull(r.Volume);
        });
        Assert.Equal(rows.Count, rows.Select(r => r.StockId).Distinct().Count());   // 代號不重複
    }

    [Fact]
    public void 台積電2025_01_03_各欄位與實際回應一致_去千分號_價差為正()
    {
        var r = Parse("mi_index_20250103.json").Single(x => x.StockId == "2330");

        Assert.Equal((1080.0, 1085.0, 1075.0, 1075.0), (r.OpenPrice, r.HighPrice, r.LowPrice, r.ClosePrice));
        Assert.Equal((31_244_211L, 33_728_652_860L, 28_227), (r.Volume, r.Amount, r.TradeCount));
        Assert.Equal(10.0, r.PriceChange);   // <p style= color:red>+</p> 10.00
        Assert.Null(r.Note);
    }

    [Fact]
    public void 台積電2004_02_13_下跌價差為負()
    {
        var r = Parse("mi_index_20040213.json").Single(x => x.StockId == "2330");

        Assert.Equal((64.5, 64.5, 63.5, 64.0), (r.OpenPrice, r.HighPrice, r.LowPrice, r.ClosePrice));
        Assert.Equal((28_300_096L, 1_813_175_604L, 4_475), (r.Volume, r.Amount, r.TradeCount));
        Assert.Equal(-0.5, r.PriceChange);   // <p style= color:green>-</p> 0.50
    }

    [Fact]
    public void 平盤價差為0_除權息X價差為null_沒有成交的證券不出現()
    {
        var rows = Parse("mi_index_20250103.json");

        Assert.Equal(0.0, rows.Single(x => x.StockId == "00646").PriceChange);       // <p> </p> 0.00
        Assert.Null(rows.Single(x => x.StockId == "01007T").PriceChange);            // <p>X</p> (同 STOCK_DAY 的 "X0.00" 存 null)
        Assert.DoesNotContain(rows, x => x.StockId == "00625K");                      // 價格為 "--"，當天沒有成交
        Assert.Contains(rows, x => x.StockId == "0050");                              // ETF 也有
        Assert.Contains(Parse("mi_index_20040213.json"), x => x.StockId == "2002A");   // 特別股代號含英文字母 (有成交的)；沒成交的 1101A 則略過
    }

    [Fact]
    public void 非交易日_stat不是OK_回傳空清單()
    {
        Assert.Empty(TwseApiClient.ParseMarketDaily("""{"stat":"很抱歉，沒有符合條件的資料!"}"""));
    }

    [Fact]
    public void 回傳HTML_丟出看得懂的訊息_不當成沒資料()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => TwseApiClient.ParseMarketDaily("<html>blocked</html>"));
        Assert.Contains("不是 JSON", ex.Message);
    }

    [Fact]
    public void stat是OK卻找不到收盤行情表格_或缺必要欄位_丟例外()
    {
        var noTable = Assert.Throws<InvalidOperationException>(() =>
            TwseApiClient.ParseMarketDaily("""{"stat":"OK","date":"20250103","tables":[{"title":"大盤統計資訊","fields":["a"],"data":[]}]}"""));
        Assert.Contains("每日收盤行情", noTable.Message);

        var noColumn = Assert.Throws<InvalidOperationException>(() =>
            TwseApiClient.ParseMarketDaily("""{"stat":"OK","date":"20250103","tables":[{"title":"每日收盤行情","fields":["證券代號","證券名稱"],"data":[]}]}"""));
        Assert.Contains("缺少必要欄位", noColumn.Message);

        Assert.Throws<InvalidOperationException>(() => TwseApiClient.ParseMarketDaily("""{"stat":"OK","tables":[]}"""));   // 沒有 date
    }

    [Fact]
    public async Task 請求網址帶日期與全部證券類別()
    {
        var handler = FakeHttpHandler.Always(Fixtures.Read("mi_index_20250103.json"));
        var client = new TwseApiClient(new HttpClient(handler));

        var rows = await client.GetMarketDailyAsync(new DateTime(2025, 1, 3));

        Assert.Equal(1263, rows.Count);
        var url = handler.Requests.Single().ToString();
        Assert.Contains("MI_INDEX", url);
        Assert.Contains("date=20250103", url);
        Assert.Contains("type=ALLBUT0999", url);
    }

    [Fact]
    public async Task HTTP403_丟出請求過於頻繁的訊息()
    {
        var handler = FakeHttpHandler.Always("x", status: System.Net.HttpStatusCode.Forbidden);
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => new TwseApiClient(new HttpClient(handler)).GetMarketDailyAsync(new DateTime(2025, 1, 3)));
        Assert.Contains("403", ex.Message);
    }
}

public sealed class MarketDailySyncTests : IDisposable
{
    private readonly TempSqliteDb _db = new();
    public void Dispose() => _db.Dispose();

    /// <summary>假證交所：指定日期有資料 (兩檔股票)，其餘為非交易日；可指定某天拋出錯誤</summary>
    private sealed class FakeTwse : ITwseApiClient
    {
        public HashSet<DateTime> TradingDays { get; } = new();
        public DateTime? FailOn { get; set; }
        public List<DateTime> Calls { get; } = new();

        public Task<List<StockDailyPriceEntity>> GetMarketDailyAsync(DateTime date, CancellationToken ct = default)
        {
            Calls.Add(date);
            if (FailOn == date) throw new HttpRequestException("證交所回應 HTTP 403 Forbidden");
            string d = date.ToString("yyyy-MM-dd");
            return Task.FromResult(TradingDays.Contains(date)
                ? new List<StockDailyPriceEntity>
                {
                    new() { StockId = "2330", TradeDate = d, OpenPrice = 1, HighPrice = 2, LowPrice = 1, ClosePrice = 2, Volume = date.Day },
                    new() { StockId = "0050", TradeDate = d, OpenPrice = 1, HighPrice = 2, LowPrice = 1, ClosePrice = 2, Volume = date.Day }
                }
                : new List<StockDailyPriceEntity>());
        }

        public Task<List<StockDailyPriceEntity>> GetMonthlyPricesAsync(string stockId, DateTime month, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<List<StockNameEntity>> GetListedStocksAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<List<InstitutionalDailyEntity>> GetInstitutionalTradingAsync(DateTime date, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<List<InstitutionalDailyEntity>> GetForeignHoldingAsync(DateTime date, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private async Task<(StockPriceRepository Repo, FakeTwse Twse)> InitAsync()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        var twse = new FakeTwse();
        // 2026-10-26 (一) ~ 10-30 (五) 為交易日；11-02 (一) 也是交易日
        for (int d = 26; d <= 30; d++) twse.TradingDays.Add(new DateTime(2026, 10, d));
        twse.TradingDays.Add(new DateTime(2026, 11, 2));
        return (new StockPriceRepository(_db.Configuration), twse);
    }

    private static MarketDailySyncService Service(FakeTwse twse, StockPriceRepository repo, DateTime now) => new(twse, repo, repo, 0, () => now);

    private static readonly DateTime Evening = new(2026, 11, 3, 18, 0, 0);   // 11-03 (二) 晚上，已過 15:00

    [Fact]
    public async Task 由新到舊逐日下載_週末不請求_每天寫入並記錄()
    {
        var (repo, twse) = await InitAsync();

        var result = await Service(twse, repo, Evening).SyncAsync(new DateTime(2026, 10, 30), new DateTime(2026, 11, 3), null, CancellationToken.None);

        Assert.Equal(new[] { "11-03", "11-02", "10-30" }, twse.Calls.Select(c => c.ToString("MM-dd")));   // 11-03 無資料 (假設尚未有)，週六日略過
        Assert.Null(result.Error);
        Assert.Equal((3, 2, 4, 3), (result.Requests, result.DaysWithData, result.RowsWritten, result.DaysTotal));
        var log = await repo.GetMarketDailyCheckedAsync();
        Assert.True(log["2026-11-02"].HasData);
        Assert.True(log["2026-10-30"].HasData);
        Assert.False(log["2026-11-03"].HasData);   // 查過但沒資料也記錄
        Assert.Equal(2, (await repo.GetHistoricalPricesAsync("2330", "2026-10-30", "2026-11-03")).Count());
    }

    [Fact]
    public async Task 已查過的日期略過_再跑一次不再請求()
    {
        var (repo, twse) = await InitAsync();
        var service = Service(twse, repo, Evening);
        await service.SyncAsync(new DateTime(2026, 10, 26), new DateTime(2026, 11, 2), null, CancellationToken.None);
        int firstCalls = twse.Calls.Count;

        var again = await service.SyncAsync(new DateTime(2026, 10, 26), new DateTime(2026, 11, 2), null, CancellationToken.None);

        Assert.Equal(firstCalls, twse.Calls.Count);
        Assert.Equal((0, 6), (again.Requests, again.SkippedDays));
    }

    [Fact]
    public async Task 假日_查過無資料_之後不再查_但當天查的無資料下次還會查()
    {
        var (repo, twse) = await InitAsync();
        // 10-31 (六) 是週末不請求；用平日 11-04 (三) 當「平日假日」：當天 18:00 查過無資料
        var wed = new DateTime(2026, 11, 4);
        await Service(twse, repo, new DateTime(2026, 11, 4, 18, 0, 0)).SyncAsync(wed, wed, null, CancellationToken.None);
        Assert.Single(twse.Calls);

        // 同一天稍後再按：當天查的無資料 (可能尚未公布) → 再查一次
        await Service(twse, repo, new DateTime(2026, 11, 4, 20, 0, 0)).SyncAsync(wed, wed, null, CancellationToken.None);
        Assert.Equal(2, twse.Calls.Count);

        // 隔天再按：最後一次檢查還是當天的，所以再查一次；這次是「那天之後」查的，確定是假日
        await Service(twse, repo, new DateTime(2026, 11, 5, 18, 0, 0)).SyncAsync(wed, wed, null, CancellationToken.None);
        Assert.Equal(3, twse.Calls.Count);

        // 之後都不再查 (規則同三大法人：一個假日最多多花兩個請求)
        await Service(twse, repo, new DateTime(2026, 11, 6, 18, 0, 0)).SyncAsync(wed, wed, null, CancellationToken.None);
        Assert.Equal(3, twse.Calls.Count);
    }

    [Fact]
    public async Task 遇到錯誤立即停止_不重試_出錯那天不記錄_之前的資料都已存入()
    {
        var (repo, twse) = await InitAsync();
        twse.FailOn = new DateTime(2026, 10, 29);

        var result = await Service(twse, repo, Evening).SyncAsync(new DateTime(2026, 10, 26), new DateTime(2026, 11, 2), null, CancellationToken.None);

        Assert.Contains("2026-10-29", result.Error);
        Assert.Contains("403", result.Error);
        Assert.Equal(new[] { "11-02", "10-30", "10-29" }, twse.Calls.Select(c => c.ToString("MM-dd")));   // 10-29 之後不再請求，也不重試
        var log = await repo.GetMarketDailyCheckedAsync();
        Assert.True(log.ContainsKey("2026-10-30"));
        Assert.False(log.ContainsKey("2026-10-29"));   // 錯誤不當成沒資料
        Assert.Equal(2, (await repo.GetHistoricalPricesAsync("2330", "2026-10-26", "2026-11-02")).Count());

        // 排除問題後再按一次：接著跑，不重抓已完成的日期
        twse.FailOn = null;
        twse.Calls.Clear();
        var resumed = await Service(twse, repo, Evening).SyncAsync(new DateTime(2026, 10, 26), new DateTime(2026, 11, 2), null, CancellationToken.None);
        Assert.Null(resumed.Error);
        Assert.Equal(new[] { "10-29", "10-28", "10-27", "10-26" }, twse.Calls.Select(c => c.ToString("MM-dd")));
    }

    [Fact]
    public async Task 取消_已寫入的保留_回報已停止()
    {
        var (repo, twse) = await InitAsync();
        using var cts = new CancellationTokenSource();
        var progress = new Progress<MarketDailySyncProgress>(_ => { });
        var service = Service(twse, repo, Evening);
        cts.Cancel();

        var result = await service.SyncAsync(new DateTime(2026, 10, 26), new DateTime(2026, 11, 2), progress, cts.Token);

        Assert.True(result.Cancelled);
        Assert.Empty(twse.Calls);
    }

    [Fact]
    public async Task 今天15點前不查今天_15點後才查()
    {
        var (repo, twse) = await InitAsync();
        var today = new DateTime(2026, 11, 3);   // 週二

        await Service(twse, repo, today.AddHours(10)).SyncAsync(today, today, null, CancellationToken.None);
        Assert.Empty(twse.Calls);   // 15:00 前：尚未公布，不查今天

        await Service(twse, repo, today.AddHours(15)).SyncAsync(today, today, null, CancellationToken.None);
        Assert.Equal(new[] { today }, twse.Calls);
    }

    [Fact]
    public async Task 起點早於2004_02_11時從2004_02_11開始()
    {
        var (repo, twse) = await InitAsync();

        await Service(twse, repo, new DateTime(2004, 2, 16, 18, 0, 0)).SyncAsync(new DateTime(2004, 1, 1), new DateTime(2004, 2, 16), null, CancellationToken.None);

        Assert.Equal(new DateTime(2004, 2, 11), twse.Calls.Min());
        Assert.Equal(4, twse.Calls.Count);   // 2/16 (一)、2/13 (五)、2/12 (四)、2/11 (三)
    }

    [Fact]
    public async Task 更新到今天_從最後一個有資料的日期補起()
    {
        var (repo, twse) = await InitAsync();
        await repo.LogMarketDailyCheckAsync("2026-10-28", true, new DateTime(2026, 10, 28, 18, 0, 0));
        await repo.LogMarketDailyCheckAsync("2026-10-20", true, new DateTime(2026, 10, 20, 18, 0, 0));

        await Service(twse, repo, Evening).SyncRecentAsync(null, CancellationToken.None);

        // 從 10-28 補到 11-03：10-28 已有資料略過，其餘平日 11-03、11-02、10-30、10-29 要查
        Assert.Equal(new[] { "11-03", "11-02", "10-30", "10-29" }, twse.Calls.Select(c => c.ToString("MM-dd")));
    }

    [Fact]
    public async Task 更新到今天_完全沒有資料時只補最近30天()
    {
        var (repo, twse) = await InitAsync();

        await Service(twse, repo, Evening).SyncRecentAsync(null, CancellationToken.None);

        Assert.True(twse.Calls.Min() >= new DateTime(2026, 11, 3).AddDays(-30));
        Assert.True(twse.Calls.Count is >= 20 and <= 23);   // 30 天約 22 個平日
    }

    [Fact]
    public async Task 紀錄表讀寫_同一天再寫會覆蓋()
    {
        var (repo, _) = await InitAsync();
        await repo.LogMarketDailyCheckAsync("2026-11-02", false, new DateTime(2026, 11, 2, 12, 0, 0));
        await repo.LogMarketDailyCheckAsync("2026-11-02", true, new DateTime(2026, 11, 2, 18, 30, 0));

        var log = await repo.GetMarketDailyCheckedAsync();
        Assert.Single(log);
        Assert.Equal((true, new DateTime(2026, 11, 2, 18, 30, 0)), log["2026-11-02"]);
    }

    [Fact]
    public void 可查詢的最後一天_15點前是昨天_之後是今天()
    {
        Assert.Equal(new DateTime(2026, 11, 2), MarketDailySyncService.LastQueryableDay(new DateTime(2026, 11, 3, 14, 59, 0)));
        Assert.Equal(new DateTime(2026, 11, 3), MarketDailySyncService.LastQueryableDay(new DateTime(2026, 11, 3, 15, 0, 0)));
    }
}
