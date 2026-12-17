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
        public string OriginalMemo { get; set; } = string.Empty;
        public ReductionPair? Pair { get; set; }         // 價格 0 的賣出 (減資賣出) 與它猜的換發買入；需使用者確認
        /// <summary>這列是「減資賣出」(已配到換發買入)：儲存時變成一筆減資 (R)，價格欄 = 每股退還股款</summary>
        public bool IsReduction => Pair != null && Pair.Sell == this && Pair.Buy != null;
        public bool IsReductionBuy => Pair != null && Pair.Buy == this;
        public bool Include { get; set; } = true;
        public int Order { get; set; }                   // 同一天內的先後 (小的先)，儲存時依此排序
        public bool CanImport => SkipReason == null;
    }

    /// <summary>
    /// 券商把減資記成「現股賣出、價格 0」(整批舊股註銷)，換發新股上市日之後再出現一筆「現股買進」(換發後股數)。
    /// 程式只能猜哪一筆買進是換發 (期間可能有自己的買進)，所以猜好後必須由使用者確認：可換成別筆、標成「不是減資」，
    /// 或把買進拆開 (ExchangedShares = 其中屬於換發的股數，其餘當一般買進)。
    /// 儲存時：註銷股數 = 賣出股數 − ExchangedShares，記成一筆減資 (R)；買進列只記 (股數 − ExchangedShares)。
    /// </summary>
    public class ReductionPair
    {
        public const int WindowDays = 30;
        public HoldingImportRow Sell { get; init; } = null!;
        public List<HoldingImportRow> Candidates { get; init; } = new();
        public HoldingImportRow? Buy { get; private set; }     // null = 不是減資
        public long ExchangedShares { get; set; }
        public bool Confirmed { get; set; }
        public long Cancelled => Sell.Shares - ExchangedShares;
        public bool Active => Sell.CanImport;

        public string? Problem =>
            Buy == null ? null
            : ExchangedShares < 0 || ExchangedShares > Buy.Shares ? $"換發股數需在 0 ~ {Buy.Shares:N0} 之間"
            : ExchangedShares >= Sell.Shares ? $"換發股數需少於舊股 {Sell.Shares:N0} 股 (沒有註銷就不是減資)"
            : null;

        public void SetBuy(HoldingImportRow? buy)
        {
            Buy = buy;
            Confirmed = false;
            foreach (var c in Candidates) c.Memo = c.OriginalMemo;
            if (buy == null)
            {
                Sell.Memo = $"{Sell.OriginalMemo} (價格 0，非減資)";
                Sell.Price = 0;
                return;
            }
            ExchangedShares = Math.Min(buy.Shares, Sell.Shares - 1);
            Sell.Memo = "減資賣出";
            Sell.Price = HoldingImportService.ReductionRefundPerShare;
            Sell.Fee = 0; Sell.Tax = 0;
            buy.Memo = "減資買入";
        }
    }

    public class HoldingImportPreview
    {
        public List<ReductionPair> Pairs { get; init; } = new();
        /// <summary>股票清單裡找不到代號的商品名稱 (去重)；畫面讓使用者自己填代號後重新解析</summary>
        public List<string> UnknownNames { get; init; } = new();
        /// <summary>還沒確認的減資配對數；大於 0 時不能匯入</summary>
        public int PendingPairs => Pairs.Count(p => p.Active && (!p.Confirmed || p.Problem != null));
        public List<HoldingImportRow> Rows { get; init; } = new();
        public List<string> Warnings { get; init; } = new();
    }

    public record HoldingImportSummary(int Imported, List<string> Problems);

    public interface IHoldingImportService
    {
        /// <summary>把解析好的券商 CSV 列變成預覽：商品名稱對應代號、標出已存在或看不懂的列；價格用 CSV 的成交價格</summary>
        /// <param name="codeByName">使用者手動指定的 商品名稱 → 代號 (股票清單只有上市股票，上櫃與債券 ETF 查不到名稱時用)</param>
        Task<HoldingImportPreview> BuildPreviewAsync(IReadOnlyList<BrokerCsvRow> rows, IReadOnlyDictionary<string, string>? codeByName = null);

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

        public async Task<HoldingImportPreview> BuildPreviewAsync(IReadOnlyList<BrokerCsvRow> rows, IReadOnlyDictionary<string, string>? codeByName = null)
        {
            var preview = new HoldingImportPreview();
            if (rows.Count == 0) return preview;

            var byName = (await _names.GetAllStocksAsync())
                .Where(s => !string.IsNullOrWhiteSpace(s.StockName))
                .GroupBy(s => Norm(s.StockName)).ToDictionary(g => g.Key, g => g.Select(s => s.StockId).Distinct().ToList());

            var rowsByStock = new Dictionary<string, List<HoldingImportRow>>();
            foreach (var r in rows)
            {
                var row = new HoldingImportRow { StockName = r.Name, Date = r.Date, Shares = r.Shares, Memo = r.Kind, OriginalMemo = r.Kind, Price = r.Price, Order = r.Order };
                string? side = BrokerCsvParser.SideOf(r.Kind);
                if (side != null) row.Side = side;
                var manual = codeByName != null && codeByName.TryGetValue(r.Name, out var mc) && !string.IsNullOrWhiteSpace(mc) ? mc.Trim().ToUpperInvariant() : null;
                List<string>? ids = null;
                if (manual != null) ids = new List<string> { manual };
                else byName.TryGetValue(Norm(r.Name), out ids);
                if (ids == null)
                {
                    if (!preview.UnknownNames.Contains(r.Name)) preview.UnknownNames.Add(r.Name);
                    row.SkipReason = $"找不到名稱「{r.Name}」對應的代號 (股票清單沒有，上櫃股票與債券 ETF 常見；請在上方填代號)";
                }
                else if (ids.Count > 1) row.SkipReason = $"名稱「{r.Name}」對應多個代號 ({string.Join("、", ids)})，無法判斷";
                else row.StockId = ids[0];
                if (row.SkipReason == null && r.Price <= 0)
                {
                    if (side == "S") { /* 價格 0 的賣出：可能是減資，下面和之後的買進配對 (保留原始列，由使用者確認) */ }
                    else row.SkipReason = "成交價格為 0 的買進 (多半是配股；配股股數由除權息資料自動計算，不重複匯入)，未匯入";
                }
                if (row.SkipReason == null && side == null) row.SkipReason = $"看不懂的交易別「{r.Kind}」，未匯入";
                preview.Rows.Add(row);
            }

            foreach (var g in preview.Rows.Where(r => r.StockId.Length > 0 && r.CanImport).GroupBy(r => r.StockId))
            {
                var existing = (await _trades.GetByStockIdAsync(g.Key)).ToList();
                PairReductions(g.OrderBy(r => r.Date, StringComparer.Ordinal).ThenBy(r => r.Order).ToList(), existing, preview);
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

        /// <summary>價格 0 的賣出 → 在之後 30 天內的買進中猜哪一筆是換發新股 (優先股數比舊股少、日期離 7 天後最近)，等使用者確認</summary>
        private static void PairReductions(List<HoldingImportRow> chrono, List<HoldingTradeEntity> existing, HoldingImportPreview preview)
        {
            var used = new HashSet<HoldingImportRow>();
            foreach (var z in chrono.Where(r => r.Side == "S" && r.Price == 0 && r.CanImport && r.Pair == null))
            {
                var zDate = DateTime.ParseExact(z.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                double Days(HoldingImportRow b) => (DateTime.ParseExact(b.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture) - zDate).TotalDays;
                var cands = chrono.Where(b => b.Side == "B" && b.CanImport && b.Price > 0 && !used.Contains(b)
                    && Days(b) >= 0 && Days(b) <= ReductionPair.WindowDays).ToList();
                if (cands.Count == 0)
                {
                    z.SkipReason = "價格 0 的賣出，但 30 天內找不到換發新股的買進列，無法判斷註銷股數，未匯入 (可手動新增「減資」)";
                    continue;
                }
                if (existing.Any(t => t.Side == "R" && t.TradeDate == z.Date))
                {
                    z.SkipReason = "已存在 (這天已有減資紀錄)";
                    continue;
                }
                var pair = new ReductionPair { Sell = z, Candidates = cands };
                z.Pair = pair;
                foreach (var c in cands) c.Pair = pair;
                var guess = cands.Where(b => b.Shares < z.Shares).OrderBy(b => Math.Abs(Days(b) - 7)).ThenBy(b => b.Order).FirstOrDefault();
                pair.SetBuy(guess);
                if (guess != null) used.Add(guess);
                preview.Pairs.Add(pair);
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
                // 還沒確認的減資配對：整檔不匯入 (配對錯了會讓股數與成本都錯)
                var pending = ordered.Select(r => r.Pair).Where(p => p != null && p.Active && (!p.Confirmed || p.Problem != null)).Distinct().FirstOrDefault();
                if (pending != null) { problems.Add($"{g.Key} {pending.Sell.Date}：減資配對還沒確認，這檔未匯入。"); continue; }
                foreach (var r in ordered)
                {
                    // 減資買入：只記「股數 − 換發股數」的部分 (其餘屬於換發的新股，已併入減資)；全部都是換發就不記買進
                    long shares = r.Shares;
                    if (r.IsReductionBuy && r.Pair!.Sell.Include)
                    {
                        shares = r.Shares - r.Pair.ExchangedShares;
                        if (shares <= 0) continue;
                    }
                    if (r.Price is not >= 0) { problems.Add($"{r.StockId} {r.Date}：沒有價格，這檔從這列起未匯入。"); break; }
                    bool reduction = r.IsReduction;
                    string side = reduction ? "R" : r.Side;
                    if (reduction) shares = r.Pair!.Cancelled;
                    var (autoFee, autoTax) = HoldingPnl.DefaultCosts(r.StockId, side, shares, r.Price.Value, factor);
                    var trade = new HoldingTradeEntity
                    {
                        StockId = r.StockId, TradeDate = r.Date, Side = side, Shares = shares, Price = r.Price.Value,
                        Fee = reduction ? 0 : r.Fee ?? autoFee,
                        FeeManual = !reduction && r.Fee != null,
                        Tax = side == "S" ? r.Tax ?? autoTax : 0,
                        Note = reduction ? ReductionNote : ImportNote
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
