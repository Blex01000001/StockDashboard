using StockDashboard.Models;
using StockDashboard.Models.Entities;
using StockDashboard.Models.Patterns;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services;
using StockDashboard.Services.Patterns;

namespace StockDashboard.Tests;

/// <summary>PatternScanService.ScanAsync、StockChartService.LoadAsync 的整體流程 (用假的 Repository)</summary>
internal static class FakeRepos
{
    // 每筆日期 = 2026-01-01 起算。dojiDays 之外都是十字線；engulfAt 的前一根黑 K、該根紅 K 吞沒 → 看漲吞沒成立於 engulfAt
    public static List<StockDataPoint> Series(int count, params int[] engulfAt)
    {
        var list = Enumerable.Range(0, count).Select(i => new StockDataPoint
        {
            Date = new DateTime(2026, 1, 1).AddDays(i).ToString("yyyy-MM-dd"),
            Open = 100, High = 100, Low = 100, Close = 100, Volume = 1000
        }).ToList();
        foreach (int i in engulfAt)
        {
            list[i - 1] = new StockDataPoint { Date = list[i - 1].Date, Open = 100, Close = 98, High = 100, Low = 98, Volume = 1000 };
            list[i] = new StockDataPoint { Date = list[i].Date, Open = 97, Close = 101, High = 101, Low = 97, Volume = 1000 };
        }
        return list;
    }

    public sealed class Price(Dictionary<string, List<StockDataPoint>> data) : IStockPriceRepository
    {
        public Task<IEnumerable<StockDataPoint>> GetAllCandlesAsync(string stockId) =>
            Task.FromResult<IEnumerable<StockDataPoint>>(data.TryGetValue(stockId, out var l) ? l : new List<StockDataPoint>());
        public Task<IEnumerable<StockDailyPriceEntity>> GetHistoricalPricesAsync(string stockId, string startDate, string endDate) => throw new NotSupportedException();
        public Task<IEnumerable<StockDailyPriceEntity>> GetMultipleHistoricalPricesAsync(IEnumerable<string> stockIds, string startDate, string endDate) => throw new NotSupportedException();
        public Task<int> UpsertPricesAsync(IEnumerable<StockDailyPriceEntity> prices) => throw new NotSupportedException();
    }

    public sealed class Name(Dictionary<string, string> names, bool fail = false) : IStockNameRepository
    {
        public Task<Dictionary<string, string>> GetStockNamesAsync(IEnumerable<string> stockIds) =>
            fail ? throw new InvalidOperationException("no such table") : Task.FromResult(names.Where(kv => stockIds.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value));
        public Task<string?> GetStockNameAsync(string stockId) =>
            fail ? throw new InvalidOperationException("no such table") : Task.FromResult(names.GetValueOrDefault(stockId));
        public Task<IEnumerable<StockNameEntity>> GetAllStocksAsync() => throw new NotSupportedException();
        public Task<StockNameSummary> GetSummaryAsync() => throw new NotSupportedException();
        public Task<int> UpsertStocksAsync(IEnumerable<StockNameEntity> stocks) => throw new NotSupportedException();
    }

    public sealed class Inst(bool fail = false) : IInstitutionalRepository
    {
        public Task<List<MarketForeignNet>> GetMarketForeignNetAsync(string fromDate, string toDate, int minStocks) => Task.FromResult(new List<MarketForeignNet>());
        public Task<IEnumerable<InstitutionalDailyEntity>> GetByStockAsync(string stockId) =>
            fail ? throw new InvalidOperationException("no such table")
                 : Task.FromResult<IEnumerable<InstitutionalDailyEntity>>(new[] { new InstitutionalDailyEntity { StockId = stockId, TradeDate = "2026-01-12", TotalNet = 7 } });
        public Task<int> UpsertTradingAsync(IEnumerable<InstitutionalDailyEntity> rows) => throw new NotSupportedException();
        public Task<int> UpsertHoldingAsync(IEnumerable<InstitutionalDailyEntity> rows) => throw new NotSupportedException();
        public Task LogCheckAsync(string tradeDate, string source, bool hasData, DateTime checkedAt) => throw new NotSupportedException();
        public Task<Dictionary<string, (bool HasData, DateTime CheckedAt)>> GetCheckedDatesAsync(string source) => throw new NotSupportedException();
        public Task LogFinMindSyncAsync(string stockId, string dataset, string lastDate, DateTime checkedAt) => throw new NotSupportedException();
        public Task<Dictionary<string, string>> GetFinMindSyncedAsync(string dataset) => throw new NotSupportedException();
        public Task<(string? FirstDate, string? LastDate, int Days)> GetSummaryAsync() => throw new NotSupportedException();
    }

    public sealed class Oil(bool fail = false) : IOilPriceRepository
    {
        public Task<IEnumerable<OilPriceEntity>> GetAllAsync(string code) =>
            fail ? throw new InvalidOperationException("no such table") : Task.FromResult<IEnumerable<OilPriceEntity>>(new List<OilPriceEntity>());
        public Task<int> UpsertAsync(IEnumerable<OilPriceEntity> rows) => throw new NotSupportedException();
        public Task<(string? FirstDate, string? LastDate, int Days)> GetSummaryAsync(string code) => throw new NotSupportedException();
    }

    public sealed class Actions(List<StockCorporateActionEntity>? rows = null) : IStockCorporateActionRepository
    {
        public Task<IEnumerable<StockCorporateActionEntity>> GetByStockIdAsync(string stockId) =>
            Task.FromResult<IEnumerable<StockCorporateActionEntity>>((rows ?? new()).Where(a => a.StockId == stockId).ToList());
        public Task<int> UpsertAsync(IEnumerable<StockCorporateActionEntity> r) => throw new NotSupportedException();
        public Task<(int Stocks, int Events)> GetSummaryAsync() => throw new NotSupportedException();
    }

    public sealed class Market(bool fail = false) : IMarketIndexRepository
    {
        public Task<IEnumerable<MarketIndexEntity>> GetAllAsync(string code) =>
            fail ? throw new InvalidOperationException("no such table") : Task.FromResult<IEnumerable<MarketIndexEntity>>(new List<MarketIndexEntity>());
        public Task<int> UpsertAsync(IEnumerable<MarketIndexEntity> rows) => throw new NotSupportedException();
        public Task<(string? FirstDate, string? LastDate, int Days)> GetSummaryAsync(string code) => throw new NotSupportedException();
    }
}

public class PatternScanServiceFlowTests
{
    private static PatternScanService Create(Dictionary<string, List<StockDataPoint>> prices, bool failNames = false, bool failExtras = false, List<StockCorporateActionEntity>? actions = null) =>
        new(new FakeRepos.Price(prices), new FakeRepos.Name(new() { ["A"] = "甲公司", ["B"] = "乙公司" }, failNames),
            new FakeRepos.Inst(failExtras), new FakeRepos.Oil(failExtras), new FakeRepos.Market(failExtras), new FakeRepos.Actions(actions));

    private static readonly BullishEngulfingPattern Pattern = new();
    private static PatternParameterValues Values() => K.NoTrend(Pattern);

    private static Dictionary<string, List<StockDataPoint>> Data() => new()
    {
        ["A"] = FakeRepos.Series(40, 1, 11),
        ["B"] = FakeRepos.Series(40, 11),
        ["C"] = FakeRepos.Series(40),     // 有資料但沒有型態
    };

    [Fact]
    public async Task 掃描_新日期在前_同日依代號_無資料與無型態分開處理()
    {
        var result = await Create(Data()).ScanAsync(new[] { "A", "B", "C", "9999" }, Pattern, Values());

        Assert.Equal(new[] { ("2026-01-12", "A"), ("2026-01-12", "B"), ("2026-01-02", "A") },
            result.Matches.Select(m => (m.SignalDate, m.StockId)));
        Assert.Equal(new[] { "9999" }, result.StocksWithoutData);
        Assert.Equal(new[] { "A", "B" }, result.FullCandles.Keys.OrderBy(k => k));   // 沒有型態的 C 不保留完整日線
        Assert.Equal(("甲公司", "乙公司"), (result.Matches[0].StockName, result.Matches[1].StockName));
        Assert.True(result.IsBullish);
        Assert.Equal(3, result.WinRates.Count);       // 預設觀察天數 5／10／20
    }

    [Fact]
    public async Task 掃描_重複代號只算一次()
    {
        var result = await Create(Data()).ScanAsync(new[] { "B", "B" }, Pattern, Values());
        Assert.Single(result.Matches);
    }

    [Fact]
    public async Task 掃描_名稱與附加資料查詢失敗_不影響結果()
    {
        var result = await Create(Data(), failNames: true, failExtras: true).ScanAsync(new[] { "A" }, Pattern, Values());

        Assert.Equal(2, result.Matches.Count);
        Assert.All(result.Matches, m => Assert.Null(m.StockName));
        Assert.All(result.Matches.SelectMany(m => m.Candles), c => Assert.Null(c.TotalNet));   // 三大法人讀不到 → 留空
    }

    [Fact]
    public async Task 掃描_三大法人依日期填入小卡()
    {
        var result = await Create(Data()).ScanAsync(new[] { "B" }, Pattern, Values());
        var signalCandle = result.Matches[0].Candles.Single(c => c.Date == "2026-01-12");
        Assert.Equal(7, signalCandle.TotalNet);
    }

    // 2026-01-12 除權息，參考價只有前收盤的一半：之前的價格減半，原本 01-12 的吞沒 (開 97 收 101) 就不再吞沒前一天的黑 K
    private static List<StockCorporateActionEntity> HalfAction(string stockId) =>
        new() { new StockCorporateActionEntity { StockId = stockId, ExDate = "2026-01-12", PreClose = 100, RefPrice = 50 } };

    [Fact]
    public async Task 掃描_還原股價開關_只有adjusted時用還原後的價格判斷()
    {
        var service = Create(Data(), actions: HalfAction("B"));

        var raw = await service.ScanAsync(new[] { "B" }, Pattern, Values());
        var adjusted = await service.ScanAsync(new[] { "B" }, Pattern, Values(), adjusted: true);

        Assert.False(raw.Adjusted);
        Assert.Single(raw.Matches);
        Assert.True(adjusted.Adjusted);
        Assert.Empty(adjusted.Matches);                       // 還原後型態不成立
    }

    [Fact]
    public async Task 掃描_還原股價_沒有除權息事件的股票結果不變()
    {
        var service = Create(Data(), actions: HalfAction("B"));

        var raw = await service.ScanAsync(new[] { "A" }, Pattern, Values());
        var adjusted = await service.ScanAsync(new[] { "A" }, Pattern, Values(), adjusted: true);

        Assert.Equal(raw.Matches.Select(m => m.SignalDate), adjusted.Matches.Select(m => m.SignalDate));
        Assert.Equal(raw.Matches[0].Candles.Select(c => c.Close), adjusted.Matches[0].Candles.Select(c => c.Close));
    }

    [Fact]
    public async Task 掃描_自訂觀察天數與小卡範圍()
    {
        var result = await Create(Data()).ScanAsync(new[] { "A" }, Pattern, Values(), daysBefore: 3, daysAfter: 5, horizons: new[] { 2, 2, 0 });

        Assert.Equal(new[] { 2 }, result.Horizons);                     // 去除重複與非正數
        Assert.Equal((3, 5), (result.DaysBefore, result.DaysAfter));
        var first = result.Matches.Last();                              // 2026-01-02 (index 1)：前面只有 1 根
        Assert.Equal(1, first.SignalIndex);
        Assert.Equal(7, first.Candles.Count);                           // index 0..6
    }
}

public class StockChartServiceLoadTests
{
    private static StockChartService Create(Dictionary<string, List<StockDataPoint>> prices, bool failNames = false, bool failExtras = false, List<StockCorporateActionEntity>? actions = null) =>
        new(new FakeRepos.Price(prices), new FakeRepos.Name(new() { ["A"] = "甲公司" }, failNames),
            new FakeRepos.Inst(failExtras), new FakeRepos.Oil(failExtras), new FakeRepos.Market(failExtras), new FakeRepos.Actions(actions));

    [Fact]
    public async Task 查無日線回傳Null()
    {
        Assert.Null(await Create(new()).LoadAsync("9999", 120, new IndicatorSettings()));
    }

    [Fact]
    public async Task 載入_標題含名稱_只取最近N根_並填入三大法人()
    {
        var data = await Create(new() { ["A"] = FakeRepos.Series(40, 11) }).LoadAsync("A", 15, new IndicatorSettings());

        Assert.NotNull(data);
        Assert.Equal("A 甲公司", data!.Label);
        Assert.Equal((25, 15, 40), (data.WindowStart, data.Candles.Count, data.FullCandles.Count));
        Assert.Equal("2026-01-26", data.Candles[0].Date);                 // 最近 15 根從 index 25 開始
        Assert.DoesNotContain(data.Candles, c => c.TotalNet != null);     // 假的三大法人資料在 01-12，不在這個範圍內

        var all = await Create(new() { ["A"] = FakeRepos.Series(40, 11) }).LoadAsync("A", 0, new IndicatorSettings());
        Assert.Equal(7, all!.Candles.Single(c => c.Date == "2026-01-12").TotalNet);
    }

    [Fact]
    public async Task 載入_還原股價_標題標示且事件日之前的價格調整()
    {
        var actions = new List<StockCorporateActionEntity> { new() { StockId = "A", ExDate = "2026-01-12", PreClose = 100, RefPrice = 50 } };
        var prices = new Dictionary<string, List<StockDataPoint>> { ["A"] = FakeRepos.Series(40) };

        var raw = await Create(prices, actions: actions).LoadAsync("A", 0, new IndicatorSettings());
        var adj = await Create(prices, actions: actions).LoadAsync("A", 0, new IndicatorSettings(), adjusted: true);

        Assert.False(raw!.Adjusted);
        Assert.Equal("A 甲公司", raw.Label);
        Assert.Equal(100.0, raw.FullCandles[0].Close);
        Assert.True(adj!.Adjusted);
        Assert.Equal("A 甲公司（還原）", adj.Label);
        Assert.Equal(50.0, adj.FullCandles[0].Close);           // 事件日之前減半
        Assert.Equal(100.0, adj.FullCandles[^1].Close);         // 事件日之後不變
    }

    [Fact]
    public async Task 名稱查不到或附加資料失敗_仍可載入_標題只有代號()
    {
        var data = await Create(new() { ["A"] = FakeRepos.Series(40) }, failNames: true, failExtras: true).LoadAsync("A", 0, new IndicatorSettings());

        Assert.NotNull(data);
        Assert.Equal("A", data!.Label);
        Assert.Equal(40, data.Candles.Count);
        Assert.Empty(data.Institutional);
    }
}

public class VolumeRangeFilterTests
{
    private static readonly BullishEngulfingPattern Pattern = new();
    private static PatternParameterValues Values() => K.NoTrend(Pattern);

    // 兩個型態成立日：index 11 (當天成交 2,000 張) 與 index 21 (500 張)；其餘每天 1 張
    private static List<StockDataPoint> TwoSignals()
    {
        var list = FakeRepos.Series(40, 11, 21);
        list[11].Volume = 2_000_000;
        list[21].Volume = 500_000;
        return list;
    }

    [Fact]
    public void 成交量判斷_單位是張_1張等於1000股_下限含等於_不限為null()
    {
        var candle = new StockDataPoint { Volume = 1_000_000 };   // 1,000 張

        Assert.True(PatternScanService.PassesVolume(candle, null));
        Assert.True(PatternScanService.PassesVolume(candle, 1000));    // 剛好等於下限：算符合
        Assert.False(PatternScanService.PassesVolume(candle, 1001));
        Assert.False(PatternScanService.PassesVolume(new StockDataPoint { Volume = 0 }, 1));
    }

    [Theory]
    [InlineData(null, 2, 0)]     // 不限：兩個都留
    [InlineData(500L, 2, 0)]     // 500 張：剛好等於，兩個都留
    [InlineData(1000L, 1, 1)]    // 1,000 張：只剩當天 2,000 張的
    [InlineData(2000L, 1, 1)]
    [InlineData(2001L, 0, 2)]
    public void 找型態_只留當天成交量達下限的_並回報排除筆數(long? minLots, int expectedMatches, int expectedExcluded)
    {
        int excluded = -1;

        var matches = PatternScanService.FindMatches("A", TwoSignals(), Pattern, Values(), 5, 20, minVolumeLots: minLots, onExcludedByVolume: n => excluded = n);

        Assert.Equal(expectedMatches, matches.Count);
        Assert.Equal(expectedExcluded, excluded);
        if (expectedMatches == 1) Assert.Equal("2026-01-12", matches[0].SignalDate);   // index 11 = 2026-01-12
    }

    [Fact]
    public async Task 掃描_排除筆數跨股票加總_勝率只算留下來的_結果記錄下限()
    {
        var prices = new Dictionary<string, List<StockDataPoint>> { ["A"] = TwoSignals(), ["B"] = TwoSignals(), ["C"] = FakeRepos.Series(40, 11) };
        var service = new PatternScanService(new FakeRepos.Price(prices), new FakeRepos.Name(new()), new FakeRepos.Inst(), new FakeRepos.Oil(), new FakeRepos.Market(), new FakeRepos.Actions());

        var unlimited = await service.ScanAsync(new[] { "A", "B", "C" }, Pattern, Values());
        var limited = await service.ScanAsync(new[] { "A", "B", "C" }, Pattern, Values(), minVolumeLots: 1000);

        Assert.Equal((5, 0, (long?)null), (unlimited.Matches.Count, unlimited.ExcludedByVolume, unlimited.MinVolumeLots));   // A、B 各 2 筆 + C 1 筆
        // A、B 各剩 1 筆 (另 1 筆 500 張被排除)；C 的型態成立日只有 1 張 → 整筆排除
        Assert.Equal(2, limited.Matches.Count);
        Assert.Equal((3, 1000L), (limited.ExcludedByVolume, limited.MinVolumeLots));
        Assert.All(limited.Matches, m => Assert.Equal("2026-01-12", m.SignalDate));
        Assert.Equal(limited.Matches.Count, limited.WinRates[0].Total + limited.Matches.Count(m => m.ReturnAfter(limited.WinRates[0].Days) == null));   // 勝率分母 = 留下來的筆數 (扣掉資料不足的)
    }
}

/// <summary>自訂範圍 (型態成立日的日期範圍) 與掃描多型態 (多個型態合併、勝率依每筆方向)</summary>
public class AllPatternsAndDateRangeTests
{
    private static readonly BullishEngulfingPattern Engulfing = new();
    private static readonly ThreeBlackCrowsPattern Crows = new();

    private static PatternScanService Create(Dictionary<string, List<StockDataPoint>> prices) =>
        new(new FakeRepos.Price(prices), new FakeRepos.Name(new()), new FakeRepos.Inst(), new FakeRepos.Oil(), new FakeRepos.Market(), new FakeRepos.Actions());

    [Theory]
    [InlineData(null, null, true, true)]
    [InlineData("2026-01-12", "2026-01-22", true, true)]     // 含頭尾
    [InlineData("2026-01-13", null, false, true)]
    [InlineData(null, "2026-01-21", true, false)]
    [InlineData("", "", true, true)]                          // 空白 = 不限
    [InlineData("2026-02-01", null, false, false)]
    public void 自訂範圍_型態成立日含頭尾_空白為不限(string? from, string? to, bool first, bool second)
    {
        var matches = PatternScanService.FindMatches("A", FakeRepos.Series(40, 11, 21), Engulfing, K.NoTrend(Engulfing), 5, 20, dateFrom: from, dateTo: to);

        Assert.Equal(first, matches.Any(m => m.SignalDate == "2026-01-12"));   // index 11
        Assert.Equal(second, matches.Any(m => m.SignalDate == "2026-01-22"));  // index 21
    }

    [Fact]
    public async Task 掃描_自訂範圍只留成立日在範圍內的_範圍之前的資料仍用來判斷型態_結果記錄範圍()
    {
        var service = Create(new() { ["A"] = FakeRepos.Series(40, 1, 11) });

        var result = await service.ScanAsync(new[] { "A" }, Engulfing, K.NoTrend(Engulfing), dateFrom: "2026-01-05");

        Assert.Equal(new[] { "2026-01-12" }, result.Matches.Select(m => m.SignalDate));
        Assert.Equal(("2026-01-05", (string?)null), (result.DateFrom, result.DateTo));
    }

    [Theory]
    [InlineData(null, 2)]
    [InlineData(40, 2)]
    [InlineData(19, 1)]    // 最近 19 根 = index 21..39：只剩 index 21
    [InlineData(5, 0)]
    public void 近N日_只留最後N個交易日內成立的型態(int? recentDays, int expected)
    {
        var matches = PatternScanService.FindMatches("A", FakeRepos.Series(40, 11, 21), Engulfing, K.NoTrend(Engulfing), 5, 20, recentDays: recentDays);

        Assert.Equal(expected, matches.Count);
        if (recentDays == 19) Assert.Equal("2026-01-22", matches[0].SignalDate);
    }

    [Fact]
    public async Task 掃描多型態_多個型態合併_每筆記錄自己的型態與方向()
    {
        var crows = Crows.BuildExample(PatternParameterValues.FromDefaults(Crows.Parameters));
        var prices = new Dictionary<string, List<StockDataPoint>> { ["A"] = FakeRepos.Series(40, 11), ["B"] = crows.Candles.ToList() };
        var service = Create(prices);

        var result = await service.ScanManyAsync(new[] { "A", "B" },
            new (ICandlePattern, PatternParameterValues)[] { (Engulfing, K.NoTrend(Engulfing)), (Crows, PatternParameterValues.FromDefaults(Crows.Parameters)) });

        Assert.True(result.IsAllPatterns);
        Assert.Equal("多型態", result.PatternName);
        var bull = Assert.Single(result.Matches, m => m.IsBullish);
        Assert.Equal(("A", Engulfing.Key, Engulfing.Name), (bull.StockId, bull.PatternKey, bull.PatternName));
        Assert.Contains(result.Matches, m => !m.IsBullish && m.StockId == "B" && m.PatternKey == Crows.Key && m.PatternName == "黑三兵");
    }

    [Fact]
    public async Task 掃描單一型態_不算多型態_每筆也帶型態資訊()
    {
        var result = await Create(new() { ["A"] = FakeRepos.Series(40, 11) }).ScanAsync(new[] { "A" }, Engulfing, K.NoTrend(Engulfing));

        Assert.False(result.IsAllPatterns);
        Assert.Equal(Engulfing.Name, result.PatternName);
        var m = Assert.Single(result.Matches);
        Assert.Equal((Engulfing.Key, true), (m.PatternKey, m.IsBullish));
    }

    [Fact]
    public void 多空混合的勝率_每筆依自己的方向判斷_看多漲算勝_看空跌算勝()
    {
        PatternMatch M(bool bull, double r) => new() { IsBullish = bull, Returns = new() { [5] = r } };
        // 多頭 +1 勝、多頭 -2 輸、空頭 -3 勝、空頭 +4 輸、空頭 0 輸 (剛好 0 算輸)
        var rates = PatternScanService.ComputeWinRatesPerMatch(new[] { M(true, 1), M(true, -2), M(false, -3), M(false, 4), M(false, 0) }, new[] { 5 });

        var rate = Assert.Single(rates);
        Assert.Equal((5, 2, 5), (rate.Days, rate.Wins, rate.Total));
    }

    [Fact]
    public void 多空混合的勝率_資料不足的不計入分母()
    {
        var matches = new[] { new PatternMatch { IsBullish = true, Returns = new() { [5] = null } }, new PatternMatch { IsBullish = false, Returns = new() { [5] = -1 } } };

        var rate = Assert.Single(PatternScanService.ComputeWinRatesPerMatch(matches, new[] { 5 }));

        Assert.Equal((1, 1), (rate.Wins, rate.Total));
    }
}

/// <summary>技術條件 (均線多頭排列、RSI 範圍、MACD 柱狀圖、KD 黃金交叉)：依型態成立當天的指標值過濾</summary>
public class TechnicalConditionsTests
{
    private static List<StockDataPoint> Candles(IEnumerable<double> closes) =>
        closes.Select((c, i) => new StockDataPoint
        {
            Date = new DateTime(2026, 1, 1).AddDays(i).ToString("yyyy-MM-dd"), Open = c, High = c + 1, Low = c - 1, Close = c, Volume = 1000
        }).ToList();

    private static IEnumerable<double> Rising(int n) => Enumerable.Range(0, n).Select(i => 100.0 + i);
    private static IEnumerable<double> Falling(int n) => Enumerable.Range(0, n).Select(i => 300.0 - i);
    // 先跌後漲再跌：會出現 MACD 由負轉正與 KD 黃金交叉
    private static IEnumerable<double> Wave() =>
        Enumerable.Range(0, 60).Select(i => 200.0 - i).Concat(Enumerable.Range(0, 60).Select(i => 141.0 + i)).Concat(Enumerable.Range(0, 40).Select(i => 200.0 - i));

    private static readonly IndicatorSettings Settings = new();

    [Fact]
    public void 沒有條件時不過濾()
    {
        var c = new TechnicalConditions();

        Assert.True(c.IsEmpty);
        Assert.Null(c.BuildFilter(Candles(Rising(100)), Settings));
        Assert.Equal(string.Empty, c.Describe());
        Assert.True(new TechnicalConditions { MaOrder = new[] { 5 } }.IsEmpty);   // 只有一條均線無法排列
    }

    [Fact]
    public void 均線多頭排列_短均線嚴格大於長均線_暖機期不足視為不符合()
    {
        var up = new TechnicalConditions { MaOrder = new[] { 5, 20, 60 } }.BuildFilter(Candles(Rising(100)), Settings)!;
        var down = new TechnicalConditions { MaOrder = new[] { 5, 20, 60 } }.BuildFilter(Candles(Falling(100)), Settings)!;

        Assert.True(up(99));
        Assert.False(up(30));      // MA60 還沒有值
        Assert.False(down(99));
        Assert.False(new TechnicalConditions { MaOrder = new[] { 5, 20 } }.BuildFilter(Candles(Enumerable.Repeat(100.0, 50)), Settings)!(49));   // 持平：不是嚴格大於
    }

    [Theory]
    [InlineData(30.0, 70.0)]
    [InlineData(70.0, null)]
    [InlineData(null, 30.0)]
    public void RSI範圍_含邊界_沒有值不符合(double? min, double? max)
    {
        var candles = Candles(Wave());
        var rsi = TechnicalIndicators.Rsi(candles.Select(c => c.Close).ToList(), Settings.RsiSlow);
        var filter = new TechnicalConditions { RsiMin = min, RsiMax = max }.BuildFilter(candles, Settings)!;

        for (int i = 0; i < candles.Count; i++)
            Assert.Equal(rsi[i] is double v && (min == null || v >= min) && (max == null || v <= max), filter(i));
        Assert.Contains(Enumerable.Range(0, candles.Count), i => filter(i));
    }

    [Fact]
    public void RSI範圍_剛好等於邊界算符合()
    {
        var candles = Candles(Wave());
        var rsi = TechnicalIndicators.Rsi(candles.Select(c => c.Close).ToList(), Settings.RsiSlow);
        int i = Array.FindIndex(rsi, v => v != null);

        Assert.True(new TechnicalConditions { RsiMin = rsi[i], RsiMax = rsi[i] }.BuildFilter(candles, Settings)!(i));
    }

    [Fact]
    public void MACD柱狀圖_正值負值由負轉正()
    {
        var candles = Candles(Wave());
        var osc = TechnicalIndicators.Macd(candles.Select(c => c.Close).ToList(), 12, 26, 9).Histogram;
        var pos = new TechnicalConditions { Macd = MacdCondition.Positive }.BuildFilter(candles, Settings)!;
        var neg = new TechnicalConditions { Macd = MacdCondition.Negative }.BuildFilter(candles, Settings)!;
        var cross = new TechnicalConditions { Macd = MacdCondition.CrossUp }.BuildFilter(candles, Settings)!;

        for (int i = 0; i < candles.Count; i++)
        {
            Assert.Equal(osc[i] is double a && a > 0, pos(i));
            Assert.Equal(osc[i] is double b && b < 0, neg(i));
            Assert.Equal(i > 0 && osc[i] is double n && osc[i - 1] is double p && p <= 0 && n > 0, cross(i));
        }
        Assert.Contains(Enumerable.Range(0, candles.Count), i => cross(i));   // 這組資料真的有由負轉正
        Assert.Contains(Enumerable.Range(0, candles.Count), i => pos(i));
        Assert.Contains(Enumerable.Range(0, candles.Count), i => neg(i));
    }

    [Fact]
    public void KD黃金交叉_近N天內含當天發生過_1天只看當天()
    {
        var candles = Candles(Wave());
        var (k, d) = TechnicalIndicators.Kd(candles.Select(c => c.High).ToList(), candles.Select(c => c.Low).ToList(), candles.Select(c => c.Close).ToList(), 9, 3, 3);
        bool Cross(int t) => t > 0 && k[t] is double kn && d[t] is double dn && k[t - 1] is double kp && d[t - 1] is double dp && kp <= dp && kn > dn;
        var today = new TechnicalConditions { KdCrossDays = 1 }.BuildFilter(candles, Settings)!;
        var recent3 = new TechnicalConditions { KdCrossDays = 3 }.BuildFilter(candles, Settings)!;
        var recent5 = new TechnicalConditions { KdCrossDays = 5 }.BuildFilter(candles, Settings)!;

        for (int i = 0; i < candles.Count; i++)
        {
            Assert.Equal(Cross(i), today(i));
            Assert.Equal(Enumerable.Range(Math.Max(1, i - 2), i - Math.Max(1, i - 2) + 1).Any(Cross), recent3(i));
            Assert.Equal(Enumerable.Range(Math.Max(1, i - 4), i - Math.Max(1, i - 4) + 1).Any(Cross), recent5(i));
        }
        int cross = Enumerable.Range(1, candles.Count - 1).First(Cross);
        Assert.False(today(cross + 1));
        Assert.True(recent3(cross + 2));    // 前 2 天交叉：近 3 天內
        Assert.False(recent3(cross + 3));
        Assert.True(recent5(cross + 4));
    }

    [Fact]
    public void 多個條件要同時符合_並產生摘要文字()
    {
        var c = new TechnicalConditions { MaOrder = new[] { 5, 20, 60 }, RsiMin = 30, RsiMax = 70, Macd = MacdCondition.Positive, KdCrossDays = 3 };

        Assert.Equal("均線 5>20>60、RSI 30~70、MACD 正值、KD 近 3 天黃金交叉", c.Describe());
        // 一路上漲 RSI 超過 70 → 不符合
        Assert.False(c.BuildFilter(Candles(Rising(100)), Settings)!(99));
    }

    [Fact]
    public void 找型態_技術條件不符的被排除_並回報筆數()
    {
        var pattern = new BullishEngulfingPattern();
        var candles = FakeRepos.Series(40, 11, 21);
        int excluded = -1;

        var matches = PatternScanService.FindMatches("A", candles, pattern, K.NoTrend(pattern), 5, 20,
            technicalFilter: i => i == 21, onExcludedByTechnical: n => excluded = n);

        Assert.Equal("2026-01-22", Assert.Single(matches).SignalDate);
        Assert.Equal(1, excluded);
    }

    [Fact]
    public async Task 掃描_技術條件過濾後結果記錄摘要與排除筆數()
    {
        var pattern = new BullishEngulfingPattern();
        var prices = new Dictionary<string, List<StockDataPoint>> { ["A"] = FakeRepos.Series(40, 11, 21) };
        var service = new PatternScanService(new FakeRepos.Price(prices), new FakeRepos.Name(new()), new FakeRepos.Inst(), new FakeRepos.Oil(), new FakeRepos.Market(), new FakeRepos.Actions());

        var plain = await service.ScanAsync(new[] { "A" }, pattern, K.NoTrend(pattern));
        var filtered = await service.ScanAsync(new[] { "A" }, pattern, K.NoTrend(pattern), technical: new TechnicalConditions { Macd = MacdCondition.Positive });

        Assert.Equal((2, 0, ""), (plain.Matches.Count, plain.ExcludedByTechnical, plain.TechnicalText));
        Assert.Equal("MACD 正值", filtered.TechnicalText);
        Assert.Equal(2, filtered.Matches.Count + filtered.ExcludedByTechnical);   // 每個型態成立日不是留下就是被排除
    }
}

/// <summary>型態強度 (每個型態自己定義的 0 ~ 1 分數) 與突破條件 (前 N 日盤中高低價)</summary>
public class StrengthAndBreakoutTests
{
    private static readonly BullishEngulfingPattern Engulfing = new();

    [Theory]
    [MemberData(nameof(PatternExampleTests.Patterns), MemberType = typeof(PatternExampleTests))]
    public void 範例的強度介於0到1(ICandlePattern pattern)
    {
        var values = PatternParameterValues.FromDefaults(pattern.Parameters);
        var example = pattern.BuildExample(values);

        double strength = pattern.Strength(example.Candles, example.SignalIndex, values);

        Assert.InRange(strength, 0, 1);
        Assert.True(strength > 0);
    }

    [Fact]
    public void 看漲吞沒_實體倍數越大_收得越高_影線越短_強度越高()
    {
        var weak = new List<StockDataPoint> { K.Bar(100, 98), K.Bar(97.5, 100.1, high: 103, low: 97) };      // 實體 2.6 倍、上影線長
        var strong = new List<StockDataPoint> { K.Bar(100, 98), K.Bar(97, 104, high: 104.1, low: 96.9) };    // 實體 3.5 倍、影線極短
        var values = K.NoTrend(Engulfing);

        Assert.True(Engulfing.IsMatch(weak, 1, values));
        Assert.True(Engulfing.IsMatch(strong, 1, values));
        Assert.True(Engulfing.Strength(strong, 1, values) > Engulfing.Strength(weak, 1, values));
        Assert.InRange(Engulfing.Strength(strong, 1, values), 0.9, 1);
    }

    [Fact]
    public void 晨星_收復越多_星線越小_強度越高()
    {
        var star = new MorningStarPattern();
        var values = K.NoTrend(star);
        var weak = new List<StockDataPoint> { K.Bar(100, 96), K.Bar(95.5, 94.5, high: 96, low: 94.2), K.Bar(94.5, 98.1) };         // 星線實體 0.25 倍、收復 52%
        var strong = new List<StockDataPoint> { K.Bar(100, 96), K.Bar(95, 94.9, high: 95.1, low: 94.8), K.Bar(95, 101) };          // 收復 125%、星線幾乎沒有實體

        Assert.True(star.IsMatch(weak, 2, values));
        Assert.True(star.IsMatch(strong, 2, values));
        Assert.True(star.Strength(strong, 2, values) > star.Strength(weak, 2, values));
    }

    [Fact]
    public void 找型態_強度低於下限的被排除並回報筆數_每筆帶強度()
    {
        var candles = FakeRepos.Series(40, 11, 21);
        int excluded = -1;

        var all = PatternScanService.FindMatches("A", candles, Engulfing, K.NoTrend(Engulfing), 5, 20);
        var none = PatternScanService.FindMatches("A", candles, Engulfing, K.NoTrend(Engulfing), 5, 20, minStrength: 1.01, onExcludedByStrength: n => excluded = n);

        Assert.Equal(2, all.Count);
        Assert.All(all, m => Assert.InRange(m.Strength, 0, 1));
        Assert.Empty(none);
        Assert.Equal(2, excluded);
    }

    [Theory]
    [InlineData(0, true)]     // 不限
    [InlineData(5, true)]
    [InlineData(10, false)]   // 前 10 日最高價 120 > 收盤 110
    [InlineData(20, false)]   // 不足 20 根
    public void 突破條件_看多要收盤高於前N日盤中最高價(int days, bool expected)
    {
        var candles = Enumerable.Range(0, 15).Select(i => K.Bar(100, 100, high: i == 8 ? 120 : 101, low: 99)).ToList();
        candles[14] = K.Bar(100, 110, high: 110, low: 100);

        Assert.Equal(expected, PatternScanService.PassesBreakout(candles, 14, days, bullish: true));
    }

    [Fact]
    public void 突破條件_看空要收盤低於前N日盤中最低價_等於不算_當天不納入比較()
    {
        var candles = Enumerable.Range(0, 10).Select(i => K.Bar(100, 100, high: 101, low: 95)).ToList();
        candles.Add(K.Bar(96, 94, high: 96, low: 90));    // 收盤 94 < 前 5 日最低 95
        candles.Add(K.Bar(96, 95, high: 96, low: 95));    // 收盤 95 = 前 5 日最低 95：不算 (當天 94 的最低 90 也在前 N 日內，這裡 index 11 的前 5 日包含 index 10 的低 90)

        Assert.True(PatternScanService.PassesBreakout(candles, 10, 5, bullish: false));
        Assert.False(PatternScanService.PassesBreakout(candles, 11, 5, bullish: false));
        Assert.False(PatternScanService.PassesBreakout(candles, 10, 5, bullish: true));
    }

    [Fact]
    public void 找型態_沒突破的被排除並回報筆數()
    {
        // 平盤資料 (最高價 100)，吞沒成立日收盤 101：index 11 突破；index 21 的前 5 日 (16 ~ 20) 有一根最高價 150 → 沒突破
        var candles = FakeRepos.Series(40, 11, 21);
        candles[18].High = 150;
        int excluded = -1;

        var matches = PatternScanService.FindMatches("A", candles, Engulfing, K.NoTrend(Engulfing), 5, 20, breakoutDays: 5, onExcludedByBreakout: n => excluded = n);

        Assert.Equal(new[] { "2026-01-12" }, matches.Select(m => m.SignalDate));
        Assert.Equal(1, excluded);
    }
}
