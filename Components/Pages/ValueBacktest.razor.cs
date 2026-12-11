using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StockDashboard.Models;
using StockDashboard.Models.Backtest;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services;

namespace StockDashboard.Components.Pages
{
    /// <summary>/value-backtest：把潛力掃描 (股利 × EPS) 做成每年 Q4 進場的回測策略；圖表與 /backtest 共用 Backtest.razor.js</summary>
    public partial class ValueBacktest : ComponentBase, IAsyncDisposable
    {
        private const int PageSize = 20;

        protected static readonly (ExitReason Reason, string Text)[] ExitLabels =
        {
            (ExitReason.PriceTarget, "達賣出倍數"), (ExitReason.BeforeExDividend, "除息前賣出"), (ExitReason.Open, "未平倉")
        };

        [Inject] private IValueBacktestService Service { get; set; } = default!;
        [Inject] private IIndustryRepository IndustryRepository { get; set; } = default!;
        [Inject] private IJSRuntime JSRuntime { get; set; } = default!;
        [Inject] protected ValueBacktestState State { get; set; } = default!;

        protected List<IndustryOption> Industries { get; private set; } = new();
        protected bool IsRunning { get; private set; }
        private IJSObjectReference? _jsModule;
        private bool _chartsNeedRender;
        private List<BacktestTrade>? _sorted;

        protected override async Task OnInitializedAsync()
        {
            try { Industries = await IndustryRepository.GetIndustriesAsync(); }
            catch (Exception) { Industries = new(); }   // 沒有 StockList 時只是沒有產業選項
        }

        // ── 輸入框 → 設定；有誤回傳錯誤訊息 ──

        private static bool TryNumber(string? text, out double value) =>
            double.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

        // 空白 = 不限 (null)；有填但不是數字 = 錯誤
        private static bool TryOptional(string? text, string name, out double? value, out string error)
        {
            value = null;
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(text)) return true;
            if (TryNumber(text, out double v)) { value = v; return true; }
            error = $"{name}請輸入數字（留白 = 不限）。";
            return false;
        }

        private bool TryGetOptions(out ValueBacktestOptions options, out string error)
        {
            options = new ValueBacktestOptions();
            error = string.Empty;
            if (!TryNumber(State.BuyMultiple, out double buy) || buy <= 0) { error = "買進倍數請輸入大於 0 的數字（例如 22）。"; return false; }
            if (!TryNumber(State.SellMultiple, out double sell) || sell <= buy) { error = "賣出倍數請輸入大於買進倍數的數字（例如 30）。"; return false; }
            if (!int.TryParse(State.Years?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int years) || years < 1 || years > 30)
            { error = "N 年平均請輸入 1～30 的整數（預設 5）。"; return false; }
            if (!int.TryParse(State.EarlyDays?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int early) || early < 0 || early > 60)
            { error = "預估除息前天數請輸入 0 ~ 60 的整數。"; return false; }
            if (!TryOptional(State.PeMin, "本益比下限", out double? peMin, out error) || !TryOptional(State.PeMax, "本益比上限", out double? peMax, out error)) return false;
            if (peMin != null && peMax != null && peMin > peMax) { error = "本益比下限不可大於上限。"; return false; }
            if (!TryOptional(State.MinReturn, "報酬下限", out double? minReturn, out error) || !TryOptional(State.MaxReturn, "報酬上限", out double? maxReturn, out error)) return false;
            if (minReturn != null && maxReturn != null && minReturn > maxReturn) { error = "報酬下限不可大於上限。"; return false; }
            if (State.Scope == "custom" && string.IsNullOrWhiteSpace(State.CustomIds)) { error = "請輸入至少一檔股票代號。"; return false; }

            options.BuyMultiple = buy;
            options.SellMultiple = sell;
            options.Years = years;
            options.EarlyDays = early;
            options.ReturnMode = State.ReturnMode == "est" ? ValueReturnMode.EstimatedTtm : ValueReturnMode.AvgDividend;
            options.PeMin = peMin;
            options.PeMax = peMax;
            options.MinReturnPct = minReturn;
            options.MaxReturnPct = maxReturn;
            options.DateFrom = State.DateFrom.Length > 0 ? State.DateFrom : null;
            options.DateTo = State.DateTo.Length > 0 ? State.DateTo : null;
            return true;
        }

        // 成本、資金模擬、樣本切分；出場由策略決定，不使用持有天數／停損停利
        private bool TryGetRules(out BacktestRules rules, out string error)
        {
            rules = new BacktestRules { HoldDays = null };
            error = string.Empty;
            if (!TryNumber(State.FeeDiscountText, out double discount) || discount < 0 || discount > 10)
            { error = "券商折扣請輸入 0 ~ 10（例如 2 = 兩折、10 = 無折扣）。"; return false; }
            rules.FeeDiscount = discount / 10;
            if (State.SplitDate.Length > 0) rules.SplitDate = State.SplitDate;

            if (State.CapitalEnabled)
            {
                if (!TryNumber(State.InitialCapital, out double capital) || capital <= 0) { error = "本金請輸入大於 0 的金額。"; return false; }
                double pct = 10, amount = 0;
                int fixedShares = 0;
                if (State.Sizing == "amount")
                {
                    if (!TryNumber(State.PositionAmount, out amount) || amount <= 0) { error = "每筆投入金額請輸入大於 0 的數字。"; return false; }
                }
                else if (State.Sizing == "shares")
                {
                    if (!int.TryParse(State.PositionShares?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out fixedShares) || fixedShares < 1) { error = "每筆投入股數請輸入 1 以上的整數。"; return false; }
                }
                else if (!TryNumber(State.PositionPct, out pct) || pct <= 0 || pct > 100) { error = "每筆投入請輸入 0 ~ 100 的百分比。"; return false; }
                if (!int.TryParse(State.MaxPositions?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int max) || max < 1) { error = "最多持股請輸入 1 以上的整數。"; return false; }
                rules.Capital = new CapitalRules
                {
                    InitialCapital = capital, PositionPct = pct, MaxPositions = max, LotSize = State.LotMode == "lot" ? 1000 : 1,
                    Sizing = State.Sizing == "amount" ? PositionSizing.FixedAmount : State.Sizing == "shares" ? PositionSizing.FixedShares : PositionSizing.PercentOfEquity,
                    FixedAmount = amount, FixedShares = fixedShares
                };
            }
            return true;
        }

        protected async Task RunAsync()
        {
            if (IsRunning) return;
            if (!TryGetOptions(out var options, out string error)) { State.Message = error; return; }
            if (!TryGetRules(out var rules, out error)) { State.Message = error; return; }

            IsRunning = true;
            State.Message = string.Empty;
            State.Result = null;
            _sorted = null;
            await ClearChartsAsync();
            StateHasChanged();
            await Task.Delay(30);   // SQLite 查詢實際上是同步完成的，先讓出執行緒讓「回測中」畫面更新

            try
            {
                State.Result = await Service.RunAsync(State.Scope == "custom" ? string.Empty : State.Scope, State.CustomIds ?? string.Empty, options, rules);
                State.PageIndex = 0;
                _chartsNeedRender = true;
                if (State.Result.Trades.Count == 0)
                    State.Message = "沒有符合條件的交易：需要 EPS 與股利資料（先到「API 資料更新」按「FinMind 全部回補」）、日線資料，且 Q4 進場日收盤要低於買進倍數價並符合本益比與報酬條件。";
                else if (State.Result.StocksWithoutData.Count > 0)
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

        protected static string Dim(bool enabled) => enabled ? string.Empty : "dim";
        protected static string Pct(double value) => (value > 0 ? "+" : "") + value.ToString("0.00", CultureInfo.InvariantCulture) + "%";
        protected static string Tone(double value) => value > 0 ? "ret-up" : value < 0 ? "ret-down" : "";
        protected static string ReasonText(ExitReason reason) => ExitLabels.FirstOrDefault(l => l.Reason == reason).Text ?? reason.ToString();

        protected static string ChartLink(BacktestTrade t) =>
            $"stock-chart?id={Uri.EscapeDataString(t.StockId)}&date={Uri.EscapeDataString(t.SignalDate)}";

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
                if (c != 0) return c;
                // 同一天進場：依資金模擬的買進順序 (所選報酬算法的報酬由高到低) 排，看得出哪些買了、哪些因持股上限被略過
                c = y.Strength.CompareTo(x.Strength);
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

        // ── 圖表：<div> 要先由 Blazor 畫出來，ECharts 才能在裡面繪圖，所以在 OnAfterRender 呼叫 JS (與 /backtest 共用同一支 JS) ──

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
                        result.Histogram.Select(b => b.Label), result.Histogram.Select(b => b.Count), result.Histogram.Select(b => b.IsLoss),
                        Array.Empty<string>(), Array.Empty<double>());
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
