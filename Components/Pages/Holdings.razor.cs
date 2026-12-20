using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services;

namespace StockDashboard.Components.Pages
{
    /// <summary>/holdings：持股損益 (交易輸入、單檔損益、持股總覽)</summary>
    public partial class Holdings : ComponentBase, IAsyncDisposable
    {
        [Inject] private IHoldingTradeRepository Repository { get; set; } = default!;
        [Inject] private IHoldingPnlService Service { get; set; } = default!;
        [Inject] private IStockNameRepository NameRepository { get; set; } = default!;
        [Inject] private HoldingsState State { get; set; } = default!;
        [Inject] private IJSRuntime JSRuntime { get; set; } = default!;

        public List<HoldingOverviewRow> Overview { get; private set; } = new();
        public Dictionary<string, string> Names { get; private set; } = new();
        public HoldingResult? Result { get; private set; }

        // ── 資產變化圖 (整個投資組合，逐日重建) ──
        public HoldingAssetHistory? AssetHistory { get; private set; }
        public string AssetMode { get; private set; } = "assets";   // assets 總資產／market 持股市值／pnl 總損益
        public string AssetRange { get; private set; } = "all";     // 1m／3m／1y／all
        public string AssetScope { get; private set; } = string.Empty;   // 空白＝全部持股，否則單檔代號
        public bool AssetStack { get; private set; }
        private static readonly (string, string)[] AssetModes = { ("assets", "總資產"), ("market", "持股市值"), ("pnl", "總損益") };
        private static readonly (string, string)[] AssetRanges = { ("1m", "1M"), ("3m", "3M"), ("1y", "1Y"), ("all", "全部") };
        private static string AssetHintOf(string mode) => mode switch
        {
            "market" => "當天手上股票的收盤市值；賣股或出清時會往下掉",
            "pnl" => "總損益 = 已實現 + 未實現 + 累積股利 − 融資利息（分層堆疊，黃線為合計，右側副座標軸為總損益 %（總損益 ÷ 累計買進自備款，和上方報酬率一致）；與總資產 − 淨投入本金相同）",
            _ => "總資產（黃線）= 持股市值 + 累積已領股利（有融資時再扣掉未還借款與利息）；分層堆疊，有融資時融資疊在市值上，頂端會高過總資產。虛線為淨投入本金 = 累計買進 − 累計賣出（賣股就當作把錢領回來）",
        };
        // 0050 定期定額對照組：金額空白＝自動算成「期末總資產與實際相同」的每月金額；開關與金額存在 HoldingsState，換頁再回來還在
        public string BenchStock { get => State.BenchStock; private set => State.BenchStock = value; }   // 對照組 ETF 代號
        public string BenchMode { get => State.BenchMode; private set => State.BenchMode = value; }   // off／dca 定期定額／mirror 同日同額改買
        public double? DcaManual { get => State.DcaAmount; private set => State.DcaAmount = value; }
        /// <summary>目前實際最後一天的總資產 ÷ 每月 1 元的期末市值 = 達到相同資產所需的每月金額</summary>
        private double? DcaEqualAmount
        {
            get
            {
                if (AssetHistory is not { Dca: { } u } h) return null;
                double end = u.Value[^1];
                return end > 0 ? h.Total.TotalAssets(h.Dates.Count - 1) / end : null;
            }
        }
        public double? DcaAmount => DcaManual ?? DcaEqualAmount;
        private bool DcaVisible => AssetHistory != null && (AssetHistory.Dca != null || AssetHistory.Mirror != null || BenchStock != HoldingPnlService.BenchmarkStockId) && AssetScope == "" && AssetMode != "market";
        private async Task SetBenchStockAsync(ChangeEventArgs e)
        {
            BenchStock = e.Value?.ToString() ?? HoldingPnlService.BenchmarkStockId;
            try { AssetHistory = await Service.GetAssetHistoryAsync(BenchStock); RequestAssetRender(); }
            catch (Exception ex) { Message = $"讀取資產變化失敗: {ex.Message}"; }
        }
        private void SetBenchMode(ChangeEventArgs e) { BenchMode = e.Value?.ToString() ?? "off"; RequestAssetRender(); }
        private void SetDcaAmount(ChangeEventArgs e)
        {
            DcaManual = double.TryParse(e.Value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;
            RequestAssetRender();
        }
        private void ResetDca() { DcaManual = null; RequestAssetRender(); }
        private void RequestAssetRender() => _assetsNeedRender = true;
        private void SetAssetMode(string m) { AssetMode = m; RequestAssetRender(); }
        private void SetAssetRange(string r) { AssetRange = r; RequestAssetRender(); }
        private void SetAssetScope(ChangeEventArgs e) { AssetScope = e.Value?.ToString() ?? string.Empty; RequestAssetRender(); }
        private void ToggleAssetStack(ChangeEventArgs e) { AssetStack = e.Value is true; RequestAssetRender(); }
        public string StockInput { get; set; } = string.Empty;
        private bool _showClosed;   // 已出清的股票預設收折
        private List<HoldingOverviewRow> ClosedRows => Overview.Where(o => o.Summary.Shares == 0).ToList();

        public string StockId { get => State.StockId; private set => State.StockId = value; }
        public string StockName { get; private set; } = string.Empty;
        public string Message { get; private set; } = string.Empty;
        public bool IsBusy { get; private set; }

        public string NewDate { get; set; } = DateTime.Today.ToString("yyyy-MM-dd");
        public string NewSide { get; set; } = "B";
        public long? NewShares { get; set; }
        public double? NewPrice { get; set; }
        public double? NewFee { get; set; }
        public double? NewTax { get; set; }
        public string NewNote { get; set; } = string.Empty;
        /// <summary>動作下拉選單的值：MB 融資買進、MS 融資賣出，其餘與 Side 相同 → 轉回 Side (B／S…)</summary>
        public static string BaseSide(string v) => v switch { "MB" => "B", "MS" => "S", _ => v };
        public static bool IsMargin(string v) => v is "MB" or "MS";

        // 券商手續費折數 (3.7 = 3.7 折；10 = 不打折)，換算成倍率存在 HoldingSetting
        public double FeeDiscountZhe { get; set; } = 3.7;
        // 融資年利率 (%，4.5 = 4.5%)，算借款利息用
        public double MarginRatePct { get; set; } = 4.5;
        // 融資成數 (%，60 = 6 成)：融資買進的借款 = 成交金額 × 成數，自動計算
        public double MarginRatioPct { get; set; } = 60;
        private double FeeFactor => FeeDiscountZhe / 10;

        // 編輯中的交易 (表格該列改成輸入框)
        private long? _editId;
        // 交易明細底部的「新增一筆」列是否展開成輸入欄位
        private bool _adding;
        // 交易明細預設只顯示最近 10 筆，其餘收折
        private const int RecentTradeCount = 10;
        private bool _showAllTrades;
        private int HiddenTradeCount => Math.Max(0, (Result?.Trades.Count ?? 0) - RecentTradeCount);
        private IEnumerable<HoldingTradeRow> VisibleTrades =>
            Result is null ? [] : _showAllTrades ? Result.Trades : Result.Trades.Skip(HiddenTradeCount);
        private int _editSeq;
        public string EditDate { get; set; } = string.Empty;
        public string EditSide { get; set; } = "B";
        public long? EditShares { get; set; }
        public double? EditPrice { get; set; }
        public double? EditFee { get; set; }
        public double? EditTax { get; set; }
        public string EditNote { get; set; } = string.Empty;
        private string? _editingExDate;
        private double _editingAmount;
        private bool _chartNeedsRender;
        private bool _assetsNeedRender;
        private IJSObjectReference? _jsModule;

        // 輸入欄位下方顯示的預設手續費與稅 (空白時採用的值)
        public double? AutoFee => NewShares > 0 && NewPrice >= 0 && NewPrice != null ? HoldingPnl.DefaultCosts(StockId, BaseSide(NewSide), NewShares.Value, NewPrice.Value, FeeFactor).Fee : null;
        public double? AutoTax => NewShares > 0 && NewPrice >= 0 && NewPrice != null ? HoldingPnl.DefaultCosts(StockId, BaseSide(NewSide), NewShares.Value, NewPrice.Value, FeeFactor).Tax : null;

        protected override async Task OnInitializedAsync()
        {
            StockInput = StockId;
            await LoadFeeDiscountAsync();
            await ReloadOverviewAsync();
            if (!string.IsNullOrEmpty(StockId)) await LoadStockAsync();
        }

        private async Task LoadFeeDiscountAsync()
        {
            try
            {
                FeeDiscountZhe = Math.Round(await Repository.GetFeeDiscountAsync() * 10, 2);
                MarginRatePct = Math.Round(await Repository.GetMarginRateAsync() * 100, 3);
                MarginRatioPct = Math.Round(await Repository.GetMarginRatioAsync() * 100, 2);
            }
            catch (Exception ex) { Message = $"讀取手續費折數失敗: {ex.Message}"; }
        }

        public async Task SaveMarginRatioAsync(ChangeEventArgs e)
        {
            Message = string.Empty;
            if (!double.TryParse(e.Value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var pct) || pct < 0 || pct > 100)
            {
                Message = "融資成數請輸入 0～100 之間的數字（60 = 6 成）。";
                return;
            }
            IsBusy = true;
            try
            {
                MarginRatioPct = pct;
                await Repository.SetMarginRatioAsync(pct / 100);
                await RefreshAsync();
            }
            catch (Exception ex) { Message = $"儲存融資成數失敗: {ex.Message}"; }
            IsBusy = false;
        }

        public async Task SaveMarginRateAsync(ChangeEventArgs e)
        {
            Message = string.Empty;
            if (!double.TryParse(e.Value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var pct) || pct < 0 || pct > 30)
            {
                Message = "融資年利率請輸入 0～30 之間的數字（4.5 = 年利率 4.5%）。";
                return;
            }
            IsBusy = true;
            try
            {
                MarginRatePct = pct;
                await Repository.SetMarginRateAsync(pct / 100);
                await RefreshAsync();
            }
            catch (Exception ex) { Message = $"儲存融資利率失敗: {ex.Message}"; }
            IsBusy = false;
        }

        public async Task SaveFeeDiscountAsync(ChangeEventArgs e)
        {
            Message = string.Empty;
            if (!double.TryParse(e.Value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var zhe) || zhe <= 0 || zhe > 10)
            {
                Message = "手續費折數請輸入 0～10 之間的數字（2 = 2 折，10 = 不打折）。";
                return;
            }
            IsBusy = true;
            try
            {
                FeeDiscountZhe = zhe;
                await Repository.SetFeeDiscountAsync(zhe / 10);
                await RefreshAsync();
            }
            catch (Exception ex) { Message = $"儲存折數失敗: {ex.Message}"; }
            IsBusy = false;
        }

        private async Task ReloadOverviewAsync()
        {
            try
            {
                Overview = await Service.GetOverviewAsync();
                Names = await NameRepository.GetStockNamesOrEmptyAsync(Overview.Select(o => o.StockId));
            }
            catch (Exception ex) { Message = $"讀取持股總覽失敗: {ex.Message}"; }
            try
            {
                AssetHistory = await Service.GetAssetHistoryAsync(BenchStock);
                if (AssetScope != "" && AssetHistory.Stocks.All(x => x.Key != AssetScope)) AssetScope = string.Empty;
                RequestAssetRender();
            }
            catch (Exception ex) { Message = $"讀取資產變化失敗: {ex.Message}"; }
        }

        private async Task LoadStockAsync()
        {
            try
            {
                Result = await Service.GetStockAsync(StockId);
                StockName = await NameRepository.GetStockNameOrNullAsync(StockId) ?? string.Empty;
                _chartNeedsRender = true;
            }
            catch (Exception ex) { Message = $"讀取 {StockId} 失敗: {ex.Message}"; Result = null; }
        }

        public async Task SelectAsync(string? stockId)
        {
            string id = (stockId ?? string.Empty).Trim().ToUpperInvariant();
            if (id.Length == 0) { Message = "請輸入股票代號。"; return; }
            Message = string.Empty;
            IsBusy = true;
            StockId = id;
            StockInput = id;
            _editId = null;
            _adding = false;
            _showAllTrades = false;
            _editingExDate = null;
            await LoadStockAsync();
            IsBusy = false;
        }

        private async Task OnStockKeyDown(KeyboardEventArgs e)
        {
            if (e.Key == "Enter") await SelectAsync(StockInput);
        }

        public async Task AddAsync()
        {
            Message = string.Empty;
            if (!DateTime.TryParseExact(NewDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) { Message = "請選擇有效的日期。"; return; }
            if (NewShares is not > 0) { Message = "股數必須大於 0。"; return; }
            if (NewPrice is not >= 0) { Message = "請輸入價格。"; return; }
            IsBusy = true;
            try
            {
                string side = BaseSide(NewSide);
                var (autoFee, autoTax) = HoldingPnl.DefaultCosts(StockId, side, NewShares.Value, NewPrice.Value, FeeFactor);
                var trade = new HoldingTradeEntity
                {
                    StockId = StockId, TradeDate = NewDate, Side = side, Shares = NewShares.Value, Price = side == "D" ? 0 : NewPrice.Value,
                    Fee = side is "O" or "R" or "D" ? 0 : NewFee ?? autoFee,
                    FeeManual = side is not ("O" or "R" or "D") && NewFee != null,
                    Tax = side == "S" ? NewTax ?? autoTax : 0,
                    Margin = IsMargin(NewSide),
                    Note = string.IsNullOrWhiteSpace(NewNote) ? null : NewNote.Trim()
                };
                // 防呆：賣出超過當時持股 (只賣沒買、庫存變負) 不儲存
                var problems = await Service.CheckChangeAsync(StockId, trade, null);
                if (problems.Count > 0)
                {
                    Message = "未儲存：" + string.Join("；", problems) + "。請先補記買進或期初庫存，或檢查日期與股數。";
                    IsBusy = false;
                    return;
                }
                await Repository.AddAsync(trade);
                NewShares = null; NewFee = null; NewTax = null; NewNote = string.Empty;   // 日期與動作保留，方便連續輸入
                await RefreshAsync();
            }
            catch (Exception ex) { Message = $"新增失敗: {ex.Message}"; }
            IsBusy = false;
        }

        private async Task DeleteAsync(HoldingTradeEntity t)
        {
            Message = string.Empty;
            bool ok;
            try { ok = await JSRuntime.InvokeAsync<bool>("confirm", $"確定刪除這筆交易？\n{t.TradeDate} {SideText(t)} {t.Shares:N0} 股 @ {t.Price:N2}\n刪除後無法復原。"); }
            catch (JSDisconnectedException) { return; }
            if (!ok) return;
            IsBusy = true;
            try
            {
                // 防呆：刪掉較早的買進會讓後面的賣出變成超賣，先擋下
                var problems = await Service.CheckChangeAsync(StockId, null, t.Id);
                if (problems.Count > 0)
                {
                    Message = "未刪除：刪掉這筆會讓持股不足 — " + string.Join("；", problems) + "。請先刪除後面的賣出。";
                    IsBusy = false;
                    return;
                }
                await Repository.DeleteAsync(t.Id); _editId = null; await RefreshAsync();
            }
            catch (Exception ex) { Message = $"刪除失敗: {ex.Message}"; }
            IsBusy = false;
        }

        private void StartEdit(HoldingTradeEntity t)
        {
            _editId = t.Id; _editSeq = t.Seq;
            EditDate = t.TradeDate; EditSide = t.Margin ? "M" + t.Side : t.Side; EditShares = t.Shares; EditPrice = t.Price;
            EditFee = t.Fee; EditTax = t.Tax; EditNote = t.Note ?? string.Empty;
        }

        private async Task SaveEditAsync(HoldingTradeEntity original)
        {
            Message = string.Empty;
            if (!DateTime.TryParseExact(EditDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) { Message = "請選擇有效的日期。"; return; }
            if (EditShares is not > 0) { Message = "股數必須大於 0。"; return; }
            if (EditPrice is not >= 0) { Message = "請輸入價格。"; return; }
            IsBusy = true;
            try
            {
                string side = BaseSide(EditSide);
                double autoFee = HoldingPnl.DefaultCosts(StockId, side, EditShares.Value, EditPrice.Value, FeeFactor).Fee;
                var trade = new HoldingTradeEntity
                {
                    Id = original.Id, StockId = original.StockId, TradeDate = EditDate,
                    Seq = EditDate == original.TradeDate ? _editSeq : 0,   // 改日期就排到新日期最後
                    Side = side, Shares = EditShares.Value, Price = side == "D" ? 0 : EditPrice.Value,
                    Fee = side is "O" or "R" or "D" ? 0 : EditFee ?? autoFee,
                    Margin = IsMargin(EditSide),
                    FeeManual = side is not ("O" or "R" or "D") && EditFee != null && EditFee != autoFee,   // 與自動值相同就仍視為自動 (之後跟著折數走)
                    Tax = side == "S" ? EditTax ?? 0 : 0,
                    Note = string.IsNullOrWhiteSpace(EditNote) ? null : EditNote.Trim()
                };
                var problems = await Service.CheckChangeAsync(StockId, trade, original.Id);
                if (problems.Count > 0)
                {
                    Message = "未儲存：" + string.Join("；", problems) + "。請檢查日期與股數。";
                    IsBusy = false;
                    return;
                }
                await Repository.UpdateAsync(trade);
                _editId = null;
                await RefreshAsync();
            }
            catch (Exception ex) { Message = $"修改失敗: {ex.Message}"; }
            IsBusy = false;
        }

        private void StartOverride(HoldingDividendRow d) { _editingExDate = d.ExDate; _editingAmount = d.Cash; }

        private async Task SaveOverrideAsync(string exDate)
        {
            IsBusy = true;
            try
            {
                await Repository.SetOverrideAsync(new HoldingDividendOverrideEntity { StockId = StockId, ExDate = exDate, CashAmount = _editingAmount });
                _editingExDate = null;
                await RefreshAsync();
            }
            catch (Exception ex) { Message = $"儲存失敗: {ex.Message}"; }
            IsBusy = false;
        }

        private async Task ClearOverrideAsync(string exDate)
        {
            IsBusy = true;
            try { await Repository.DeleteOverrideAsync(StockId, exDate); await RefreshAsync(); }
            catch (Exception ex) { Message = $"還原失敗: {ex.Message}"; }
            IsBusy = false;
        }

        private async Task RefreshAsync()
        {
            await LoadStockAsync();
            await ReloadOverviewAsync();
        }

        // ── 顯示用格式 ──
        public static string Money(double v) => v.ToString("+#,0;-#,0;0");
        public static string Pct(double? v) => v == null ? "—" : v.Value.ToString("+0.00;-0.00;0.00") + "%";
        public static string PnlClass(double v) => v > 0 ? "up" : v < 0 ? "down" : "";   // 台股：賺紅賠綠
        public static string SideText(HoldingTradeEntity t) => t.Margin ? "融資" + SideText(t.Side) : SideText(t.Side);
        public static string SideText(string side) => side switch { "B" => "買進", "S" => "賣出", "R" => "減資", "D" => "配股", _ => "期初庫存" };

        // ── 累積損益曲線：<div> 要先由 Blazor 畫出來，ECharts 才能繪圖 ──
        protected override async Task OnAfterRenderAsync(bool firstRender)
        {
            if (_assetsNeedRender)
            {
                _assetsNeedRender = false;
                await RenderAssetsAsync();
            }
            await RenderAllocationAsync();
            if (!_chartNeedsRender) return;
            _chartNeedsRender = false;
            if (Result is not { Curve.Count: > 0 } r) return;
            try
            {
                _jsModule ??= await JSRuntime.InvokeAsync<IJSObjectReference>("import", AssetVersion.Module("./Components/Pages/Holdings.razor.js"));
                await _jsModule.InvokeVoidAsync("renderCurve", r.Curve.Select(p => p.Date), r.Curve.Select(p => p.Pnl));
                var sm = r.Summary;
                await _jsModule.InvokeVoidAsync("renderBreakdown", new[] { sm.Realized, sm.Unrealized, sm.Dividends });
            }
            catch (JSDisconnectedException) { }
            catch (Exception ex) { Message = $"圖表繪製失敗: {ex.Message}"; StateHasChanged(); }
        }

        /// <summary>持股總覽的市值占比圓餅（只含仍持有的股票）</summary>
        private async Task RenderAllocationAsync()
        {
            var items = Overview.Where(o => o.Summary.MarketValue > 0)
                .OrderByDescending(o => o.Summary.MarketValue)
                .Select(o => new { name = Names.TryGetValue(o.StockId, out var n) && !string.IsNullOrEmpty(n) ? n : o.StockId, value = o.Summary.MarketValue })
                .ToList();
            if (items.Count == 0) return;
            try
            {
                _jsModule ??= await JSRuntime.InvokeAsync<IJSObjectReference>("import", AssetVersion.Module("./Components/Pages/Holdings.razor.js"));
                await _jsModule.InvokeVoidAsync("renderAllocation", items);
            }
            catch (JSDisconnectedException) { }
            catch (Exception ex) { Message = $"圖表繪製失敗: {ex.Message}"; StateHasChanged(); }
        }

        /// <summary>依目前的口徑、期間、範圍切出要畫的資料交給 JS</summary>
        private async Task RenderAssetsAsync()
        {
            if (AssetHistory is not { Dates.Count: > 1 } h) return;
            try
            {
                var ser = AssetScope == "" ? h.Total : h.Stocks.FirstOrDefault(x => x.Key == AssetScope) ?? h.Total;
                // 期間：從最後一天往前推；單檔時還沒開始持有的日子 (投入與市值皆 0) 不畫
                int start = 0;
                var lastDay = DateTime.ParseExact(h.Dates[^1], "yyyy-MM-dd", CultureInfo.InvariantCulture);
                DateTime? from = AssetRange switch { "1m" => lastDay.AddMonths(-1), "3m" => lastDay.AddMonths(-3), "1y" => lastDay.AddYears(-1), _ => null };
                if (from != null) start = Math.Max(0, h.Dates.FindIndex(d => string.CompareOrdinal(d, from.Value.ToString("yyyy-MM-dd")) >= 0));
                if (AssetScope != "")
                {
                    int firstHeld = Array.FindIndex(ser.Invested, v => v > 0);
                    if (firstHeld > start) start = firstHeld;
                }
                int n = h.Dates.Count - start;
                if (n < 1) return;
                double[] Cut(double[] a) => a.Skip(start).ToArray();
                var ta = Enumerable.Range(start, n).Select(i => Math.Round(ser.TotalAssets(i))).ToArray();
                var pnl = Enumerable.Range(start, n).Select(i => Math.Round(ser.Pnl(i))).ToArray();
                bool stack = AssetMode == "market" && AssetScope == "" && AssetStack;
                var stacks = h.Stocks.Where(_ => stack)
                    .Select(x => new { name = x.Key + (Names.TryGetValue(x.Key, out var nm) ? " " + nm : ""), data = Cut(x.MarketValue) }).ToArray();
                // 0050 定期定額對照組 (只在看整個投資組合時畫)：每月 1 元的模擬 × 每月金額
                object? dca = null;
                if (DcaVisible && BenchMode == "dca" && DcaAmount is { } amt && h.Dca is { } u)
                {
                    double[] Scale(double[] a) => a.Skip(start).Select(v => Math.Round(v * amt)).ToArray();
                    var dv = Scale(u.Value); var di = Scale(u.Invested);
                    dca = new { name = BenchStock + " 定期定額", value = dv, invested = di, pnl = dv.Zip(di, (x, y) => x - y).ToArray(), shares = u.Shares == null ? null : u.Shares.Skip(start).Select(v => Math.Round(v * amt, 2)).ToArray() };
                }
                else if (DcaVisible && BenchMode == "mirror" && h.Mirror is { } m)
                {
                    var mv = Cut(m.Assets).Select(v => Math.Round(v)).ToArray(); var mi = Cut(m.Invested).Select(v => Math.Round(v)).ToArray();
                    dca = new { name = BenchStock + " 同日同額改買", value = mv, invested = mi, pnl = mv.Zip(mi, (x, y) => x - y).ToArray(), shares = m.Shares == null ? null : Cut(m.Shares).Select(v => Math.Round(v, 2)).ToArray() };
                }
                _jsModule ??= await JSRuntime.InvokeAsync<IJSObjectReference>("import", AssetVersion.Module("./Components/Pages/Holdings.razor.js"));
                await _jsModule.InvokeVoidAsync("renderAssets", new
                {
                    dca,
                    mode = AssetMode,
                    dates = h.Dates.Skip(start).ToArray(),
                    market = Cut(ser.MarketValue).Select(v => Math.Round(v)).ToArray(),
                    invested = Cut(ser.Invested).Select(v => Math.Round(v)).ToArray(),
                    assets = ta,
                    dividends = Cut(ser.Dividends).Select(v => Math.Round(v)).ToArray(),
                    realized = Enumerable.Range(start, n).Select(i => Math.Round(ser.RealizedAt(i))).ToArray(),
                    unrealized = Enumerable.Range(start, n).Select(i => Math.Round(ser.Unrealized(i))).ToArray(),
                    pnlPct = Enumerable.Range(start, n).Select(i => ser.ReturnPct(i) is { } r ? (double?)Math.Round(r, 2) : null).ToArray(),
                    interest = Enumerable.Range(start, n).Select(i => Math.Round(ser.InterestAt(i))).ToArray(),
                    liability = ser.Liability.Any(v => v > 0) ? Cut(ser.Liability).Select(v => Math.Round(v)).ToArray() : null,
                    pnl,
                    stacks
                });
            }
            catch (JSDisconnectedException) { }
            catch (Exception ex) { Message = $"資產圖表繪製失敗: {ex.Message}"; StateHasChanged(); }
        }

        public async ValueTask DisposeAsync()
        {
            if (_jsModule == null) return;
            try { await _jsModule.InvokeVoidAsync("dispose"); await _jsModule.DisposeAsync(); }
            catch (JSDisconnectedException) { }
        }
    }

    /// <summary>持股損益頁的狀態 (Scoped)：切換頁面再回來時保留目前選的股票</summary>
    public class HoldingsState
    {
        public string StockId { get; set; } = string.Empty;
        /// <summary>資產變化圖：是否畫 0050 定期定額對照組、手動每月金額 (null＝自動算成與實際期末資產相同)</summary>
        public string BenchStock { get; set; } = "0050";
        public string BenchMode { get; set; } = "dca";
        public double? DcaAmount { get; set; }
    }
}
