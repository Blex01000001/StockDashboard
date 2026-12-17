using System.Globalization;
using System.Text;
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
        public string StockName { get; set; } = string.Empty;   // CSV 上的商品名稱
        public string Date { get; set; } = string.Empty;
        public string Side { get; set; } = "B";          // B 買進、S 賣出
        public long Shares { get; set; }
        public string Memo { get; set; } = string.Empty;  // 券商的交易別，例如「融資買進」
        public double? Price { get; set; }
        public double? Fee { get; set; }
        public double? Tax { get; set; }
        public string? SkipReason { get; set; }
        public bool IsReduction { get; set; }            // 成交價格 0 的賣出 = 減資註銷股份；Price 預設帶退還股款 (每股面額 10 元)，可改
        public bool Include { get; set; } = true;
        public int Order { get; set; }                   // 同一天內的先後 (小的先)，儲存時依此排序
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
        /// <summary>把解析好的券商 CSV 列變成預覽：商品名稱對應代號、標出已存在或看不懂的列；價格用 CSV 的成交價格</summary>
        Task<HoldingImportPreview> BuildPreviewAsync(IReadOnlyList<BrokerCsvRow> rows);

        /// <summary>儲存預覽中勾選且可匯入的列 (逐檔、依日期，賣超就停下該檔並回報)</summary>
        Task<HoldingImportSummary> SaveAsync(IReadOnlyList<HoldingImportRow> rows);

        /// <summary>目前全部交易的筆數；清除全部交易 (整張 HoldingTrade 表與股利手動修正都清空，使用者要求)</summary>
        Task<int> CountAllAsync();
        Task<int> DeleteAllAsync();
    }

    public class HoldingImportService : IHoldingImportService
    {
        public const string ImportNote = "券商CSV匯入";
        public const string ReductionNote = "券商CSV匯入(減資)";
        public const double ReductionRefundPerShare = 10;
        private readonly IHoldingTradeRepository _trades;
        private readonly IHoldingPnlService _pnl;
        private readonly IStockNameRepository _names;

        public HoldingImportService(IHoldingTradeRepository trades, IHoldingPnlService pnl, IStockNameRepository names)
        {
            _trades = trades;
            _pnl = pnl;
            _names = names;
        }

        // 名稱比對：全形轉半形、去空白、轉大寫
        private static string Norm(string s) => s.Normalize(NormalizationForm.FormKC).Replace(" ", "").Trim().ToUpperInvariant();

        public async Task<HoldingImportPreview> BuildPreviewAsync(IReadOnlyList<BrokerCsvRow> rows)
        {
            var preview = new HoldingImportPreview();
            if (rows.Count == 0) return preview;

            var byName = (await _names.GetAllStocksAsync())
                .Where(s => !string.IsNullOrWhiteSpace(s.StockName))
                .GroupBy(s => Norm(s.StockName)).ToDictionary(g => g.Key, g => g.Select(s => s.StockId).Distinct().ToList());

            var rowsByStock = new Dictionary<string, List<HoldingImportRow>>();
            foreach (var r in rows)
            {
                var row = new HoldingImportRow { StockName = r.Name, Date = r.Date, Shares = r.Shares, Memo = r.Kind, Price = r.Price, Order = r.Order };
                string? side = BrokerCsvParser.SideOf(r.Kind);
                if (side != null) row.Side = side;
                if (!byName.TryGetValue(Norm(r.Name), out var ids)) row.SkipReason = $"找不到名稱「{r.Name}」對應的代號 (股票清單沒有；可能已改名或下市)";
                else if (ids.Count > 1) row.SkipReason = $"名稱「{r.Name}」對應多個代號 ({string.Join("、", ids)})，無法判斷";
                else row.StockId = ids[0];
                if (row.SkipReason == null && r.Price <= 0)
                {
                    if (side == "S") row.IsReduction = true;   // 價格 0 的賣出：可能是減資，下面和之後的買進配對
                    else row.SkipReason = "成交價格為 0 的買進 (多半是配股；配股股數由除權息資料自動計算，不重複匯入)，未匯入";
                }
                if (row.SkipReason == null && side == null) row.SkipReason = $"看不懂的交易別「{r.Kind}」，未匯入";
                preview.Rows.Add(row);
            }

            foreach (var g in preview.Rows.Where(r => r.StockId.Length > 0 && r.CanImport).GroupBy(r => r.StockId))
            {
                PairReductions(g.OrderBy(r => r.Date, StringComparer.Ordinal).ThenBy(r => r.Order).ToList());
                var existing = (await _trades.GetByStockIdAsync(g.Key)).ToList();
                // 已存在的交易 (日期、動作、股數相同) 用數量對消：同一天兩筆相同的買進仍可各自對應
                var existingCount = existing.Where(t => t.Side != "O").GroupBy(t => (t.TradeDate, t.Side, t.Shares)).ToDictionary(x => x.Key, x => x.Count());
                foreach (var r in g.OrderBy(r => r.Date, StringComparer.Ordinal).ThenBy(r => r.Order))
                    if (existingCount.TryGetValue((r.Date, r.Side, r.Shares), out int n) && n > 0)
                    {
                        existingCount[(r.Date, r.Side, r.Shares)] = n - 1;
                        r.SkipReason = "已存在";
                    }
                if (existing.Count == 0 && g.OrderBy(r => r.Date, StringComparer.Ordinal).ThenBy(r => r.Order).First().Side == "S")
                    preview.Warnings.Add($"{g.Key} {g.First().StockName}：最早一筆是賣出，這檔之前的買進不在檔內，儲存時會因賣超而停下。");
            }
            // 顯示：日期新到舊
            var sorted = preview.Rows.OrderByDescending(r => r.Date, StringComparer.Ordinal).ThenByDescending(r => r.Order).ToList();
            preview.Rows.Clear();
            preview.Rows.AddRange(sorted);
            return preview;
        }

        /// <summary>
        /// 券商把減資記成「現股賣出、價格 0」(整批舊股註銷)，換發新股上市日再出現一筆「現股買進」(換發後股數)。
        /// 兩列配成一個減資事件：註銷股數 = 舊股 − 換發後股數 (交易別 R)，成交價 = 每股退還股款 (預設面額 10 元)；
        /// 買進那列略過 (換發後股數就是原持股扣掉註銷股數，不另外記一筆買進)。
        /// </summary>
        private static void PairReductions(List<HoldingImportRow> chrono)
        {
            var used = new HashSet<HoldingImportRow>();
            foreach (var z in chrono.Where(r => r.IsReduction && r.CanImport))
            {
                var zDate = DateTime.ParseExact(z.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                var buy = chrono.FirstOrDefault(b => b.Side == "B" && b.CanImport && !b.IsReduction && !used.Contains(b)
                    && string.CompareOrdinal(b.Date, z.Date) >= 0
                    && (DateTime.ParseExact(b.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture) - zDate).TotalDays <= 30);
                if (buy == null) { z.IsReduction = false; z.SkipReason = "價格 0 的賣出，但 30 天內找不到換發新股的買進列，無法判斷註銷股數，未匯入 (可手動新增「減資」)"; continue; }
                if (buy.Shares >= z.Shares) { z.IsReduction = false; z.SkipReason = "價格 0 的賣出，但之後買進的股數不少於賣出股數，不像減資，未匯入"; continue; }
                used.Add(buy);
                long oldShares = z.Shares;
                z.Side = "R"; z.Shares = oldShares - buy.Shares;
                z.Price = ReductionRefundPerShare; z.Fee = 0; z.Tax = 0;
                z.Memo = $"減資 (舊股 {oldShares:N0} → 換發 {buy.Shares:N0} 股)";
                buy.SkipReason = $"{z.Date} 減資換發的新股，已併入減資列 (換發後股數 {buy.Shares:N0})，不另記買進";
            }
        }

        public async Task<HoldingImportSummary> SaveAsync(IReadOnlyList<HoldingImportRow> rows)
        {
            int imported = 0;
            var problems = new List<string>();
            double factor = await _trades.GetFeeDiscountAsync();
            foreach (var g in rows.Where(r => r.Include && r.CanImport).GroupBy(r => r.StockId).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                // 預覽是新到舊；儲存要舊到新 (同日依 Order)
                var ordered = g.OrderBy(r => r.Date, StringComparer.Ordinal).ThenBy(r => r.Order).ToList();
                foreach (var r in ordered)
                {
                    if (r.Price is not >= 0) { problems.Add($"{r.StockId} {r.Date}：沒有價格，這檔從這列起未匯入。"); break; }
                    var (autoFee, autoTax) = HoldingPnl.DefaultCosts(r.StockId, r.Side, r.Shares, r.Price.Value, factor);
                    var trade = new HoldingTradeEntity
                    {
                        StockId = r.StockId, TradeDate = r.Date, Side = r.Side, Shares = r.Shares, Price = r.Price.Value,
                        Fee = r.Fee ?? autoFee,
                        FeeManual = r.Fee != null,
                        Tax = r.Side == "S" ? r.Tax ?? autoTax : 0,
                        Note = r.IsReduction ? ReductionNote : ImportNote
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

        public async Task<int> CountAllAsync() => (await _trades.GetAllAsync()).Count();

        public Task<int> DeleteAllAsync() => _trades.ClearAllAsync();
    }
}
