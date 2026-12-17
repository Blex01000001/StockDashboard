using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Implements;
using StockDashboard.Services;

namespace StockDashboard.Tests;

public class HoldingImportTests : IDisposable
{
    private readonly TempSqliteDb _db = new();
    public void Dispose() => _db.Dispose();

    private const string Sample =
        "\uFEFF交易日期,商品名稱,交易別,成交股數,成交價格\r\n" +
        "2021/11/4,至上,融資買進,2000,43.1\r\n" +
        "2021/11/10,至上,融資買進,15000,44.05\r\n" +
        "2021/11/30,至上,融資賣出,17000,44.85\r\n" +
        "2017/12/6,中華電,現股買進,\"1,000\",104\r\n";

    [Fact]
    public void 解析_日期價格交易別()
    {
        var r = BrokerCsvParser.Parse(BrokerCsvParser.Decode(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(Sample.TrimStart('\uFEFF'))).ToArray()));
        Assert.Equal(4, r.Rows.Count);
        Assert.Empty(r.Warnings);
        Assert.Equal(new BrokerCsvRow("2021-11-04", "至上", "融資買進", 2000, 43.1, 0), r.Rows[0]);
        Assert.Equal(1000, r.Rows[3].Shares);                 // 千分位引號
        Assert.Equal("B", BrokerCsvParser.SideOf("融資買進"));
        Assert.Equal("S", BrokerCsvParser.SideOf("現股賣出"));
        Assert.Null(BrokerCsvParser.SideOf("融券賣出"));
    }

    [Fact]
    public void 解析_Big5編碼與壞資料()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var big5 = Encoding.GetEncoding(950).GetBytes("交易日期,商品名稱,交易別,成交股數,成交價格\n2020/1/2,中華電,現股買進,1000,100\nabc,中華電,現股買進,1000,100\n");
        var r = BrokerCsvParser.Parse(BrokerCsvParser.Decode(big5));
        Assert.Single(r.Rows);
        Assert.Single(r.Warnings);
        Assert.Throws<InvalidDataException>(() => BrokerCsvParser.Parse("a,b,c\n1,2,3"));

        // 檔內重複的表頭列：靜默略過，不算警告
        var dup = BrokerCsvParser.Parse("交易日期,商品名稱,交易別,成交股數,成交價格\n2020/1/2,中華電,現股買進,1000,100\n交易日期,商品名稱,交易別,成交股數,成交價格\n2020/1/3,中華電,現股買進,1000,101");
        Assert.Equal(2, dup.Rows.Count);
        Assert.Empty(dup.Warnings);
    }

    private async Task<(HoldingImportService Svc, HoldingTradeRepository Trades)> CreateAsync()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        var trades = new HoldingTradeRepository(_db.Configuration);
        var prices = new StockPriceRepository(_db.Configuration);
        var pnl = new HoldingPnlService(trades, new StockDividendRepository(_db.Configuration), prices, prices);
        var names = new StockNameRepository(_db.Configuration);
        await names.UpsertStocksAsync(new[]
        {
            new StockNameEntity { StockId = "6863", StockName = "至上" },
            new StockNameEntity { StockId = "2412", StockName = "中華電" },
            new StockNameEntity { StockId = "9001", StockName = "重名" },
            new StockNameEntity { StockId = "9002", StockName = "重名" },
        });
        return (new HoldingImportService(trades, pnl, names), trades);
    }

    private static BrokerCsvRow R(string date, string name, string kind, long shares, double price, int order) => new(date, name, kind, shares, price, order);

    [Fact]
    public async Task 預覽_名稱對應代號_看不懂的列略過()
    {
        var (svc, _) = await CreateAsync();
        var p = await svc.BuildPreviewAsync(new[]
        {
            R("2021-11-04", "至上", "融資買進", 2000, 43.1, 0),
            R("2021-11-05", "不存在", "現股買進", 1000, 10, 1),
            R("2021-11-06", "重名", "現股買進", 1000, 10, 2),
            R("2021-11-07", "中華電", "融券賣出", 1000, 10, 3),
            R("2021-11-08", "中華電", "現股買進", 1000, 0, 4),
            R("2021-11-09", "至上", "現股賣出", 2000, 0, 5),
        });
        Assert.Contains("價格為 0", p.Rows.Single(r => r.Date == "2021-11-08").SkipReason);
        var cut = p.Rows.Single(r => r.Date == "2021-11-09");           // 價格 0 的賣出 = 減資
        Assert.True(cut.CanImport && cut.IsReduction);
        Assert.Equal((10.0, 0.0, 0.0), (cut.Price!.Value, cut.Fee!.Value, cut.Tax!.Value));
        var ok = Assert.Single(p.Rows, r => r.CanImport && !r.IsReduction);
        Assert.Equal(("6863", "B", 43.1), (ok.StockId, ok.Side, ok.Price));
        Assert.Contains("找不到", p.Rows.Single(r => r.StockName == "不存在").SkipReason);
        Assert.Contains("多個代號", p.Rows.Single(r => r.StockName == "重名").SkipReason);
        Assert.Contains("看不懂", p.Rows.Single(r => r.Date == "2021-11-07").SkipReason);
    }

    [Fact]
    public async Task 儲存_用CSV成交價_重複匯入略過_賣超停下該檔()
    {
        var (svc, trades) = await CreateAsync();
        var rows = new[]
        {
            R("2021-11-04", "至上", "融資買進", 2000, 43.1, 0),
            R("2021-11-10", "至上", "融資買進", 15000, 44.05, 1),
            R("2021-11-30", "至上", "融資賣出", 17000, 44.85, 2),
        };
        var s = await svc.SaveAsync((await svc.BuildPreviewAsync(rows)).Rows);
        Assert.Equal(3, s.Imported);
        var saved = (await trades.GetByStockIdAsync("6863")).ToList();
        Assert.Equal(new[] { "B", "B", "S" }, saved.Select(t => t.Side));
        Assert.Equal(44.05, saved[1].Price);
        Assert.Equal(HoldingImportService.ImportNote, saved[0].Note);
        Assert.False(saved[0].FeeManual);
        Assert.True(saved[2].Tax > 0);

        var p2 = await svc.BuildPreviewAsync(rows);                      // 再匯一次：全部略過
        Assert.All(p2.Rows, r => Assert.False(r.CanImport));

        // 減資：買 2000 股後被註銷 500 股、退每股 10 元 → 股數 1500、不收費稅、已實現損益 = (10 − 成本) × 500
        var cutRows = new[] { R("2021-11-04", "中華電", "現股買進", 2000, 100, 0), R("2021-12-01", "中華電", "現股賣出", 500, 0, 1) };
        var pc = await svc.BuildPreviewAsync(cutRows);
        Assert.Equal(2, (await svc.SaveAsync(pc.Rows)).Imported);
        var cutSaved = (await trades.GetByStockIdAsync("2412")).Last();
        Assert.Equal(("S", 10.0, 0.0, 0.0, HoldingImportService.ReductionNote), (cutSaved.Side, cutSaved.Price, cutSaved.Fee, cutSaved.Tax, cutSaved.Note));

        var p3 = await svc.BuildPreviewAsync(new[] { R("2021-12-02", "中華電", "現股賣出", 5000, 50, 0) });   // 持股只剩 1500，賣 5000 會賣超
        var s3 = await svc.SaveAsync(p3.Rows);
        Assert.Equal(0, s3.Imported);
        Assert.Single(s3.Problems);
    }

    [Fact]
    public async Task 清除全部交易_含手動輸入()
    {
        var (svc, trades) = await CreateAsync();
        await trades.AddAsync(new HoldingTradeEntity { StockId = "2412", TradeDate = "2020-01-02", Side = "B", Shares = 1000, Price = 100, Note = "集保PDF匯入" });
        await trades.AddAsync(new HoldingTradeEntity { StockId = "6863", TradeDate = "2020-01-03", Side = "B", Shares = 1000, Price = 100 });
        await trades.SetOverrideAsync(new HoldingDividendOverrideEntity { StockId = "2412", ExDate = "2020-07-01", CashAmount = 5 });
        Assert.Equal(2, await svc.CountAllAsync());
        Assert.Equal(2, await svc.DeleteAllAsync());
        Assert.Equal(0, await svc.CountAllAsync());
        Assert.Empty(await trades.GetOverridesAsync("2412"));
    }
}
