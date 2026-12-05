using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StockDashboard.Models;
using StockDashboard.Models.Backtest;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services;
using StockDashboard.Services.Patterns;

namespace StockDashboard.Components.Pages
{
    public partial class Backtest : ComponentBase, IAsyncDisposable
    {
        private const int PageSize = 20;

        protected static readonly (ExitReason Reason, string Text)[] ExitLabels =
        {
            (ExitReason.Time, "持有滿天數"), (ExitReason.StopLoss, "停損"), (ExitReason.TakeProfit, "停利"),
            (ExitReason.TrailingStop, "移動停損"), (ExitReason.Opposite, "反向型態"), (ExitReason.Open, "未平倉")
        };

        [Inject] private IBacktestService BacktestService { get; set; } = default!;
        [Inject] private IScanRequestBuilder ScanRequestBuilder { get; set; } = default!;
        [Inject] private IJSRuntime JSRuntime { get; set; } = default!;

        // 畫面狀態 (回測自己的規則與結果) 與型態掃描頁的訊號設定，都放在 Scoped 服務中，切換頁面再回來時保留
        [Inject] protected BacktestState State { get; set; } = default!;
        [Inject] protected PatternScanState Scan { get; set; } = default!;

        protected bool IsRunning { get; private set; }
        private IJSObjectReference? _jsModule;
        private bool _chartsNeedRender;
        private List<BacktestTrade>? _sorted;

        // ── 回測 ──

        // 輸入框 → BacktestRules；有誤回傳錯誤訊息
        private bool TryGetRules(out BacktestRules rules, out string error)
        {
            rules = new BacktestRules();
            error = string.Empty;
            if (!State.HoldEnabled && !State.StopLossEnabled && !State.TakeProfitEnabled && !State.TrailingEnabled && !State.ExitOnOpposite)
            {
                error = "請至少啟用一個出場條件（持有天數、停損、停利、移動停損、反向型態），否則永遠不會出場。";
                return false;
            }

            // 出場條件：勾選的才生效，符合任一個就出場；至少要啟用一個，否則永遠不會出場
            rules.HoldDays = null;
            if (State.HoldEnabled)
            {
                if (!int.TryParse(State.HoldDays?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int hold) || hold < 1 || hold > PatternScanService.MaxHorizon)
                {
                    error = $"持有天數請輸入 1 ~ {PatternScanService.MaxHorizon} 的整數。";
                    return false;
                }
                rules.HoldDays = hold;
            }

            double? stop = null, target = null, trailing = null;
            if (State.StopLossEnabled && !TryPercent(State.StopLossPct, "停損", out stop, out error)) return false;
            if (State.TakeProfitEnabled && !TryPercent(State.TakeProfitPct, "停利", out target, out error)) return false;
            if (State.TrailingEnabled && !TryPercent(State.TrailingStopPct, "移動停損", out trailing, out error)) return false;
            if (stop >= 100 || trailing >= 100) { error = "停損與移動停損必須小於 100%。"; return false; }
            rules.StopLossPct = stop;
            rules.TakeProfitPct = target;
            rules.TrailingStopPct = trailing;
            rules.ExitOnOpposite = State.ExitOnOpposite;

            if (!double.TryParse(State.FeeDiscountText?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double discount) || discount < 0 || discount > 10)
            {
                error = "券商折扣請輸入 0 ~ 10（例如 2 = 兩折、10 = 無折扣）。";
                return false;
            }
            rules.FeeDiscount = discount / 10;

            if (State.SplitDate.Length > 0) rules.SplitDate = State.SplitDate;

            if (State.CapitalEnabled)
            {
                if (!double.TryParse(State.InitialCapital?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double capital) || capital <= 0)
                {
                    error = "本金請輸入大於 0 的金額。";
                    return false;
                }
                if (!double.TryParse(State.PositionPct?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double pct) || pct <= 0 || pct > 100)
                {
                    error = "每筆投入請輸入 0 ~ 100 的百分比。";
                    return false;
                }
                if (!int.TryParse(State.MaxPositions?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int max) || max < 1)
                {
                    error = "最多持股請輸入 1 以上的整數。";
                    return false;
                }
                rules.Capital = new CapitalRules { InitialCapital = capital, PositionPct = pct, MaxPositions = max, LotSize = State.LotMode == "lot" ? 1000 : 1 };
            }
            return true;
        }

        // 百分比：要大於 0
        private static bool TryPercent(string? text, string name, out double? value, out string error)
        {
            value = null;
            error = string.Empty;
            if (double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0 && v <= 1000) { value = v; return true; }
            error = $"{name}請輸入大於 0 的百分比（不想用請取消勾選）。";
            return false;
        }

        protected static string Dim(bool enabled) => enabled ? string.Empty : "dim";

        protected async Task RunAsync()
        {
            if (IsRunning) return;
            if (!TryGetRules(out var rules, out string error)) { State.Message = error; return; }

            var built = await ScanRequestBuilder.BuildAsync(Scan);
            if (built.Request is not { } request) { State.Message = built.Error ?? "訊號設定有誤。"; return; }

            IsRunning = true;
            State.Message = string.Empty;
            State.Result = null;
            _sorted = null;
            await ClearChartsAsync();
            StateHasChanged();
            await Task.Delay(30);   // SQLite 查詢實際上是同步完成的，先讓出執行緒讓「回測中」畫面更新

            try
            {
                State.Result = await BacktestService.RunAsync(request, rules);
                State.PageIndex = 0;
                _chartsNeedRender = true;
                if (State.Result.StocksWithoutData.Count > 0)
                    State.Message = $"以下股票在資料庫中沒有日線資料，請先至「API 資料更新」同步：{string.Join("、", State.Result.StocksWithoutData)}";
            }
            catch (Exception ex)
            {
                State.Result = null;
                State.Message = $"回測失敗: {ex.Message}";
            }
            finally
            {
                IsRunning = false;
            }
        }

        // ── 顯示輔助 ──

        protected static string Pct(double value) => (value > 0 ? "+" : "") + value.ToString("0.00", CultureInfo.InvariantCulture) + "%";
        protected static string Tone(double value) => value > 0 ? "ret-up" : value < 0 ? "ret-down" : "";
        protected static string ReasonText(ExitReason reason) => ExitLabels.First(l => l.Reason == reason).Text;

        // 小卡 →「K線技術圖表」頁，帶入訊號日 (同一連線內切換)
        protected string ChartLink(BacktestTrade t) =>
            $"stock-chart?id={Uri.EscapeDataString(t.StockId)}&date={Uri.EscapeDataString(t.SignalDate)}" + (Scan.Adjusted ? "&adj=1" : "");

        protected List<BacktestTrade> Sorted => _sorted ??= (State.Result?.Trades ?? new()).OrderBy(t => t, new TradeComparer(State.SortKey)).ToList();
        protected int TotalPages => (Sorted.Count + PageSize - 1) / PageSize;
        protected List<BacktestTrade> PagedTrades => Sorted.Skip(State.PageIndex * PageSize).Take(PageSize).ToList();

        private sealed class TradeComparer(string key) : IComparer<BacktestTrade>
        {
            public int Compare(BacktestTrade? x, BacktestTrade? y)
            {
                if (x == null || y == null) return 0;
                int c = key switch
                {
                    "date-asc" => string.CompareOrdinal(x.EntryDate, y.EntryDate),
                    "ret-desc" => y.NetReturnPct.CompareTo(x.NetReturnPct),
                    "ret-asc" => x.NetReturnPct.CompareTo(y.NetReturnPct),
                    _ => string.CompareOrdinal(y.EntryDate, x.EntryDate)
                };
                return c != 0 ? c : string.CompareOrdinal(x.StockId, y.StockId);
            }
        }

        protected void OnSortChanged(ChangeEventArgs e)
        {
            State.SortKey = e.Value?.ToString() ?? "date-desc";
            State.PageIndex = 0;
            _sorted = null;
        }

        protected void GoToPage(int page)
        {
            if (page >= 0 && page < TotalPages) State.PageIndex = page;
        }

        // ── 圖表：<div> 要先由 Blazor 畫出來，ECharts 才能在裡面繪圖，所以在 OnAfterRender 呼叫 JS ──

        protected override async Task OnAfterRenderAsync(bool firstRender)
        {
            if (firstRender && State.Result != null) _chartsNeedRender = true;   // 從其他頁回來時重畫
            if (!_chartsNeedRender || State.Result is not { } result) { _chartsNeedRender = false; return; }
            _chartsNeedRender = false;

            try
            {
                _jsModule ??= await JSRuntime.InvokeAsync<IJSObjectReference>("import", AssetVersion.Module("./Components/Pages/Backtest.razor.js"));
                if (result.Stats.Count > 0)
                    await _jsModule.InvokeVoidAsync("renderCharts", result.Equity.Select(p => p.Date), result.Equity.Select(p => p.Cumulative),
                        result.Histogram.Select(b => b.Label), result.Histogram.Select(b => b.Count), result.Histogram.Select(b => b.IsLoss));
                if (result.Capital is { Curve.Count: > 0 } cap)
                    await _jsModule.InvokeVoidAsync("renderCapital", cap.Curve.Select(p => p.Date), cap.Curve.Select(p => p.Cumulative), cap.InitialCapital);
            }
            catch (JSDisconnectedException) { }
            catch (Exception ex)
            {
                State.Message = $"圖表繪製失敗: {ex.Message}";
                StateHasChanged();
            }
        }

        private async Task ClearChartsAsync()
        {
            if (_jsModule == null) return;
            try { await _jsModule.InvokeVoidAsync("disposeAll"); }
            catch (JSDisconnectedException) { }
        }

        public async ValueTask DisposeAsync()
        {
            if (_jsModule == null) return;
            try
            {
                await _jsModule.InvokeVoidAsync("disposeAll");
                await _jsModule.DisposeAsync();
            }
            catch (JSDisconnectedException) { }   // 直接關閉分頁時連線已中斷
        }
    }
}
