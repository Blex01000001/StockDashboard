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

        private long? _confirmDeleteId;
        private string? _editingExDate;
        private double _editingAmount;
        private bool _chartNeedsRender;
        private IJSObjectReference? _jsModule;

        // 輸入欄位下方顯示的預設手續費與稅 (空白時採用的值)
        public double? AutoFee => NewShares > 0 && NewPrice >= 0 && NewPrice != null ? HoldingPnl.DefaultCosts(StockId, NewSide, NewShares.Value, NewPrice.Value).Fee : null;
        public double? AutoTax => NewShares > 0 && NewPrice >= 0 && NewPrice != null ? HoldingPnl.DefaultCosts(StockId, NewSide, NewShares.Value, NewPrice.Value).Tax : null;

        protected override async Task OnInitializedAsync()
        {
            StockInput = StockId;
            await ReloadOverviewAsync();
            if (!string.IsNullOrEmpty(StockId)) await LoadStockAsync();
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
            _confirmDeleteId = null;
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
                var (autoFee, autoTax) = HoldingPnl.DefaultCosts(StockId, NewSide, NewShares.Value, NewPrice.Value);
                var trade = new HoldingTradeEntity
                {
                    StockId = StockId, TradeDate = NewDate, Side = NewSide, Shares = NewShares.Value, Price = NewPrice.Value,
                    Fee = NewSide == "O" ? 0 : NewFee ?? autoFee,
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

        private async Task DeleteAsync(long id)
        {
            Message = string.Empty;
            IsBusy = true;
            try
            {
                // 防呆：刪掉較早的買進會讓後面的賣出變成超賣，先擋下
                var problems = await Service.CheckChangeAsync(StockId, null, id);
                if (problems.Count > 0)
                {
                    Message = "未刪除：刪掉這筆會讓持股不足 — " + string.Join("；", problems) + "。請先刪除後面的賣出。";
                    _confirmDeleteId = null;
                    IsBusy = false;
                    return;
                }
                await Repository.DeleteAsync(id); _confirmDeleteId = null; await RefreshAsync();
            }
            catch (Exception ex) { Message = $"刪除失敗: {ex.Message}"; }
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
        public static string SideText(string side) => side switch { "B" => "買進", "S" => "賣出", _ => "期初庫存" };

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
