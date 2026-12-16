using Microsoft.Extensions.Logging.Abstractions;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Implements;
using StockDashboard.Services;
using UglyToad.PdfPig.Writer;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Core;

namespace StockDashboard.Tests;

public class HoldingImportTests : IDisposable
{
    private readonly TempSqliteDb _db = new();
    public void Dispose() => _db.Dispose();

    // 一行文字拆成字詞，模擬 PDF 抽出的文字位置 (同一行 Y 相同)
    private static List<TdccPdfWord> Line(double y, params string[] words) =>
        words.Select((w, i) => new TdccPdfWord(w, 20 + i * 60, y)).ToList();

    // 集保截圖裡的前幾列 (新到舊)；名稱換行的列，日期那行沒有名稱；全形數字照實樣
    private static List<TdccPdfWord> SamplePage()
    {
        var w = new List<TdccPdfWord>();
        w.AddRange(Line(700, "交易日期", "證券代號", "證券名稱", "摘要", "提出數額", "存入數額", "餘額"));   // 表頭：不算
        w.AddRange(Line(680, "114", "12", "08", "006208", "富邦台５０", "買進", "41", "7,743"));
        w.AddRange(Line(660, "114", "11", "25", "9924", "福興", "買進", "5,000", "18,000"));
        w.AddRange(Line(640, "114", "11", "25", "006208", "富邦台５０", "買進", "1,000", "7,702"));
        w.AddRange(Line(620, "114", "11", "14", "2881", "富邦金", "劃撥配發", "7", "7"));
        w.AddRange(Line(600, "114", "11", "13", "2881", "富邦金", "賣出", "318", "0"));
        w.AddRange(Line(580, "114", "11", "13", "00878", "國泰永續高股息", "賣出", "24,000", "24,585"));
        w.AddRange(Line(560, "元大AAA至A公司"));                         // 名稱換行：上一行
        w.AddRange(Line(550, "114", "11", "13", "00751B", "賣出", "4,000", "0"));   // 置中的日期行
        w.AddRange(Line(540, "債"));                                      // 名稱換行：下一行
        w.AddRange(Line(520, "114", "11", "10", "006208", "富邦台５０", "買進", "40", "6,702"));
        w.AddRange(Line(500, "114", "10", "09", "3028", "增你強", "賣出", "4,000", "0"));
        return w;
    }

    [Fact]
    public void 解析_民國日期轉西元_摘要與數字()
    {
        var r = TdccTransactionPdfParser.ParseWords(new[] { (IReadOnlyList<TdccPdfWord>)SamplePage() });
        Assert.Equal(9, r.Rows.Count);
        var first = r.Rows[0];
        Assert.Equal(("2025-12-08", "006208", "買進", 41L, 41L, 7743L), (first.Date, first.StockId, first.Memo, first.Shares, first.Delta, first.Balance));
        var sell = r.Rows.Single(x => x.StockId == "2881" && x.Memo == "賣出");
        Assert.Equal(-318, sell.Delta);
        Assert.Equal(0, sell.Balance);
        Assert.Equal(7, r.Rows.Single(x => x.Memo == "劃撥配發").Delta);
        Assert.Contains(r.Rows, x => x.StockId == "00751B" && x.Shares == 4000);   // 名稱換行的列也讀得到
        Assert.Contains(r.MaskedLines, l => l.Contains("999"));                     // 遮蔽版把數字換成 9
    }

    [Fact]
    public void 解析_千分位逗號_含被切開與全形()
    {
        // 截圖裡的 "7, 743" 逗號後有空格；PDF 抽出時可能是 "7," + "743" 兩個字詞；也可能是全形
        var page = new List<TdccPdfWord>();
        page.AddRange(Line(100, "114", "11", "13", "00878", "國泰永續高股息", "賣出", "24,", "000", "24,", "585"));
        page.AddRange(Line(80, "114", "11", "25", "9924", "福興", "買進", "５，０００", "１８，０００"));
        page.AddRange(Line(60, "114", "11", "25", "006208", "富邦台50", "買進", "1,000", "7,702"));
        var r = TdccTransactionPdfParser.ParseWords(new[] { (IReadOnlyList<TdccPdfWord>)page });
        Assert.Equal((24000L, 24585L), (r.Rows[0].Shares, r.Rows[0].Balance));
        Assert.Equal((5000L, 18000L), (r.Rows[1].Shares, r.Rows[1].Balance));
        Assert.Equal((1000L, 7702L), (r.Rows[2].Shares, r.Rows[2].Balance));
    }

    [Fact]
    public void 解析_看不懂的摘要與西元日期()
    {
        var page = Line(100, "2025/03/05", "2330", "台積電", "無償配股", "10", "1,010");
        var r = TdccTransactionPdfParser.ParseWords(new[] { (IReadOnlyList<TdccPdfWord>)page });
        var row = Assert.Single(r.Rows);
        Assert.Equal(("2025-03-05", "無償配股", null), (row.Date, row.Memo, row.Delta));
        Assert.Equal(1010, row.Balance);
    }

    [Fact]
    public void 讀檔_不是PDF或沒有文字時說明清楚()
    {
        var ex = Assert.Throws<InvalidDataException>(() => TdccTransactionPdfParser.ParseFile(new MemoryStream(new byte[] { 1, 2, 3 }), null));
        Assert.Contains("無法讀取", ex.Message);

        // 真的 PDF (只能用西文字型產生)：文字讀得出來，沒有集保摘要所以沒有交易列
        var b = new PdfDocumentBuilder();
        var font = b.AddStandard14Font(Standard14Font.Helvetica);
        var page = b.AddPage(595, 842);
        page.AddText("114 12 08 006208 FUBON 41 7743", 10, new PdfPoint(30, 700), font);
        using var ms = new MemoryStream(b.Build());
        var r = TdccTransactionPdfParser.ParseFile(ms, null);
        Assert.Null(Assert.Single(r.Rows).Delta);   // 摘要不是集保用語：讀得到列，但不會匯入
        Assert.Contains(r.MaskedLines, l => l.Contains("999 99 99 999999"));
    }

    // ── 預覽與儲存 ──

    private async Task<(HoldingImportService Svc, HoldingTradeRepository Trades, StockPriceRepository Prices)> CreateAsync()
    {
        await DatabaseInitializer.InitializeAsync(_db.Configuration, NullLogger.Instance);
        var trades = new HoldingTradeRepository(_db.Configuration);
        var prices = new StockPriceRepository(_db.Configuration);
        var pnl = new HoldingPnlService(trades, new StockDividendRepository(_db.Configuration), prices, prices);
        return (new HoldingImportService(trades, pnl, prices), trades, prices);
    }

    private static TdccTxnRow R(string date, string id, string memo, long shares, long? balance, int order) =>
        new(date, id, memo, shares, memo == "賣出" ? -shares : memo == "無償配股" ? null : shares, balance, order, "");

    [Fact]
    public async Task 預覽_期初庫存由餘額推算_價格帶收盤價_配股不匯入()
    {
        var (svc, _, prices) = await CreateAsync();
        await prices.UpsertPricesAsync(new[]
        {
            new StockDailyPriceEntity { StockId = "006208", TradeDate = "2025-11-07", ClosePrice = 100 },
            new StockDailyPriceEntity { StockId = "006208", TradeDate = "2025-11-10", ClosePrice = 101 },
        });
        // PDF 新到舊：order 0 最新
        var rows = new[]
        {
            R("2025-11-25", "006208", "買進", 1000, 7702, 0),
            R("2025-11-14", "2881", "劃撥配發", 7, 7, 1),
            R("2025-11-13", "2881", "賣出", 318, 0, 2),
            R("2025-11-10", "006208", "買進", 40, 6702, 3),
        };
        var p = await svc.BuildPreviewAsync(rows);

        // 006208：最早一列餘額 6702 − 存入 40 = 期初 6662 股，日期為檔內最早日前一天
        var open = p.Rows.Single(r => r.StockId == "006208" && r.Side == "O");
        Assert.Equal((6662L, "2025-11-09"), (open.Shares, open.Date));
        Assert.Equal(100, open.Price);                      // 11/09 是週日：用 11/07 收盤
        Assert.Equal("2025-11-07 收盤價", open.PriceNote);
        Assert.Equal(101, p.Rows.Single(r => r.Date == "2025-11-10").Price);
        Assert.Null(p.Rows.Single(r => r.Date == "2025-11-25").Price);   // 沒股價：要使用者自己填
        // 2881：最早一列賣 318、餘額 0 → 期初 318；配股列略過
        Assert.Equal(318, p.Rows.Single(r => r.StockId == "2881" && r.Side == "O").Shares);
        Assert.NotNull(p.Rows.Single(r => r.Memo == "劃撥配發").SkipReason);
        Assert.Empty(p.Warnings);                            // 餘額全部對得上
    }

    [Fact]
    public async Task 預覽_餘額對不上會警告()
    {
        var (svc, _, _) = await CreateAsync();
        var p = await svc.BuildPreviewAsync(new[]
        {
            R("2025-11-25", "006208", "買進", 1000, 9999, 0),
            R("2025-11-10", "006208", "買進", 40, 6702, 1),
        });
        Assert.Contains(p.Warnings, w => w.Contains("餘額對不上") && w.Contains("006208"));
    }

    [Fact]
    public async Task 儲存_重複匯入略過_賣超停下該檔()
    {
        var (svc, trades, prices) = await CreateAsync();
        await prices.UpsertPricesAsync(new[]
        {
            new StockDailyPriceEntity { StockId = "9924", TradeDate = "2025-11-24", ClosePrice = 50 },
            new StockDailyPriceEntity { StockId = "9924", TradeDate = "2025-11-25", ClosePrice = 52 },
        });
        var rows = new[]
        {
            R("2025-11-25", "9924", "買進", 5000, 18000, 0),
        };
        var p = await svc.BuildPreviewAsync(rows);
        var s = await svc.SaveAsync(p.Rows);
        Assert.Equal(2, s.Imported);                          // 期初 13,000 ＋ 買進 5,000
        var saved = (await trades.GetByStockIdAsync("9924")).ToList();
        Assert.Equal(new[] { "O", "B" }, saved.Select(t => t.Side));
        Assert.Equal(13000, saved[0].Shares);
        Assert.Equal(52, saved[1].Price);
        Assert.Equal(137, saved[1].Fee, 0);                    // 預設手續費：260,000 × 0.1425% × 3.7 折 = 137.1 取整
        Assert.False(saved[1].FeeManual);

        // 再匯入同一份：全部略過，不重複記帳
        var p2 = await svc.BuildPreviewAsync(rows);
        Assert.All(p2.Rows, r => Assert.False(r.CanImport));
        Assert.Equal(0, (await svc.SaveAsync(p2.Rows)).Imported);
        Assert.Equal(2, (await trades.GetByStockIdAsync("9924")).Count());

        // 賣超：持股 18,000 卻賣 30,000 → 這檔不匯入並說明
        var p3 = await svc.BuildPreviewAsync(new[] { R("2025-12-01", "9924", "賣出", 30000, 0, 0), R("2025-11-25", "9924", "買進", 5000, 18000, 1) });
        foreach (var r in p3.Rows.Where(r => r.CanImport)) r.Price ??= 60;
        var s3 = await svc.SaveAsync(p3.Rows);
        Assert.Equal(0, s3.Imported);
        Assert.Single(s3.Problems);
        Assert.Equal(2, (await trades.GetByStockIdAsync("9924")).Count());
    }
}
