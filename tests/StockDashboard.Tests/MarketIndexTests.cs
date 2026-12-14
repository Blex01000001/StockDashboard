using System.Net;
using Microsoft.Extensions.Configuration;
using StockDashboard.Models;
using StockDashboard.Models.Entities;
using StockDashboard.Models.Patterns;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Implements;
using StockDashboard.Services;

namespace StockDashboard.Tests;

public class MarketIndexApiTests
{
    [Fact]
    public void 解析Yahoo日線_略過null列_日期取UTC_價格取小數2位()
    {
        var rows = MarketIndexApiClient.ParseResponse(Fixtures.Read("yahoo_sox_chart.json"), 200, "SOX");

        // 13 個交易日，其中 2026-10-26 各欄為 null → 12 筆；由舊到新
        Assert.Equal(12, rows.Count);
        Assert.DoesNotContain(rows, r => r.TradeDate == "2026-10-26");
        Assert.Equal(rows.Select(r => r.TradeDate).OrderBy(d => d, StringComparer.Ordinal), rows.Select(r => r.TradeDate));
        Assert.Equal(("2026-10-19", "2026-11-04"), (rows[0].TradeDate, rows[^1].TradeDate));
        Assert.All(rows, r =>
        {
            Assert.Equal("SOX", r.Code);
            Assert.Equal(Math.Round(r.Close, 2), r.Close);   // float 長尾小數已四捨五入
            Assert.True(r.Low < r.Open && r.Open < r.High);
        });
        // 11-02 之後是美東冬令 (時間戳 14:30 UTC)，日期仍是同一天
        Assert.Contains(rows, r => r.TradeDate == "2026-11-02");
    }

    [Fact]
    public void 解析_同一天多筆以最後一筆為準_缺欄位的列略過()
    {
        // 1793000000 = 2026-10-26 07:33 UTC (只用來測日期轉換)；兩筆同一天 → 後者；第三筆缺 close → 略過
        var json = """
            {"chart":{"result":[{"timestamp":[1793000000,1793000100,1793086400],
              "indicators":{"quote":[{"open":[1,2,3],"high":[2,4,5],"low":[0.5,1,2],"close":[1.5,3,null],"volume":[10,20,30]}]}}],"error":null}}
            """;
        var row = Assert.Single(MarketIndexApiClient.ParseResponse(json, 200, "SOX"));
        Assert.Equal(("2026-10-26", 2.0, 3.0, 20L), (row.TradeDate, row.Open, row.Close, row.Volume));
    }

    [Fact]
    public void 解析_區間內沒有交易日時回傳空清單()
    {
        var json = """{"chart":{"result":[{"meta":{"symbol":"^SOX"},"indicators":{"quote":[{}]}}],"error":null}}""";
        Assert.Empty(MarketIndexApiClient.ParseResponse(json, 200, "SOX"));
    }

    [Theory]
    [InlineData(429, "Too Many Requests", "請求過多")]
    [InlineData(404, "{\"chart\":{\"result\":null,\"error\":{\"code\":\"Not Found\",\"description\":\"No data found, symbol may be delisted\"}}}", "No data found")]
    [InlineData(500, "{\"chart\":{\"result\":null,\"error\":null}}", "HTTP 500")]
    [InlineData(200, "<html>blocked</html>", "不是 JSON")]
    [InlineData(200, "{\"foo\":1}", "格式不符")]
    [InlineData(200, "{\"chart\":{\"result\":[],\"error\":null}}", "chart.result")]
    public void 解析_錯誤回應丟出看得懂的訊息(int status, string body, string expected)
    {
        var ex = Assert.ThrowsAny<InvalidOperationException>(() => MarketIndexApiClient.ParseResponse(body, status, "SOX"));
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public async Task 請求用period1_period2指定區間_含to當天_並編碼代號()
    {
        var handler = FakeHttpHandler.Always(Fixtures.Read("yahoo_sox_chart.json"));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["MarketIndex:ChartUrl"] = "http://x/v8/finance/chart/" }).Build();
        var rows = await new MarketIndexApiClient(new HttpClient(handler), config)
            .GetDailyAsync("SOX", "^SOX", new DateTime(2025, 11, 5), new DateTime(2026, 11, 5));

        Assert.NotEmpty(rows);
        var url = handler.Requests.Single().AbsoluteUri;   // ToString() 會把 %5E 還原成 ^，這裡要看實際送出的編碼
        Assert.StartsWith("http://x/v8/finance/chart/%5ESOX?", url);
        Assert.Contains("interval=1d", url);   // 區間查詢才回日線 (range=max 會降成月線)
        Assert.Contains($"period1={new DateTimeOffset(2025, 11, 5, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds()}", url);
        Assert.Contains($"period2={new DateTimeOffset(2026, 11, 6, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds()}", url);
    }
}

public class MarketIndexRepositoryAndSyncTests : IDisposable
{
    private readonly TempSqliteDb _db = new();
    public void Dispose() => _db.Dispose();

    private async Task<MarketIndexRepository> InitAsync()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        return new MarketIndexRepository(_db.Configuration);
    }

    private static MarketIndexEntity Bar(string date, string code = "SOX", double open = 100, double close = 101) =>
        new() { Code = code, TradeDate = date, Open = open, High = Math.Max(open, close) + 5, Low = Math.Min(open, close) - 5, Close = close, Volume = 0 };

    [Fact]
    public async Task 寫入_同日覆蓋_讀回由舊到新_並有摘要()
    {
        var repo = await InitAsync();
        Assert.Equal((null, null, 0), await repo.GetSummaryAsync("SOX"));

        await repo.UpsertAsync(new[] { Bar("2026-11-03"), Bar("2026-11-02") });
        await repo.UpsertAsync(new[] { Bar("2026-11-03", open: 200, close: 210), Bar("2026-11-04") });   // 11-03 覆蓋

        var all = (await repo.GetAllAsync("SOX")).ToList();
        Assert.Equal(new[] { "2026-11-02", "2026-11-03", "2026-11-04" }, all.Select(r => r.TradeDate));
        Assert.Equal((200.0, 210.0), (all[1].Open, all[1].Close));
        Assert.Equal(("2026-11-02", "2026-11-04", 3), await repo.GetSummaryAsync("SOX"));
        Assert.Empty(await repo.GetAllAsync("OTHER"));
    }

    [Fact]
    public async Task 讀取失敗時回傳空清單_不影響圖表()
    {
        // 舊資料庫沒有 MarketIndexDaily 表 (沒跑過初始化)
        var repo = new MarketIndexRepository(_db.Configuration);
        Assert.Empty(await repo.GetAllOrEmptyAsync("SOX"));
    }

    [Fact]
    public async Task 同步_從2020年起一次取回_寫入並保留先前累積的資料()
    {
        var repo = await InitAsync();
        await repo.UpsertAsync(new[] { Bar("2024-01-02") });   // 2020 年之前、先前累積的資料

        var api = new FakeIndexApi(new List<MarketIndexEntity> { Bar("2026-11-03"), Bar("2026-11-04") });
        var result = await new MarketIndexSyncService(api, repo, () => new DateTime(2026, 11, 5, 15, 30, 0)).SyncSoxAsync(CancellationToken.None);

        Assert.Null(result.Error);
        Assert.Equal((2, "2026-11-03", "2026-11-04"), (result.RowsWritten, result.FirstDate, result.LastDate));
        Assert.Equal(("SOX", "^SOX", new DateTime(2020, 1, 1), new DateTime(2026, 11, 5)), api.LastCall);
        Assert.Equal(("2024-01-02", "2026-11-04", 3), await repo.GetSummaryAsync("SOX"));
    }

    [Fact]
    public async Task 加權指數同步_沒有資料時從1997年起一次取回_寫入TWII_不影響費半()
    {
        var repo = await InitAsync();
        await repo.UpsertAsync(new[] { Bar("2026-11-04") });   // 費半的資料

        var api = new FakeIndexApi(new List<MarketIndexEntity> { Bar("2020-01-02", "TWII"), Bar("2026-11-27", "TWII") });
        var result = await new MarketIndexSyncService(api, repo, () => new DateTime(2026, 11, 30, 10, 0, 0)).SyncTwiiAsync(CancellationToken.None);

        Assert.Null(result.Error);
        Assert.Equal((2, "2020-01-02", "2026-11-27"), (result.RowsWritten, result.FirstDate, result.LastDate));
        Assert.Equal(("TWII", "^TWII", new DateTime(1997, 7, 2), new DateTime(2026, 11, 30)), api.LastCall);
        Assert.Equal(("2020-01-02", "2026-11-27", 2), await repo.GetSummaryAsync("TWII"));
        Assert.Equal(("2026-11-04", "2026-11-04", 1), await repo.GetSummaryAsync("SOX"));
    }

    [Fact]
    public async Task 美元兌台幣同步_Yahoo代號_從2020年起()
    {
        var repo = await InitAsync();
        var api = new FakeIndexApi(new List<MarketIndexEntity> { Bar("2026-11-27", "USDTWD") });
        var svc = new MarketIndexSyncService(api, repo, () => new DateTime(2026, 11, 30, 10, 0, 0));

        Assert.Null((await svc.SyncUsdTwdAsync(CancellationToken.None)).Error);
        Assert.Equal(("USDTWD", "TWD=X", new DateTime(2020, 1, 1), new DateTime(2026, 11, 30)), api.LastCall);
    }

    [Fact]
    public async Task 櫃買指數同步_用櫃買中心資料_不呼叫Yahoo()
    {
        var repo = await InitAsync();
        var api = new FakeIndexApi(new List<MarketIndexEntity>());
        var tpex = new FakeTpex(TpexIndexApiClient.ParseResponse("[{\"Date\":\"1151126\",\"Close\":\"1,234.5\",\"Change\":\"1\"},{\"date\":\"20261127\",\"close\":1240.123}]", 200));
        var svc = new MarketIndexSyncService(api, repo, () => new DateTime(2026, 11, 30), tpex);

        var r = await svc.SyncOtcAsync(CancellationToken.None);

        Assert.Null(r.Error);
        Assert.Equal((2, "2026-11-26", "2026-11-27"), (r.RowsWritten, r.FirstDate, r.LastDate));
        Assert.Equal(("2026-11-26", "2026-11-27", 2), await repo.GetSummaryAsync("OTC"));
        Assert.Null(api.LastCall);
        Assert.NotNull((await new MarketIndexSyncService(api, repo).SyncOtcAsync(CancellationToken.None)).Error);   // 沒有櫃買來源
    }

    [Fact]
    public void 櫃買中心回應_日期民國與西元_壞資料略過_錯誤丟例外()
    {
        var rows = TpexIndexApiClient.ParseResponse("[{\"Date\":\"990104\",\"Close\":\"100\"},{\"Date\":\"bad\",\"Close\":\"1\"},{\"Date\":\"20261127\",\"Close\":\"0\"},{\"Date\":\"2026-11-28\",\"Close\":\"5\"}]", 200);
        Assert.Equal(new[] { "2010-01-04", "2026-11-28" }, rows.Select(r => r.TradeDate));
        Assert.All(rows, r => Assert.Equal(r.Close, r.High));
        Assert.Throws<InvalidOperationException>(() => TpexIndexApiClient.ParseResponse("{}", 200));
        Assert.Throws<InvalidOperationException>(() => TpexIndexApiClient.ParseResponse("<html>", 200));
        Assert.Throws<InvalidOperationException>(() => TpexIndexApiClient.ParseResponse("[]", 503));
    }

    [Fact]
    public void Yahoo查無代號_標記SymbolMissing_其他錯誤不標記()
    {
        var ex = Assert.Throws<MarketIndexSymbolException>(() => MarketIndexApiClient.ParseResponse("{\"chart\":{\"result\":null,\"error\":{\"code\":\"Not Found\",\"description\":\"No data found, symbol may be delisted\"}}}", 404, "X"));
        Assert.True(ex.SymbolMissing);
        Assert.False(Assert.Throws<MarketIndexSymbolException>(() => MarketIndexApiClient.ParseResponse("{\"chart\":{\"result\":null,\"error\":{\"description\":\"Too Many Requests\"}}}", 200, "X")).SymbolMissing);
    }

    [Fact]
    public async Task 加權指數同步_沒資料時回報錯誤()
    {
        var repo = await InitAsync();
        var empty = await new MarketIndexSyncService(new FakeIndexApi(new List<MarketIndexEntity>()), repo).SyncTwiiAsync(CancellationToken.None);
        Assert.Contains("加權指數", empty.Error);
    }

    [Fact]
    public async Task 同步_失敗或沒資料時回報錯誤_不寫入()
    {
        var repo = await InitAsync();

        var failed = await new MarketIndexSyncService(new FakeIndexApi(new InvalidOperationException("Yahoo 回應請求過多 (HTTP 429)")), repo).SyncSoxAsync(CancellationToken.None);
        Assert.Contains("429", failed.Error);

        var empty = await new MarketIndexSyncService(new FakeIndexApi(new List<MarketIndexEntity>()), repo).SyncSoxAsync(CancellationToken.None);
        Assert.NotNull(empty.Error);
        Assert.Equal(0, (await repo.GetSummaryAsync("SOX")).Days);
    }

    private sealed class FakeTpex(List<MarketIndexEntity> rows) : ITpexIndexApiClient
    {
        public Task<List<MarketIndexEntity>> GetRecentAsync(CancellationToken ct = default) => Task.FromResult(rows);
    }

    private sealed class FakeIndexApi : IMarketIndexApiClient
    {
        private readonly List<MarketIndexEntity>? _rows;
        private readonly Exception? _error;
        public (string Code, string Symbol, DateTime From, DateTime To)? LastCall { get; private set; }
        public FakeIndexApi(List<MarketIndexEntity> rows) => _rows = rows;
        public FakeIndexApi(Exception error) => _error = error;

        public Task<List<MarketIndexEntity>> GetDailyAsync(string code, string symbol, DateTime from, DateTime to, CancellationToken cancellationToken = default)
        {
            LastCall = (code, symbol, from, to);
            return _error != null ? Task.FromException<List<MarketIndexEntity>>(_error) : Task.FromResult(_rows!);
        }
    }
}

public class MarketIndexAlignmentTests
{
    // 美股行情：日期、開、高、低、收
    private static MarketIndexEntity Us(string date, double o, double h, double l, double c) =>
        new() { Code = "SOX", TradeDate = date, Open = o, High = h, Low = l, Close = c };

    private static List<PatternCandle> Candles(IEnumerable<string> dates) => dates.Select(d => new PatternCandle { Date = d }).ToList();

    private static (double?, double?, double?, double?, string?) Of(PatternCandle c) => (c.SoxOpen, c.SoxHigh, c.SoxLow, c.SoxClose, c.SoxDate);

    [Fact]
    public void 一般日對應前一個美股交易日_週一對應週五_美股休市日留空()
    {
        // 台股：10-29 (四) 10-30 (五) 11-02 (一) 11-03 11-04 11-05 11-06 11-09 (一)
        var tw = new[] { "2026-10-29", "2026-10-30", "2026-11-02", "2026-11-03", "2026-11-04", "2026-11-05", "2026-11-06", "2026-11-09" };
        // 美股：10-29 10-30 11-02 11-03 (11-04 休市) 11-05 11-06
        var us = new[]
        {
            Us("2026-10-29", 10, 12, 9, 11), Us("2026-10-30", 20, 22, 19, 21), Us("2026-11-02", 30, 32, 29, 31),
            Us("2026-11-03", 40, 42, 39, 41), Us("2026-11-05", 50, 52, 49, 51), Us("2026-11-06", 60, 62, 59, 61),
        };
        var candles = Candles(tw);

        PatternScanService.ApplyMarketIndex(candles, tw, us);

        Assert.Equal((null, null, null, null, null), Of(candles[0]));             // 10-29：之前沒有資料
        Assert.Equal((10, 12, 9, 11, "2026-10-29"), Of(candles[1]));              // 10-30 ← 美股 10-29
        Assert.Equal((20, 22, 19, 21, "2026-10-30"), Of(candles[2]));             // 週一 11-02 ← 週五 10-30
        Assert.Equal((30, 32, 29, 31, "2026-11-02"), Of(candles[3]));             // 11-03 ← 11-02
        Assert.Equal((40, 42, 39, 41, "2026-11-03"), Of(candles[4]));             // 11-04 ← 11-03
        Assert.Equal((null, null, null, null, null), Of(candles[5]));             // 11-05：美股 11-04 休市 → 留空，不重複 11-03
        Assert.Equal((50, 52, 49, 51, "2026-11-05"), Of(candles[6]));             // 11-06 ← 11-05
        Assert.Equal((60, 62, 59, 61, "2026-11-06"), Of(candles[7]));             // 週一 11-09 ← 週五 11-06
    }

    [Fact]
    public void 台股連假期間的多個美股交易日合併成一根()
    {
        // 台股 11-04、11-05 休市
        var tw = new[] { "2026-11-02", "2026-11-03", "2026-11-06", "2026-11-09" };
        var us = new[]
        {
            Us("2026-11-02", 10, 15, 9, 12),    // → 11-03
            Us("2026-11-03", 20, 30, 18, 25),   // ┐
            Us("2026-11-04", 26, 40, 24, 35),   // ├ 都在台股 11-06 開盤前收盤 → 合併
            Us("2026-11-05", 36, 38, 5, 8),     // ┘
        };
        var candles = Candles(tw);

        PatternScanService.ApplyMarketIndex(candles, tw, us);

        Assert.Equal((10, 15, 9, 12, "2026-11-02"), Of(candles[1]));
        // 合併：開 = 11-03 的開、收 = 11-05 的收、高 = 最大 (40)、低 = 最小 (5)、日期 = 最後一天
        Assert.Equal((20, 40, 5, 8, "2026-11-05"), Of(candles[2]));
        Assert.Equal((null, null, null, null, null), Of(candles[3]));   // 11-09：之後沒有新的美股
    }

    [Fact]
    public void 晚於最後一個台股交易日的美股忽略_不影響合併結果()
    {
        var tw = new[] { "2026-11-02", "2026-11-03" };
        var us = new[] { Us("2026-11-02", 1, 2, 0.5, 1.5), Us("2026-11-03", 3, 4, 2.5, 3.5) };   // 11-03 美股在台股 11-03 之後才輪到
        var candles = Candles(tw);

        PatternScanService.ApplyMarketIndex(candles, tw, us);

        Assert.Equal((null, null, null, null, null), Of(candles[0]));
        Assert.Equal((1, 2, 0.5, 1.5, "2026-11-02"), Of(candles[1]));
    }

    [Fact]
    public void 只填一段窗口_結果與整段一致()
    {
        // 窗口第一根 (11-03) 的前一個台股日 (11-02) 不在窗口內：要靠完整日線的日期才知道區間起點 (這裡是週末後的合併)
        var tw = new[] { "2026-10-30", "2026-11-02", "2026-11-03", "2026-11-04" };
        var us = new[] { Us("2026-10-29", 1, 2, 0, 1), Us("2026-10-30", 5, 9, 4, 8), Us("2026-11-02", 7, 8, 6, 7.5) };
        var all = Candles(tw);
        PatternScanService.ApplyMarketIndex(all, tw, us);

        var window = Candles(tw.Skip(2));   // 只有 11-03、11-04
        PatternScanService.ApplyMarketIndex(window, tw, us);

        Assert.Equal(Of(all[2]), Of(window[0]));
        Assert.Equal(Of(all[3]), Of(window[1]));
        Assert.Equal((7, 8, 6, 7.5, "2026-11-02"), Of(window[0]));
    }

    [Fact]
    public void 費半均線用美股自己的交易日算_合併時取最後一個美股日的值()
    {
        // 台股 11-04、11-05 休市；美股連續 6 個交易日，收盤 10、20、30、40、50、60
        var tw = new[] { "2026-11-02", "2026-11-03", "2026-11-06", "2026-11-09" };
        var us = new[]
        {
            Us("2026-10-30", 10, 10, 10, 10), Us("2026-11-02", 20, 20, 20, 20), Us("2026-11-03", 30, 30, 30, 30),
            Us("2026-11-04", 40, 40, 40, 40), Us("2026-11-05", 50, 50, 50, 50), Us("2026-11-06", 60, 60, 60, 60),
        };
        var candles = Candles(tw);

        PatternScanService.ApplyMarketIndex(candles, tw, us);

        // 美股序列的 MA5：11-05 = (10+20+30+40+50)/5 = 30、11-06 = (20+30+40+50+60)/5 = 40；更早的天數不足為 null
        Assert.Null(candles[0].SoxMa5);                      // 11-02 ← 美股 10-30 (第 1 個交易日)
        Assert.Null(candles[1].SoxMa5);                      // 11-03 ← 美股 11-02 (第 2 個)
        Assert.Equal(30.0, candles[2].SoxMa5);               // 台股 11-06 合併美股 11-03 ~ 11-05 → 取最後一個 (11-05) 的 MA5
        Assert.Equal(40.0, candles[3].SoxMa5);               // 台股 11-09 ← 美股 11-06
        Assert.All(candles, c => { Assert.Null(c.SoxMa10); Assert.Null(c.SoxMa20); Assert.Null(c.SoxMa60); Assert.Null(c.SoxMa120); });   // 只有 6 個交易日
    }

    [Fact]
    public void 費半均線_美股休市日留空_且各週期用各自的天數()
    {
        // 22 個美股交易日 (收盤 1 ~ 22)，台股每天都開
        var us = Enumerable.Range(0, 22).Select(i => Us(new DateTime(2026, 10, 1).AddDays(i).ToString("yyyy-MM-dd"), i + 1, i + 1, i + 1, i + 1)).ToList();
        var tw = Enumerable.Range(0, 24).Select(i => new DateTime(2026, 10, 1).AddDays(i + 1).ToString("yyyy-MM-dd")).ToList();   // 隔天對應
        var candles = Candles(tw);

        PatternScanService.ApplyMarketIndex(candles, tw, us);

        // 台股日 index 20 對應美股 index 20 (收盤 21)，各週期的均線 = 最近 N 個美股收盤的平均
        var c = candles[20];
        Assert.Equal(21.0 - 2, c.SoxMa5);                   // (17+18+19+20+21)/5 = 19
        Assert.Equal(21.0 - 4.5, c.SoxMa10);                // (12..21)/10 = 16.5
        Assert.Equal(11.5, c.SoxMa20);                      // (2..21)/20 = 11.5
        Assert.Null(c.SoxMa60);
        // 美股只到第 22 天，台股最後兩天沒有新的美股 → 留空 (均線也是)
        Assert.Null(candles[22].SoxClose);
        Assert.Null(candles[22].SoxMa5);
        Assert.Null(candles[23].SoxMa20);
    }

    [Fact]
    public void 費半均線_只填一段窗口時與整段一致()
    {
        var tw = Enumerable.Range(0, 30).Select(i => new DateTime(2026, 10, 1).AddDays(i + 1).ToString("yyyy-MM-dd")).ToArray();
        var us = Enumerable.Range(0, 30).Select(i => Us(new DateTime(2026, 10, 1).AddDays(i).ToString("yyyy-MM-dd"), 100 + i, 105 + i, 95 + i, 100 + i * 1.5)).ToList();
        var all = Candles(tw);
        PatternScanService.ApplyMarketIndex(all, tw, us);

        var window = Candles(tw.Skip(20));
        PatternScanService.ApplyMarketIndex(window, tw, us);

        for (int i = 0; i < window.Count; i++)
        {
            Assert.Equal(all[20 + i].SoxMa5, window[i].SoxMa5);
            Assert.Equal(all[20 + i].SoxMa20, window[i].SoxMa20);
        }
        Assert.NotNull(window[0].SoxMa20);   // 視窗第一根之前的美股也參與計算
    }

    [Fact]
    public void 沒有指數資料時不填()
    {
        var candles = Candles(new[] { "2026-11-02" });
        PatternScanService.ApplyMarketIndex(candles, new[] { "2026-11-02" }, Array.Empty<MarketIndexEntity>());
        Assert.Null(candles[0].SoxClose);
    }

    [Fact]
    public void 技術圖表依資料填入費半_改顯示筆數時重填()
    {
        var full = Enumerable.Range(0, 40).Select(i => new StockDataPoint
        {
            Date = new DateTime(2026, 9, 1).AddDays(i).ToString("yyyy-MM-dd"), Open = 100, High = 101, Low = 99, Close = 100, Volume = 1000
        }).ToList();
        // 每個日期都有美股：台股日 i 對應美股日 i − 1
        var us = full.Select((c, i) => Us(c.Date, 1000 + i, 1010 + i, 990 + i, 1005 + i)).ToList();

        var data = StockChartService.Build(full, 10, new IndicatorSettings(), Array.Empty<InstitutionalDailyEntity>(), null, us);
        Assert.Equal(10, data.Candles.Count);
        Assert.Equal(1005 + 29, data.Candles[0].SoxClose);   // 窗口第一根是第 30 天 (index 30)，對應 index 29 的美股

        StockChartService.SetWindow(data, 0, new IndicatorSettings());
        Assert.Null(data.Candles[0].SoxClose);                // 全部：第一根之前沒資料
        Assert.Equal(1005 + 38, data.Candles[^1].SoxClose);
    }

    [Fact]
    public void 附圖選項_費半在原油之後且排最後()
    {
        var options = ChartDisplaySettings.SubChartOptions.Select(o => o.Value).ToList();
        Assert.Equal(new[] { "oil", "oilYahoo", "sox", "twii" }, options.TakeLast(4));
        var state = new ChartDisplaySettings();
        state.SubCharts.Add("sox");
        state.SubCharts.Add("macd");
        Assert.Equal(new[] { "volume", "macd", "sox" }, state.OrderedSubCharts);
    }
}

public class SubChartOrderTests
{
    private static ChartDisplaySettings WithAll()
    {
        var state = new ChartDisplaySettings();
        foreach (var o in ChartDisplaySettings.SubChartOptions) state.SubCharts.Add(o.Value);
        return state;
    }

    [Fact]
    public void 預設順序就是SubChartOptions的順序()
    {
        var state = WithAll();
        Assert.Equal(ChartDisplaySettings.SubChartOptions.Select(o => o.Value), state.SubChartOrder);
        Assert.Equal(state.SubChartOrder, state.OrderedSubCharts);
        Assert.True(state.IsDefaultSubChartOrder);
        Assert.Equal(new[] { "volume" }, new ChartDisplaySettings().OrderedSubCharts);   // 預設只勾成交量，不變
    }

    [Fact]
    public void 往左拖排在目標之前_往右拖排在目標之後()
    {
        var state = new ChartDisplaySettings();
        // 預設：volume macd kd rsi inst foreign trust dealer oil sox
        Assert.True(state.MoveSubChart("rsi", "macd"));       // 往左：rsi 搬到 macd 的位置
        Assert.Equal(new[] { "volume", "rsi", "macd", "kd" }, state.SubChartOrder.Take(4));

        Assert.True(state.MoveSubChart("volume", "kd"));      // 往右：volume 排到 kd 之後
        Assert.Equal(new[] { "rsi", "macd", "kd", "volume", "inst" }, state.SubChartOrder.Take(5));
        Assert.False(state.IsDefaultSubChartOrder);
        Assert.Equal(ChartDisplaySettings.SubChartOptions.Length, state.SubChartOrder.Count);   // 不多不少
        Assert.Equal(state.SubChartOrder.Count, state.SubChartOrder.Distinct().Count());
    }

    [Fact]
    public void 顯示順序依拖曳結果_只列已勾選的_取消再勾回來維持原位()
    {
        var state = new ChartDisplaySettings();
        state.SubCharts.Add("macd");
        state.SubCharts.Add("sox");
        Assert.Equal(new[] { "volume", "macd", "sox" }, state.OrderedSubCharts);

        state.MoveSubChart("sox", "volume");                   // 費半拖到最上面
        Assert.Equal(new[] { "sox", "volume", "macd" }, state.OrderedSubCharts);

        state.SubCharts.Remove("sox");
        Assert.Equal(new[] { "volume", "macd" }, state.OrderedSubCharts);
        state.SubCharts.Add("sox");
        Assert.Equal(new[] { "sox", "volume", "macd" }, state.OrderedSubCharts);   // 勾回來還在最上面
    }

    [Theory]
    [InlineData("rsi", "rsi")]        // 拖到自己
    [InlineData("nope", "macd")]      // 不認得的代號
    [InlineData("macd", "nope")]
    public void 無效的拖曳不改變順序(string dragged, string target)
    {
        var state = new ChartDisplaySettings();
        Assert.False(state.MoveSubChart(dragged, target));
        Assert.True(state.IsDefaultSubChartOrder);
    }

    [Fact]
    public void 恢復預設順序()
    {
        var state = new ChartDisplaySettings();
        state.MoveSubChart("sox", "volume");
        state.MoveSubChart("oil", "macd");
        Assert.False(state.IsDefaultSubChartOrder);

        state.ResetSubChartOrder();
        Assert.True(state.IsDefaultSubChartOrder);
        Assert.Equal(ChartDisplaySettings.DefaultSubChartOrder, state.SubChartOrder);
    }

    [Fact]
    public void 兩份設定的順序各自獨立_預設清單不被改動()
    {
        var a = new ChartDisplaySettings();
        var b = new ChartDisplaySettings();
        a.MoveSubChart("sox", "volume");
        Assert.True(b.IsDefaultSubChartOrder);
        Assert.Equal("volume", ChartDisplaySettings.DefaultSubChartOrder[0]);
    }
}

public class TaiexAlignmentTests
{
    private static MarketIndexEntity Row(string date, double o, double h, double l, double c) =>
        new() { Code = "TWII", TradeDate = date, Open = o, High = h, Low = l, Close = c };

    private static List<PatternCandle> Candles(params string[] dates) => dates.Select(d => new PatternCandle { Date = d }).ToList();

    [Fact]
    public void 同一個交易日直接對應_不像美股往前一天_沒有資料的日子留空()
    {
        var candles = Candles("2026-11-02", "2026-11-03", "2026-11-04");
        var index = new[] { Row("2026-11-02", 100, 110, 90, 105), Row("2026-11-04", 106, 120, 100, 118) };   // 11-03 大盤沒有資料

        PatternScanService.ApplyTaiex(candles, index);

        Assert.Equal((100.0, 110.0, 90.0, 105.0), (candles[0].TwiiOpen, candles[0].TwiiHigh, candles[0].TwiiLow, candles[0].TwiiClose));
        Assert.Null(candles[1].TwiiClose);
        Assert.Equal(118.0, candles[2].TwiiClose);
    }

    [Fact]
    public void 均線用大盤自己的交易日序列算_前面不足天數為null()
    {
        // 第 1~6 天收盤 1~6：MA5 在第 5 天 = (1+2+3+4+5)/5 = 3，第 6 天 = 4；窗口只含後兩天仍取完整序列的值
        var index = Enumerable.Range(1, 6).Select(i => Row($"2026-11-0{i}", i, i, i, i)).ToList();
        var window = Candles("2026-11-05", "2026-11-06");

        PatternScanService.ApplyTaiex(window, index);

        Assert.Equal(new double?[] { 3, 4 }, window.Select(c => c.TwiiMa5));
        Assert.All(window, c => Assert.Null(c.TwiiMa10));
    }

    [Fact]
    public void 沒有加權指數資料時不改動_重新套用會清掉舊值()
    {
        var candles = Candles("2026-11-02");
        PatternScanService.ApplyTaiex(candles, Array.Empty<MarketIndexEntity>());
        Assert.Null(candles[0].TwiiClose);

        PatternScanService.ApplyTaiex(candles, new[] { Row("2026-11-02", 1, 2, 1, 2) });
        Assert.Equal(2.0, candles[0].TwiiClose);
        PatternScanService.ApplyTaiex(candles, new[] { Row("2026-11-09", 1, 2, 1, 2) });   // 換了一份不含該日的資料
        Assert.Null(candles[0].TwiiClose);
    }

    [Fact]
    public void 技術圖表資料_SetWindow會填入加權指數()
    {
        var full = new List<StockDataPoint>
        {
            new() { Date = "2026-11-02", Open = 10, High = 11, Low = 9, Close = 10, Volume = 1 },
            new() { Date = "2026-11-03", Open = 10, High = 11, Low = 9, Close = 10, Volume = 1 }
        };
        var data = StockChartService.Build(full, 0, new IndicatorSettings(), Array.Empty<InstitutionalDailyEntity>(),
            twii: new[] { Row("2026-11-03", 20000, 20100, 19900, 20050) });

        Assert.Null(data.Candles[0].TwiiClose);
        Assert.Equal(20050.0, data.Candles[1].TwiiClose);
    }
}

public class MarketIndexIncrementalSyncTests : IDisposable
{
    private readonly TempSqliteDb _db = new();
    public void Dispose() => _db.Dispose();

    private static MarketIndexEntity Row(string code, string date) =>
        new() { Code = code, TradeDate = date, Open = 1, High = 2, Low = 1, Close = 2 };

    private sealed class RecordingApi : IMarketIndexApiClient
    {
        public (string Code, DateTime From, DateTime To)? LastCall { get; private set; }
        public Task<List<MarketIndexEntity>> GetDailyAsync(string code, string symbol, DateTime from, DateTime to, CancellationToken ct = default)
        {
            LastCall = (code, from, to);
            return Task.FromResult(new List<MarketIndexEntity> { Row(code, "2026-11-27") });
        }
    }

    private async Task<(MarketIndexRepository Repo, RecordingApi Api, MarketIndexSyncService Service)> InitAsync()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        var repo = new MarketIndexRepository(_db.Configuration);
        var api = new RecordingApi();
        return (repo, api, new MarketIndexSyncService(api, repo, () => new DateTime(2026, 11, 30, 10, 0, 0)));
    }

    [Fact]
    public async Task 加權指數歷史起點是1997_07_02()
    {
        Assert.Equal(new DateTime(1997, 7, 2), MarketIndexSyncService.TwiiFirstDate);
        var (_, api, service) = await InitAsync();

        await service.SyncTwiiAsync(CancellationToken.None);

        Assert.Equal(("TWII", new DateTime(1997, 7, 2), new DateTime(2026, 11, 30)), api.LastCall);   // 沒有資料：從頭全部下載
    }

    [Fact]
    public async Task 只有2020年起的資料_歷史不夠早_再同步會補到1997年()
    {
        var (repo, api, service) = await InitAsync();
        await repo.UpsertAsync(new[] { Row("TWII", "2020-01-02"), Row("TWII", "2026-11-20") });

        await service.SyncTwiiAsync(CancellationToken.None);

        Assert.Equal(new DateTime(1997, 7, 2), api.LastCall!.Value.From);   // 最早是 2020：補歷史
    }

    [Fact]
    public async Task 歷史已完整_之後只補最後一筆往前30天()
    {
        var (repo, api, service) = await InitAsync();
        await repo.UpsertAsync(new[] { Row("TWII", "1997-07-02"), Row("TWII", "2026-11-20") });

        await service.SyncTwiiAsync(CancellationToken.None);

        Assert.Equal(new DateTime(2026, 10, 21), api.LastCall!.Value.From);   // 11-20 往前 30 天
    }

    [Fact]
    public async Task 費半同理_起點2020年第一個交易日在起點後10天內就視為完整()
    {
        var (repo, api, service) = await InitAsync();
        await repo.UpsertAsync(new[] { Row("SOX", "2020-01-02"), Row("SOX", "2026-11-25") });

        await service.SyncSoxAsync(CancellationToken.None);

        Assert.Equal(("SOX", new DateTime(2026, 10, 26)), (api.LastCall!.Value.Code, api.LastCall.Value.From));
    }

    [Fact]
    public async Task 最後一筆很舊_往前30天不會早於起點()
    {
        var (repo, api, service) = await InitAsync();
        await repo.UpsertAsync(new[] { Row("TWII", "1997-07-02"), Row("TWII", "1997-07-10") });

        await service.SyncTwiiAsync(CancellationToken.None);

        Assert.Equal(new DateTime(1997, 7, 2), api.LastCall!.Value.From);
    }
}
