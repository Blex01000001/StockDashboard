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
        public bool Margin { get; set; }                 // 融資買進／融資賣出 (借款依成數自動算，之後可在交易明細修改)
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
        /// <summary>減資買入那筆裡「不是換發、自己另外買」的股數；這些要使用者填實際成交金額 (CSV 的價格是券商換算的成本，不是這幾股的成交價)</summary>
        public long OrdinaryShares => Buy == null ? 0 : Math.Max(0, Buy.Shares - ExchangedShares);
        public double? OrdinaryAmount { get; set; }
        public double OrdinaryPrice => OrdinaryShares > 0 && OrdinaryAmount is >= 0 ? OrdinaryAmount.Value / OrdinaryShares : 0;
        public bool Active => Sell.CanImport;

        public string? Problem =>
            Buy == null ? null
            : ExchangedShares < 0 || ExchangedShares > Buy.Shares ? $"換發股數需在 0 ~ {Buy.Shares:N0} 之間"
            : ExchangedShares >= Sell.Shares ? $"換發股數需少於舊股 {Sell.Shares:N0} 股 (沒有註銷就不是減資)"
            : OrdinaryShares > 0 && OrdinaryAmount is not >= 0 ? $"請填另外買進的 {OrdinaryShares:N0} 股的成交金額"
            : null;

        public void SetBuy(HoldingImportRow? buy)
        {
            Buy = buy;
            Confirmed = false;
            OrdinaryAmount = null;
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

    public record ShortfallInfo(string StockId, string StockName, long Shares, string Date, string FirstSellDate);

    public class HoldingImportPreview
    {
        public List<ReductionPair> Pairs { get; init; } = new();
        /// <summary>股票清單裡找不到代號的商品名稱 (去重)；畫面讓使用者自己填代號後重新解析</summary>
        public List<string> UnknownNames { get; init; } = new();
        /// <summary>依 CSV 順序算下來會「賣超」的檔 (更早的買進不在檔內)；可補一筆期初庫存</summary>
        public List<ShortfallInfo> Shortfalls { get; init; } = new();
        /// <summary>還沒確認的減資配對數；大於 0 時不能匯入</summary>
        /// <summary>要匯入、但還沒填價格的列數 (補的期初庫存要自己填每股成本)；大於 0 時不能匯入</summary>
        public int MissingPrices => Rows.Count(r => r.Include && r.CanImport && r.Price is not >= 0 && !r.IsReductionBuy);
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

        /// <summary>預覽的持股檢查：把資料庫已有的交易加上這次要匯入的列，找出哪幾檔會賣超、缺幾股，結果寫入 preview.Shortfalls</summary>
        Task FindShortfallsAsync(HoldingImportPreview preview);

        /// <summary>為缺股的檔補一筆「期初庫存」列 (日期 = 該檔最早交易前一天，成本要使用者自己填)</summary>
        void AddOpening(HoldingImportPreview preview, ShortfallInfo info);

        /// <summary>把使用者手動填的 商品名稱 → 代號 存進名稱表 (之後比對得到、持股頁也有名稱)</summary>
        Task SaveManualNamesAsync(IReadOnlyDictionary<string, string> codeByName);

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
        public const string StockDividendNote = "券商CSV匯入(配股)";
        public const string OpeningNote = "券商CSV匯入(補期初庫存，成本請確認)";
        public const double ReductionRefundPerShare = 10;
        /// <summary>CSV 沒有借款金額：融資買進先依 6 成估算 (上市櫃一般股票的融資成數)，實際金額可在交易明細修改</summary>
        public const double MarginLoanRatio = 0.6;
        private readonly IHoldingTradeRepository _trades;
        private readonly IHoldingPnlService _pnl;
        private readonly IStockNameRepository _names;
        private readonly IStockDividendRepository _dividends;

        public HoldingImportService(IHoldingTradeRepository trades, IHoldingPnlService pnl, IStockNameRepository names, IStockDividendRepository dividends)
        {
            _trades = trades;
            _pnl = pnl;
            _names = names;
            _dividends = dividends;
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
                row.Margin = BrokerCsvParser.IsMargin(r.Kind);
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
                    else
                    {
                        // 價格 0 的買進 = 公司配發的股票：預設不匯入 (配股由除權息資料自動計算)；使用者可勾選改成以這筆實際股數為準
                        row.Side = "D"; row.Memo = "配股 (價格 0)"; row.Include = false; row.Price = 0;
                    }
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
                var existingCut = existing.FirstOrDefault(t => t.Side == "R" && t.TradeDate == z.Date);
                if (existingCut != null)
                {
                    // 這天的減資已經匯入過：賣出列略過，換發新股的買進列也要略過 (它已併入減資，再匯入會讓股數重複)
                    z.SkipReason = "已存在 (這天已有減資紀錄)";
                    long exchanged = z.Shares - existingCut.Shares;
                    var dup = cands.FirstOrDefault(b => b.Shares == exchanged)
                        ?? cands.Where(b => b.Shares < z.Shares).OrderBy(b => Math.Abs(Days(b) - 7)).ThenBy(b => b.Order).FirstOrDefault();
                    if (dup != null)
                    {
                        dup.SkipReason = $"{z.Date} 減資換發的新股，已併入既有的減資紀錄，不再匯入";
                        used.Add(dup);
                    }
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

        /// <summary>
        /// 預覽的一列 → 要存進資料庫的交易 (null = 這列不產生交易，例如全部是換發的減資買入)。
        /// 儲存與「缺股檢查」共用；Price 沒填時以 0 計 (只有儲存前會另外擋掉)。
        /// </summary>
        private static HoldingTradeEntity? ToTrade(HoldingImportRow r, double factor)
        {
            long shares = r.Shares;
            bool reduction = r.IsReduction;
            if (r.IsReductionBuy && r.Pair!.Sell.Include)
            {
                shares = r.Shares - r.Pair.ExchangedShares;
                if (shares <= 0) return null;
            }
            string side = reduction ? "R" : r.Side;
            if (reduction) shares = r.Pair!.Cancelled;
            double price = r.Price ?? 0;
            if (r.IsReductionBuy && r.Pair!.Sell.Include) price = r.Pair.OrdinaryPrice;   // 另外買進的股數：用使用者填的成交金額 ÷ 股數
            var (autoFee, autoTax) = HoldingPnl.DefaultCosts(r.StockId, side, shares, price, factor);
            return new HoldingTradeEntity
            {
                StockId = r.StockId, TradeDate = r.Date, Side = side, Shares = shares, Price = price,
                Fee = reduction ? 0 : r.Fee ?? autoFee,
                FeeManual = !reduction && r.Fee != null,
                Tax = side == "S" ? r.Tax ?? autoTax : 0,
                Margin = r.Margin && !reduction && side is "B" or "S",
                Loan = r.Margin && !reduction && side == "B" ? Math.Round(shares * price * MarginLoanRatio) : 0,
                Note = reduction ? ReductionNote : side == "O" ? OpeningNote : side == "D" ? StockDividendNote : ImportNote
            };
        }

        public async Task FindShortfallsAsync(HoldingImportPreview preview)
        {
            preview.Shortfalls.Clear();
            double factor = await _trades.GetFeeDiscountAsync();
            var noPrice = new[] { ("9999-12-31", 1.0) };
            foreach (var g in preview.Rows.Where(r => r.Include && r.CanImport && r.StockId.Length > 0).GroupBy(r => r.StockId).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var ordered = g.OrderBy(r => r.Date, StringComparer.Ordinal).ThenBy(r => r.Order).ToList();
                var existing = (await _trades.GetByStockIdAsync(g.Key)).ToList();
                var added = ordered.Select(r => ToTrade(r, factor)).Where(t => t != null).Select(t => t!).ToList();
                string firstDate = existing.Select(t => t.TradeDate).Concat(added.Select(t => t.TradeDate)).Min(StringComparer.Ordinal)!;
                var policies = await _dividends.GetByStockIdAsync(g.Key);
                long opening = 0;
                string? firstShort = null;
                for (int i = 0; i < 6; i++)   // 補上缺的股數再算一次，直到不再賣超 (連續幾次賣超會逐次累加)
                {
                    var all = existing.Concat(added).ToList();
                    if (opening > 0) all.Add(new HoldingTradeEntity { StockId = g.Key, TradeDate = DateTime.ParseExact(firstDate, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(-1).ToString("yyyy-MM-dd"), Side = "O", Shares = opening, Price = 1 });
                    var res = HoldingPnl.Calculate(all, policies, Array.Empty<HoldingDividendOverrideEntity>(), noPrice);
                    var bad = res.Trades.FirstOrDefault(t => t.Warning != null && t.Trade.Side is "S" or "R");
                    if (bad == null) break;
                    firstShort ??= bad.Trade.TradeDate;
                    long held = res.Trades.TakeWhile(t => t != bad).LastOrDefault()?.SharesAfter ?? 0;
                    opening += Math.Max(1, bad.Trade.Shares - held);
                }
                if (opening > 0)
                    preview.Shortfalls.Add(new ShortfallInfo(g.Key, ordered[0].StockName, opening, firstDate, firstShort ?? firstDate));
            }
        }

        public void AddOpening(HoldingImportPreview preview, ShortfallInfo info)
        {
            string date = DateTime.ParseExact(info.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(-1).ToString("yyyy-MM-dd");
            preview.Rows.Add(new HoldingImportRow
            {
                StockId = info.StockId, StockName = info.StockName, Date = date, Side = "O", Shares = info.Shares,
                Memo = "期初庫存 (補)", OriginalMemo = "期初庫存 (補)", Price = null, Order = 0
            });
            var sorted = preview.Rows.OrderByDescending(r => r.Date, StringComparer.Ordinal).ThenByDescending(r => r.Order).ToList();
            preview.Rows.Clear();
            preview.Rows.AddRange(sorted);
        }

        public async Task SaveManualNamesAsync(IReadOnlyDictionary<string, string> codeByName)
        {
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            var list = codeByName.Where(kv => !string.IsNullOrWhiteSpace(kv.Value) && !string.IsNullOrWhiteSpace(kv.Key))
                .Select(kv => new StockNameEntity { StockId = kv.Value.Trim().ToUpperInvariant(), StockName = kv.Key.Trim(), Market = "MANUAL", UpdatedAt = now })
                .GroupBy(e => e.StockId).Select(g => g.First()).ToList();
            if (list.Count > 0) await _names.UpsertStocksAsync(list);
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
                int done = 0;
                for (int i = 0; i < ordered.Count; i++)
                {
                    var r = ordered[i];
                    var trade = ToTrade(r, factor);
                    if (trade == null) { done++; continue; }
                    if (r.Price is not >= 0) { problems.Add($"{r.StockId} {r.Date}：{(r.Side == "O" ? "補的期初庫存還沒填每股成本" : "沒有價格")}，這檔已匯入前 {done} 列，這列起 (共 {ordered.Count - i} 列) 未匯入。請在下表填好再匯入。"); break; }
                    // 沿用手動新增的防呆：賣超就停下這一檔 (後面的列會連帶算錯)
                    var check = await _pnl.CheckChangeAsync(r.StockId, trade, null);
                    if (check.Count > 0) { problems.Add($"{r.StockId} {r.StockName} {r.Date}：{string.Join("；", check)}。這檔已匯入前 {done} 列，這列起 (共 {ordered.Count - i} 列) 未匯入；可在預覽上方補期初庫存後重新匯入。"); break; }
                    await _trades.AddAsync(trade);
                    imported++; done++;
                }
            }
            return new HoldingImportSummary(imported, problems);
        }

        public async Task<int> CountAllAsync() => (await _trades.GetAllAsync()).Count();

        public Task<int> DeleteAllAsync() => _trades.ClearAllAsync();
    }
}
