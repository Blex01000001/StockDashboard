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
        return (new HoldingImportService(trades, pnl, names, new StockDividendRepository(_db.Configuration)), trades);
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
        var drip = p.Rows.Single(r => r.Date == "2021-11-08");              // 價格 0 的買進 = 配股：預設不匯入，但可勾選
        Assert.True(drip.CanImport);
        Assert.False(drip.Include);
        Assert.Equal("D", drip.Side);
        Assert.Contains("找不到換發新股", p.Rows.Single(r => r.Date == "2021-11-09").SkipReason);   // 價格 0 的賣出沒有後續買進：不匯入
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

        var p3 = await svc.BuildPreviewAsync(new[] { R("2021-12-02", "中華電", "現股賣出", 5000, 50, 0) });   // 沒有持股可賣
        var s3 = await svc.SaveAsync(p3.Rows);
        Assert.Equal(0, s3.Imported);
        Assert.Single(s3.Problems);
    }

    private static BrokerCsvRow[] Rows(string tsv) =>
        BrokerCsvParser.Parse("交易日期,商品名稱,交易別,成交股數,成交價格\n" + tsv.Replace('\t', ',')).Rows.ToArray();

    [Fact]
    public async Task 減資_佳世達_猜配對_未確認不能匯入_確認後記成一筆減資()
    {
        var (svc, trades) = await CreateAsync();
        var names = new StockNameRepository(_db.Configuration);
        await names.UpsertStocksAsync(new[] { new StockNameEntity { StockId = "2352", StockName = "佳世達" } });
        var p = await svc.BuildPreviewAsync(Rows(
            "2025/5/9\t佳世達\t現股買進\t2000\t25.95\n2025/9/30\t佳世達\t現股賣出\t2000\t0\n2025/10/7\t佳世達\t現股買進\t1640\t28.47\n2025/11/13\t佳世達\t現股賣出\t1640\t28.27"));
        var pair = Assert.Single(p.Pairs);
        Assert.Equal(1640, pair.Buy!.Shares);                                    // 猜 10/7 的買進
        Assert.Equal((1640L, 360L), (pair.ExchangedShares, pair.Cancelled));
        Assert.Equal(("減資賣出", "減資買入"), (pair.Sell.Memo, pair.Buy.Memo));
        Assert.Equal(1, p.PendingPairs);
        Assert.Equal(4, p.Rows.Count(r => r.CanImport));                         // 原始四列都保留

        var blocked = await svc.SaveAsync(p.Rows);                               // 沒確認：整檔不匯入
        Assert.Equal(0, blocked.Imported);
        Assert.Single(blocked.Problems);

        pair.Confirmed = true;
        Assert.Equal(0, p.PendingPairs);
        Assert.Equal(3, (await svc.SaveAsync(p.Rows)).Imported);                 // 買進、減資、賣出；減資買入全是換發所以不另記
        var saved = (await trades.GetByStockIdAsync("2352")).ToList();
        Assert.Equal(new[] { "B", "R", "S" }, saved.Select(t => t.Side));
        Assert.Equal((360L, 10.0, 0.0, HoldingImportService.ReductionNote), (saved[1].Shares, saved[1].Price, saved[1].Fee, saved[1].Note));
        var r = HoldingPnl.Calculate(saved, Array.Empty<StockDividendEntity>(), Array.Empty<HoldingDividendOverrideEntity>(), new List<(string Date, double Close)>());
        Assert.Equal(0, r.Trades[1].Realized ?? 0);
        Assert.Equal(0, r.Summary.Shares);
        Assert.Empty(r.Warnings);

        // 再匯一次：已有這天的減資 → 價格 0 的賣出略過，其餘列也已存在
        var again = await svc.BuildPreviewAsync(Rows(
            "2025/5/9\t佳世達\t現股買進\t2000\t25.95\n2025/9/30\t佳世達\t現股賣出\t2000\t0\n2025/10/7\t佳世達\t現股買進\t1640\t28.47\n2025/11/13\t佳世達\t現股賣出\t1640\t28.27"));
        Assert.Empty(again.Pairs);
        Assert.Equal(0, again.Rows.Count(r => r.CanImport));   // 換發買進也要略過，否則股數會重複
        Assert.Contains("已併入既有的減資", again.Rows.Single(r => r.Date == "2025-10-07").SkipReason);
    }

    [Fact]
    public async Task 減資_福興_拆開買入_換發12000加一般買入1000()
    {
        var (svc, trades) = await CreateAsync();
        var names = new StockNameRepository(_db.Configuration);
        await names.UpsertStocksAsync(new[] { new StockNameEntity { StockId = "9924", StockName = "福興" } });
        var p = await svc.BuildPreviewAsync(Rows(
            "2025/5/9\t福興\t現股買進\t15000\t46\n2025/9/30\t福興\t現股賣出\t15000\t0\n2025/10/7\t福興\t現股買進\t13000\t43.48\n2025/11/25\t福興\t現股買進\t5000\t53.46"));
        var pair = Assert.Single(p.Pairs);
        Assert.Equal(13000, pair.Buy!.Shares);                  // 11/25 超過 30 天，不是候選
        Assert.Single(pair.Candidates);
        pair.ExchangedShares = 12000;                            // 使用者拆開：12,000 換發 + 1,000 一般買入
        Assert.Contains("成交金額", pair.Problem);                // 另外買進的股數必須填成交金額
        pair.OrdinaryAmount = 54000;
        Assert.Equal(54, pair.OrdinaryPrice);
        pair.Confirmed = true;
        Assert.Equal(3000, pair.Cancelled);
        Assert.Equal(4, (await svc.SaveAsync(p.Rows)).Imported);
        var saved = (await trades.GetByStockIdAsync("9924")).ToList();
        Assert.Equal(new[] { "B", "R", "B", "B" }, saved.Select(t => t.Side));
        Assert.Equal((3000L, 1000L, 54.0), (saved[1].Shares, saved[2].Shares, saved[2].Price));
        var r = HoldingPnl.Calculate(saved, Array.Empty<StockDividendEntity>(), Array.Empty<HoldingDividendOverrideEntity>(), new List<(string Date, double Close)>());
        Assert.Equal(13000 + 5000, r.Summary.Shares);
        Assert.Equal(0, r.Summary.Realized);                     // 減資不產生已實現損益
    }

    [Fact]
    public async Task 減資_換成別筆買入或標成不是減資()
    {
        var (svc, _) = await CreateAsync();
        var names = new StockNameRepository(_db.Configuration);
        await names.UpsertStocksAsync(new[] { new StockNameEntity { StockId = "9924", StockName = "福興" } });
        var p = await svc.BuildPreviewAsync(Rows(
            "2025/5/9\t福興\t現股買進\t15000\t46\n2025/9/30\t福興\t現股賣出\t15000\t0\n2025/10/1\t福興\t現股買進\t500\t44\n2025/10/7\t福興\t現股買進\t12000\t43.48"));
        var pair = Assert.Single(p.Pairs);
        Assert.Equal(2, pair.Candidates.Count);
        Assert.Equal(12000, pair.Buy!.Shares);                   // 離 7 天後最近的是 10/7
        pair.SetBuy(pair.Candidates.Single(c => c.Shares == 500));
        Assert.Equal(("減資買入", "買進"), (pair.Buy!.Memo, pair.Candidates.Single(c => c.Shares == 12000).Memo.Replace("現股", "")));
        pair.SetBuy(null);                                       // 不是減資：當一般賣出，價格 0
        Assert.False(pair.Sell.IsReduction);
        Assert.Equal("現股賣出 (價格 0，非減資)", pair.Sell.Memo);
        pair.Confirmed = true;
        Assert.Equal(0, p.PendingPairs);
    }

    [Fact]
    public void 減資_持股損益_退款降低成本不算損益()
    {
        var trades = new List<HoldingTradeEntity>
        {
            new() { Id = 1, StockId = "9924", TradeDate = "2025-04-10", Side = "B", Shares = 15000, Price = 40, Fee = 0 },
            new() { Id = 2, StockId = "9924", TradeDate = "2025-09-30", Side = "R", Shares = 3000, Price = 10, Fee = 0 },
        };
        var r = HoldingPnl.Calculate(trades, Array.Empty<StockDividendEntity>(), Array.Empty<HoldingDividendOverrideEntity>(), new List<(string Date, double Close)>());
        Assert.Equal(12000, r.Summary.Shares);
        Assert.Equal(600000 - 30000, r.Summary.TotalCost);
        Assert.Equal(0, r.Summary.Realized);
    }

    [Fact]
    public async Task 找不到名稱_使用者填代號後可匯入_債券ETF賣出免稅()
    {
        var (svc, trades) = await CreateAsync();
        var csv = Rows("2025/5/9\t元大AAA至A公司債\t現股買進\t4000\t30\n2025/11/14\t元大AAA至A公司債\t現股賣出\t4000\t31");
        var p = await svc.BuildPreviewAsync(csv);
        Assert.Equal(new[] { "元大AAA至A公司債" }, p.UnknownNames);
        Assert.All(p.Rows, r => Assert.False(r.CanImport));

        var p2 = await svc.BuildPreviewAsync(csv, new Dictionary<string, string> { ["元大AAA至A公司債"] = "00751b" });
        Assert.Empty(p2.UnknownNames);
        Assert.Equal(2, (await svc.SaveAsync(p2.Rows)).Imported);
        var saved = (await trades.GetByStockIdAsync("00751B")).ToList();
        Assert.Equal(0, saved[1].Tax);                                       // 債券 ETF 免證交稅
        Assert.Equal(0, HoldingPnl.DefaultCosts("00751B", "S", 4000, 31).Tax);
        Assert.Equal(124, HoldingPnl.DefaultCosts("00878", "S", 4000, 31).Tax);   // 一般 ETF 仍是 0.1%
    }

    [Fact]
    public async Task 缺股_預覽先標出_補期初庫存後可全部匯入()
    {
        var (svc, trades) = await CreateAsync();
        var names = new StockNameRepository(_db.Configuration);
        await names.UpsertStocksAsync(new[] { new StockNameEntity { StockId = "6188", StockName = "廣明" } });
        var p = await svc.BuildPreviewAsync(Rows(
            "2019/2/12\t廣明\t現股賣出\t2000\t30\n2019/3/1\t廣明\t現股買進\t1000\t28\n2019/4/1\t廣明\t現股賣出\t500\t31"));
        await svc.FindShortfallsAsync(p);
        var f = Assert.Single(p.Shortfalls);
        Assert.Equal(("6188", 2000L, "2019-02-12"), (f.StockId, f.Shares, f.FirstSellDate));

        // 不補期初庫存就匯入：停在第一筆賣超，並說明前面已匯入幾列
        var s0 = await svc.SaveAsync(p.Rows);
        Assert.Equal(0, s0.Imported);
        Assert.Contains("已匯入前 0 列", s0.Problems.Single());

        svc.AddOpening(p, f);
        await svc.FindShortfallsAsync(p);
        Assert.Empty(p.Shortfalls);
        var open = p.Rows.Single(r => r.Side == "O");
        Assert.Equal(("2019-02-11", 2000L, (double?)null), (open.Date, open.Shares, open.Price));
        Assert.Equal(1, p.MissingPrices);                           // 畫面上匯入鈕會停用，直到填好成本
        var noCost = await svc.SaveAsync(p.Rows);
        Assert.Equal(0, noCost.Imported);                           // 期初庫存沒填成本：整檔未匯入，訊息說明原因
        Assert.Contains("每股成本", noCost.Problems.Single());
        open.Price = 29;
        Assert.Equal(0, p.MissingPrices);
        Assert.Equal(4, (await svc.SaveAsync(p.Rows)).Imported);
        var savedRows = (await trades.GetByStockIdAsync("6188")).ToList();
        Assert.Equal(new[] { "O", "S", "B", "S" }, savedRows.Select(t => t.Side));
        Assert.Equal(HoldingImportService.OpeningNote, savedRows[0].Note);   // 持股頁的備註欄標示，方便日後修改
    }

    [Fact]
    public async Task 手動填的代號存成名稱_下次比對得到()
    {
        var (svc, _) = await CreateAsync();
        await svc.SaveManualNamesAsync(new Dictionary<string, string> { ["崑鼎"] = "6803", ["元大AAA至A公司債"] = "00751b" });
        var names = new StockNameRepository(_db.Configuration);
        Assert.Equal("崑鼎", await names.GetStockNameAsync("6803"));
        Assert.Equal("元大AAA至A公司債", await names.GetStockNameAsync("00751B"));
        var p = await svc.BuildPreviewAsync(Rows("2024/1/2\t崑鼎\t現股買進\t1000\t100"));
        Assert.Empty(p.UnknownNames);
        Assert.Equal("6803", p.Rows.Single().StockId);
    }

    [Fact]
    public async Task 配股_中鼎_預設不匯入_勾選後以實際股數為準且缺股消失()
    {
        var (svc, trades) = await CreateAsync();
        var names = new StockNameRepository(_db.Configuration);
        await names.UpsertStocksAsync(new[] { new StockNameEntity { StockId = "9933", StockName = "中鼎" } });
        // 中鼎除權息資料自動算出的配股只有 26 股 (比實際少)，用來確認「記錄了實際配股就不再自動加」
        await new StockDividendRepository(_db.Configuration).UpsertAsync(new[]
        {
            new StockDividendEntity { StockId = "9933", Period = "113", CashDividend = 0, StockDividend = 1, CashExDate = "2024-07-01", StockExDate = "2024-07-01" }
        });
        var p = await svc.BuildPreviewAsync(Rows(
            "2022/1/18\t中鼎\t現股買進\t264\t33.2\n2023/2/14\t中鼎\t現股買進\t131\t0\n2025/2/25\t中鼎\t現股買進\t131\t0\n2025/9/17\t中鼎\t現股買進\t52\t0\n2025/11/13\t中鼎\t現股賣出\t578\t31.6"));
        Assert.Equal(3, p.Rows.Count(r => r.Side == "D"));
        Assert.All(p.Rows.Where(r => r.Side == "D"), r => Assert.False(r.Include));
        await svc.FindShortfallsAsync(p);
        Assert.Single(p.Shortfalls);                                     // 不匯入配股：賣 578 缺股

        foreach (var r in p.Rows.Where(r => r.Side == "D")) r.Include = true;
        await svc.FindShortfallsAsync(p);
        Assert.Empty(p.Shortfalls);                                      // 264 + 131 + 131 + 52 = 578
        Assert.Equal(5, (await svc.SaveAsync(p.Rows)).Imported);
        var saved = (await trades.GetByStockIdAsync("9933")).ToList();
        Assert.Equal(3, saved.Count(t => t.Side == "D"));
        Assert.All(saved.Where(t => t.Side == "D"), t => Assert.Equal((0.0, 0.0, 0.0, HoldingImportService.StockDividendNote), (t.Price, t.Fee, t.Tax, t.Note)));
        var res = await new HoldingPnlService(trades, new StockDividendRepository(_db.Configuration), new StockPriceRepository(_db.Configuration), new StockPriceRepository(_db.Configuration)).GetStockAsync("9933");
        Assert.Equal(0, res.Summary.Shares);                             // 賣完；沒有被自動配股多加
    }

    [Fact]
    public void 配股交易_有記錄就不再用除權息自動配股()
    {
        var trades = new List<HoldingTradeEntity>
        {
            new() { Id = 1, StockId = "9933", TradeDate = "2024-01-02", Side = "B", Shares = 1000, Price = 30, Fee = 0 },
            new() { Id = 2, StockId = "9933", TradeDate = "2024-08-01", Side = "D", Shares = 50, Price = 0, Fee = 0 },
        };
        var policies = new[] { new StockDividendEntity { StockId = "9933", Period = "113", StockDividend = 1, CashExDate = "2024-07-01", StockExDate = "2024-07-01" } };
        var withD = HoldingPnl.Calculate(trades, policies, Array.Empty<HoldingDividendOverrideEntity>(), new List<(string Date, double Close)>());
        Assert.Equal(1050, withD.Summary.Shares);                        // 只算記錄的 50 股，不是 50 + 100
        Assert.Equal(30000, withD.Summary.TotalCost);                    // 配股不增加成本
        var auto = HoldingPnl.Calculate(trades.Take(1), policies, Array.Empty<HoldingDividendOverrideEntity>(), new List<(string Date, double Close)>());
        Assert.Equal(1100, auto.Summary.Shares);                         // 沒記錄時仍用除權息資料自動配股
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
