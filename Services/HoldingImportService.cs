using System.Globalization;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    /// <summary>
    /// 預覽中的一列 (可匯入或略過)。Price / Fee / Tax 可在畫面修改；Fee、Tax 空白 = 儲存時用預設算法。
    /// SkipReason 不為空 = 不會匯入 (已存在、配股、看不懂的摘要…)。
    /// </summary>
    public class HoldingImportRow
    {
        public string StockId { get; set; } = string.Empty;
        public string Date { get; set; } = string.Empty;
        public string Side { get; set; } = "B";          // B 買進、S 賣出、O 期初庫存
        public long Shares { get; set; }
        public string Memo { get; set; } = string.Empty;
        public double? Price { get; set; }
        public double? Fee { get; set; }
        public double? Tax { get; set; }
        public string? SkipReason { get; set; }
        public string? PriceNote { get; set; }          // 價格來源說明 (例如「當日收盤」「查無股價」)
        public bool Include { get; set; } = true;
        public int Order { get; set; }                   // 這一檔內的時間順序 (小的先)，儲存時依此排序
        public bool CanImport => SkipReason == null;
    }

    public class HoldingImportPreview
    {
        public List<HoldingImportRow> Rows { get; init; } = new();
        public List<string> Warnings { get; init; } = new();
    }

    public record HoldingImportSummary(int Imported, List<string> Problems);

    public interface IHoldingImportService
    {
        /// <summary>把解析好的集保列變成預覽：套用預設價格 (當日收盤)、標出已存在的列、推算期初庫存、用餘額檢查有沒有漏讀</summary>
        Task<HoldingImportPreview> BuildPreviewAsync(IReadOnlyList<TdccTxnRow> rows);

        /// <summary>儲存預覽中勾選且可匯入的列 (逐檔、依日期，賣超就停下該檔並回報)</summary>
        Task<HoldingImportSummary> SaveAsync(IReadOnlyList<HoldingImportRow> rows);
    }

    public class HoldingImportService : IHoldingImportService
    {
        public const string ImportNote = "集保PDF匯入";
        private readonly IHoldingTradeRepository _trades;
        private readonly IHoldingPnlService _pnl;
        private readonly IStockPriceRepository _prices;

        public HoldingImportService(IHoldingTradeRepository trades, IHoldingPnlService pnl, IStockPriceRepository prices)
        {
            _trades = trades;
            _pnl = pnl;
            _prices = prices;
        }

        public async Task<HoldingImportPreview> BuildPreviewAsync(IReadOnlyList<TdccTxnRow> rows)
        {
            var preview = new HoldingImportPreview();
            if (rows.Count == 0) return preview;
            string fileStart = rows.Select(r => r.Date).Min(StringComparer.Ordinal)!;
            string openingDate = DateTime.ParseExact(fileStart, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(-1).ToString("yyyy-MM-dd");

            foreach (var g in rows.GroupBy(r => r.StockId).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                // 時間順序：日期由舊到新；同一天的列在 PDF 內是新的在前，所以反過來
                var chrono = g.OrderBy(r => r.Date, StringComparer.Ordinal).ThenByDescending(r => r.Order).ToList();
                var existing = (await _trades.GetByStockIdAsync(g.Key)).ToList();
                // 已存在的交易 (日期、動作、股數相同) 用數量對消：同一天兩筆相同的買進仍可各自對應
                var existingCount = existing.Where(t => t.Side != "O").GroupBy(t => (t.TradeDate, t.Side, t.Shares)).ToDictionary(x => x.Key, x => x.Count());

                // 用餘額檢查：前一列的餘額 + 這一列的存入／提出 應等於這一列的餘額
                bool chainBroken = false;
                for (int i = 1; i < chrono.Count; i++)
                {
                    var prev = chrono[i - 1]; var cur = chrono[i];
                    if (prev.Balance == null || cur.Balance == null || cur.Delta == null) { chainBroken = true; continue; }
                    if (prev.Balance + cur.Delta != cur.Balance)
                        preview.Warnings.Add($"{g.Key} {cur.Date}：餘額對不上 (前一列餘額 {prev.Balance:N0}，這列 {cur.Delta:+#,0;-#,0} 後應為 {prev.Balance + cur.Delta:N0}，PDF 寫 {cur.Balance:N0})，可能漏讀或同一天順序不同。");
                }
                if (chrono.Any(r => r.Delta == null)) chainBroken = true;

                // 期初庫存：最早一列的 (餘額 − 存入 + 提出)；只在這檔完全沒有更早的紀錄時建立
                var first = chrono[0];
                if (first.Balance != null && first.Delta != null)
                {
                    long opening = first.Balance.Value - first.Delta.Value;
                    bool hasEarlier = existing.Any(t => t.Side == "O" || string.CompareOrdinal(t.TradeDate, first.Date) < 0);
                    if (opening < 0)
                        preview.Warnings.Add($"{g.Key}：推算的期初庫存為 {opening:N0} 股 (負數)，PDF 的餘額可能讀錯，未建立期初庫存。");
                    else if (opening > 0)
                    {
                        var row = new HoldingImportRow { StockId = g.Key, Date = openingDate, Side = "O", Shares = opening, Memo = "期初庫存 (由餘額推算)" };
                        if (hasEarlier) row.SkipReason = "這檔已有更早的紀錄，不再建立期初庫存";
                        else await FillPriceAsync(row);
                        preview.Rows.Add(row);
                    }
                }

                int seq = 0;
                foreach (var r in chrono)
                {
                    var row = new HoldingImportRow { StockId = g.Key, Date = r.Date, Shares = r.Shares, Memo = r.Memo, Side = r.Delta < 0 ? "S" : "B", Order = ++seq };
                    if (r.Memo == "劃撥配發") row.SkipReason = "配股由除權息資料自動計算，不匯入 (只用來核對餘額)";
                    else if (r.Delta == null) row.SkipReason = $"看不懂的摘要「{r.Memo}」，未匯入";
                    else if (existingCount.TryGetValue((r.Date, row.Side, r.Shares), out int n) && n > 0)
                    {
                        existingCount[(r.Date, row.Side, r.Shares)] = n - 1;
                        row.SkipReason = "已存在";
                    }
                    else await FillPriceAsync(row);
                    preview.Rows.Add(row);
                }
                if (chainBroken) preview.Warnings.Add($"{g.Key}：有看不懂的摘要或缺餘額，餘額檢查不完整。");
            }
            // 顯示：日期新到舊 (OrderBy 是穩定排序)
            var sorted = preview.Rows.OrderByDescending(r => r.Date, StringComparer.Ordinal).ThenBy(r => r.StockId, StringComparer.Ordinal).ToList();
            preview.Rows.Clear();
            preview.Rows.AddRange(sorted);
            return preview;
        }

        // 預設價格：該日 (買賣) 或之前最近一個交易日的收盤價 (期初庫存用)
        private async Task FillPriceAsync(HoldingImportRow row)
        {
            var date = DateTime.ParseExact(row.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            string from = date.AddDays(-10).ToString("yyyy-MM-dd");
            var list = (await _prices.GetHistoricalPricesAsync(row.StockId, from, row.Date))
                .Where(p => p.ClosePrice is > 0).OrderBy(p => p.TradeDate, StringComparer.Ordinal).ToList();
            var hit = list.LastOrDefault();
            if (hit == null) { row.PriceNote = "查無股價，請自己填"; return; }
            row.Price = hit.ClosePrice;
            row.PriceNote = hit.TradeDate == row.Date ? "當日收盤價" : $"{hit.TradeDate} 收盤價";
        }

        public async Task<HoldingImportSummary> SaveAsync(IReadOnlyList<HoldingImportRow> rows)
        {
            int imported = 0;
            var problems = new List<string>();
            double factor = await _trades.GetFeeDiscountAsync();
            foreach (var g in rows.Where(r => r.Include && r.CanImport).GroupBy(r => r.StockId).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                // 預覽是新到舊；儲存要舊到新 (期初庫存的日期最早；同日依 Order)
                var ordered = g.OrderBy(r => r.Date, StringComparer.Ordinal).ThenBy(r => r.Order).ToList();
                foreach (var r in ordered)
                {
                    if (r.Price is not >= 0) { problems.Add($"{r.StockId} {r.Date}：沒有價格，這檔從這列起未匯入。"); break; }
                    var (autoFee, autoTax) = HoldingPnl.DefaultCosts(r.StockId, r.Side, r.Shares, r.Price.Value, factor);
                    var trade = new HoldingTradeEntity
                    {
                        StockId = r.StockId, TradeDate = r.Date, Side = r.Side, Shares = r.Shares, Price = r.Price.Value,
                        Fee = r.Side == "O" ? 0 : r.Fee ?? autoFee,
                        FeeManual = r.Side != "O" && r.Fee != null,
                        Tax = r.Side == "S" ? r.Tax ?? autoTax : 0,
                        Note = ImportNote
                    };
                    // 沿用手動新增的防呆：賣超就停下這一檔 (後面的列會連帶算錯)
                    var check = await _pnl.CheckChangeAsync(r.StockId, trade, null);
                    if (check.Count > 0) { problems.Add($"{r.StockId} {r.Date}：{string.Join("；", check)}。這檔從這列起未匯入。"); break; }
                    await _trades.AddAsync(trade);
                    imported++;
                }
            }
            return new HoldingImportSummary(imported, problems);
        }
    }
}
