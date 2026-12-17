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
        public long? ActualShares { get; set; }

        // 券商手續費折數 (3.7 = 3.7 折；10 = 不打折)，換算成倍率存在 HoldingSetting
        public double FeeDiscountZhe { get; set; } = 3.7;
        private double FeeFactor => FeeDiscountZhe / 10;

        // 編輯中的交易 (表格該列改成輸入框)
        private long? _editId;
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
        private IJSObjectReference? _jsModule;

        // 輸入欄位下方顯示的預設手續費與稅 (空白時採用的值)
        public double? AutoFee => NewShares > 0 && NewPrice >= 0 && NewPrice != null ? HoldingPnl.DefaultCosts(StockId, NewSide, NewShares.Value, NewPrice.Value, FeeFactor).Fee : null;
        public double? AutoTax => NewShares > 0 && NewPrice >= 0 && NewPrice != null ? HoldingPnl.DefaultCosts(StockId, NewSide, NewShares.Value, NewPrice.Value, FeeFactor).Tax : null;

        protected override async Task OnInitializedAsync()
        {
            StockInput = StockId;
            await LoadFeeDiscountAsync();
            await ReloadOverviewAsync();
            if (!string.IsNullOrEmpty(StockId)) await LoadStockAsync();
        }

        private async Task LoadFeeDiscountAsync()
        {
            try { FeeDiscountZhe = Math.Round(await Repository.GetFeeDiscountAsync() * 10, 2); }
            catch (Exception ex) { Message = $"讀取手續費折數失敗: {ex.Message}"; }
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
            ActualShares = null;
            _editId = null;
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
                var (autoFee, autoTax) = HoldingPnl.DefaultCosts(StockId, NewSide, NewShares.Value, NewPrice.Value, FeeFactor);
                var trade = new HoldingTradeEntity
                {
                    StockId = StockId, TradeDate = NewDate, Side = NewSide, Shares = NewShares.Value, Price = NewSide == "D" ? 0 : NewPrice.Value,
                    Fee = NewSide is "O" or "R" or "D" ? 0 : NewFee ?? autoFee,
                    FeeManual = NewSide is not ("O" or "R" or "D") && NewFee != null,
                    Tax = NewSide == "S" ? NewTax ?? autoTax : 0,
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
            try { ok = await JSRuntime.InvokeAsync<bool>("confirm", $"確定刪除這筆交易？\n{t.TradeDate} {SideText(t.Side)} {t.Shares:N0} 股 @ {t.Price:N2}\n刪除後無法復原。"); }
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
            EditDate = t.TradeDate; EditSide = t.Side; EditShares = t.Shares; EditPrice = t.Price;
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
                double autoFee = HoldingPnl.DefaultCosts(StockId, EditSide, EditShares.Value, EditPrice.Value, FeeFactor).Fee;
                var trade = new HoldingTradeEntity
                {
                    Id = original.Id, StockId = original.StockId, TradeDate = EditDate,
                    Seq = EditDate == original.TradeDate ? _editSeq : 0,   // 改日期就排到新日期最後
                    Side = EditSide, Shares = EditShares.Value, Price = EditSide == "D" ? 0 : EditPrice.Value,
                    Fee = EditSide is "O" or "R" or "D" ? 0 : EditFee ?? autoFee,
                    FeeManual = EditSide is not ("O" or "R" or "D") && EditFee != null && EditFee != autoFee,   // 與自動值相同就仍視為自動 (之後跟著折數走)
                    Tax = EditSide == "S" ? EditTax ?? 0 : 0,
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
        public static string SideText(string side) => side switch { "B" => "買進", "S" => "賣出", "R" => "減資", "D" => "配股", _ => "期初庫存" };

        // ── 累積損益曲線：<div> 要先由 Blazor 畫出來，ECharts 才能繪圖 ──
        protected override async Task OnAfterRenderAsync(bool firstRender)
        {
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
    }
}
