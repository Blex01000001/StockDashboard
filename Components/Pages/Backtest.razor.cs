using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StockDashboard.Models;
using StockDashboard.Models.Backtest;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services;
using StockDashboard.Models.Ml;
using StockDashboard.Services.Ml;
using StockDashboard.Services.Patterns;

namespace StockDashboard.Components.Pages
{
    public partial class Backtest : ComponentBase, IAsyncDisposable
    {
        private const int PageSize = 20;

        protected static readonly (ExitReason Reason, string Text)[] ExitLabels =
        {
            (ExitReason.Time, "持有滿天數"), (ExitReason.StopLoss, "停損"), (ExitReason.TakeProfit, "停利"),
            (ExitReason.TrailingStop, "移動停損"), (ExitReason.Opposite, "反向型態"), (ExitReason.Open, "未平倉"),
            (ExitReason.PriceTarget, "達賣出倍數"), (ExitReason.BeforeExDividend, "除息前賣出")
        };

        [Inject] private IBacktestService BacktestService { get; set; } = default!;
        [Inject] private IDividendArbitrageService DividendService { get; set; } = default!;
        [Inject] private IScanRequestBuilder ScanRequestBuilder { get; set; } = default!;
        [Inject] private IJSRuntime JSRuntime { get; set; } = default!;
        [Inject] private IModelCatalog ModelCatalog { get; set; } = default!;

        // 畫面狀態 (回測自己的規則與結果) 與型態掃描頁的訊號設定，都放在 Scoped 服務中，切換頁面再回來時保留
        [Inject] protected BacktestState State { get; set; } = default!;
        [Inject] protected PatternScanState Scan { get; set; } = default!;

        protected bool IsRunning { get; private set; }
        private IJSObjectReference? _jsModule;
        private bool _chartsNeedRender;
        private List<BacktestTrade>? _sorted;

        // ── 訊號來源 (模型) ──

        protected List<ModelInfo> Models { get; private set; } = new();

        protected override void OnInitialized() => ReloadModels();

        protected void ReloadModels()
        {
            Models = ModelCatalog.List();
            if (State.ModelId.Length == 0 || Models.All(m => m.Id != State.ModelId))
                State.ModelId = Models.FirstOrDefault(m => m.Usable)?.Id ?? string.Empty;
        }

        protected ModelInfo? SelectedModel => Models.FirstOrDefault(m => m.Id == State.ModelId);

        // 門檻留白時用模型匯出時建議的門檻
        protected double EffectiveThreshold =>
            double.TryParse(State.ThresholdText?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double t) ? t : SelectedModel?.Meta.Threshold ?? 0.5;

        protected void OnModelChanged(ChangeEventArgs e)
        {
            State.ModelId = e.Value?.ToString() ?? string.Empty;
            State.ThresholdText = string.Empty;   // 換模型就回到它建議的門檻
        }

        // 模型與目前設定不相容、或可能高估績效的提醒 (不阻擋回測)
        protected IEnumerable<string> ModelWarnings()
        {
            if (State.Source == SignalSource.Pattern || SelectedModel is not { Usable: true } m) yield break;
            if (State.HoldEnabled && int.TryParse(State.HoldDays, out int hold) && hold != m.Meta.HoldDays)
                yield return $"模型是用「持有 {m.Meta.HoldDays} 日」的標籤訓練的，目前回測持有 {hold} 日。";
            if (Scan.Adjusted != m.Meta.Adjusted)
                yield return $"模型是用{(m.Meta.Adjusted ? "還原股價" : "原始價")}訓練的，目前回測用{(Scan.Adjusted ? "還原股價" : "原始價")}。";
            if (m.Meta.SampleMode == "signal" && State.Source == SignalSource.Model)
                yield return "這個模型只用「型態訊號日」訓練，單獨拿來每天選股，在沒有型態的日子沒有被訓練過；建議改用「手寫型態＋模型」。";
            string trained = m.Meta.ValidEnd ?? m.Meta.TrainEnd ?? string.Empty;
            if (trained.Length > 0 && (State.SplitDate.Length == 0 || string.CompareOrdinal(State.SplitDate, trained) <= 0))
                yield return $"模型的訓練／驗證資料到 {trained} 為止；{(State.SplitDate.Length == 0 ? "沒有設定樣本切分日，" : "樣本切分日太早，")}績效會包含模型看過的期間而偏樂觀，請看「樣本外」的數字。";
        }

        // 把樣本切分日設成模型驗證截止日的隔天 (之後才是模型沒看過的樣本外)
        protected void UseModelSplitDate()
        {
            var m = SelectedModel;
            string? end = m?.Meta.ValidEnd ?? m?.Meta.TrainEnd;
            if (end != null && DateTime.TryParseExact(end, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                State.SplitDate = d.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        private bool TryGetSource(out SignalSourceOptions source, out string error)
        {
            source = new SignalSourceOptions { Source = State.Source };
            error = string.Empty;
            if (State.Source == SignalSource.Pattern) return true;

            if (SelectedModel is not { } model) { error = "請先選擇模型（還沒有模型的話，到「機器學習」頁訓練並匯出）。"; return false; }
            if (!model.Usable) { error = $"這個模型不能使用：{model.Problem}"; return false; }
            double threshold = model.Meta.Threshold;
            if (State.ThresholdText.Trim().Length > 0 &&
                (!double.TryParse(State.ThresholdText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out threshold) || threshold <= 0 || threshold >= 1))
            {
                error = "模型門檻請輸入 0 ~ 1 之間的數字（例如 0.55）。";
                return false;
            }
            int cooldown = 0;
            if (State.Source == SignalSource.Model && (!int.TryParse(State.CooldownDays?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out cooldown) || cooldown < 0 || cooldown > 250))
            {
                error = "冷卻天數請輸入 0 ~ 250 的整數（0 = 不略過）。";
                return false;
            }
            source.Model = model;
            source.Threshold = threshold;
            source.CooldownDays = cooldown;
            return true;
        }

        // ── 回測 ──

        // 輸入框 → BacktestRules；有誤回傳錯誤訊息
        private bool TryGetRules(out BacktestRules rules, out string error, bool requireExit = true)
        {
            rules = new BacktestRules();
            error = string.Empty;
            if (requireExit && !State.HoldEnabled && !State.StopLossEnabled && !State.TakeProfitEnabled && !State.TrailingEnabled && !State.ExitOnOpposite)
            {
                error = "請至少啟用一個出場條件（持有天數、停損、停利、移動停損、反向型態），否則永遠不會出場。";
                return false;
            }

            // 出場條件：勾選的才生效，符合任一個就出場；至少要啟用一個，否則永遠不會出場 (股利套利不用這些，略過)
            rules.HoldDays = null;
            if (requireExit && State.HoldEnabled)
            {
                if (!int.TryParse(State.HoldDays?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int hold) || hold < 1 || hold > PatternScanService.MaxHorizon)
                {
                    error = $"持有天數請輸入 1 ~ {PatternScanService.MaxHorizon} 的整數。";
                    return false;
                }
                rules.HoldDays = hold;
            }

            double? stop = null, target = null, trailing = null;
            if (requireExit && State.StopLossEnabled && !TryPercent(State.StopLossPct, "停損", out stop, out error)) return false;
            if (requireExit && State.TakeProfitEnabled && !TryPercent(State.TakeProfitPct, "停利", out target, out error)) return false;
            if (requireExit && State.TrailingEnabled && !TryPercent(State.TrailingStopPct, "移動停損", out trailing, out error)) return false;
            if (stop >= 100 || trailing >= 100) { error = "停損與移動停損必須小於 100%。"; return false; }
            rules.StopLossPct = stop;
            rules.TakeProfitPct = target;
            rules.TrailingStopPct = trailing;
            rules.ExitOnOpposite = requireExit && State.ExitOnOpposite;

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

        // 股利套利設定 (買進倍數 < 賣出倍數；提早天數 0 ~ 60)
        private bool TryGetDividendOptions(out DividendArbitrageOptions options, out string error)
        {
            options = new DividendArbitrageOptions();
            error = string.Empty;
            if (!double.TryParse(State.DivBuyMultiple?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double buy) || buy <= 0)
            { error = "買進倍數請輸入大於 0 的數字（例如 22）。"; return false; }
            if (!double.TryParse(State.DivSellMultiple?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double sell) || sell <= buy)
            { error = "賣出倍數請輸入大於買進倍數的數字（例如 30）。"; return false; }
            if (!int.TryParse(State.DivEarlyDays?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int early) || early < 0 || early > 60)
            { error = "提早賣出天數請輸入 0 ~ 60 的整數。"; return false; }
            options.BuyMultiple = buy;
            options.SellMultiple = sell;
            options.EarlyDays = early;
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

        // ── 並排比較 (手寫型態 vs 模型) ──

        protected sealed record CompareRow(string Label, string Base, string Other, string Tone, string Note = "");

        // 每個指標一列：差異欄的顏色 = 選定來源比手寫型態好 (紅) 或差 (綠)；lowerIsBetter：最大回落這類越小越好
        protected List<CompareRow> CompareRows()
        {
            var rows = new List<CompareRow>();
            if (State.Baseline is not { } b || State.Result is not { } r) return rows;
            void Add(string label, double x, double y, string format, string suffix = "", bool lowerIsBetter = false, string note = "")
            {
                double delta = y - x;
                string tone = Math.Abs(delta) < 1e-9 ? string.Empty : (delta > 0) != lowerIsBetter ? "ret-up" : "ret-down";
                rows.Add(new CompareRow(label, x.ToString(format, CultureInfo.InvariantCulture) + suffix, y.ToString(format, CultureInfo.InvariantCulture) + suffix, tone, note));
            }
            rows.Add(new CompareRow("交易筆數", b.Stats.Count.ToString("N0"), r.Stats.Count.ToString("N0"), string.Empty, "筆數不同時，績效不能只看總報酬"));
            Add("勝率", b.Stats.WinRate, r.Stats.WinRate, "0.0", "%");
            Add("平均報酬（每筆，扣成本）", b.Stats.AvgReturn, r.Stats.AvgReturn, "+0.00;-0.00;0.00", "%");
            Add("中位數報酬", b.Stats.MedianReturn, r.Stats.MedianReturn, "+0.00;-0.00;0.00", "%");
            if (b.Stats.ProfitFactor is double bp && r.Stats.ProfitFactor is double rp) Add("獲利因子", bp, rp, "0.00");
            Add("最大單筆虧損", b.Stats.MaxLoss, r.Stats.MaxLoss, "+0.00;-0.00;0.00", "%");
            Add("累積報酬（單利加總）", b.Stats.TotalReturn, r.Stats.TotalReturn, "+0.0;-0.0;0.0", "%");
            Add("最大回落（累積曲線）", b.Stats.MaxDrawdown, r.Stats.MaxDrawdown, "0.0", "%", lowerIsBetter: true);
            if (b.OutSample is { Count: > 0 } bo && r.OutSample is { Count: > 0 } ro)
            {
                Add("樣本外：勝率", bo.WinRate, ro.WinRate, "0.0", "%", note: $"樣本外筆數 {bo.Count} vs {ro.Count}");
                Add("樣本外：平均報酬", bo.AvgReturn, ro.AvgReturn, "+0.00;-0.00;0.00", "%");
            }
            if (b.Capital is { } bc && r.Capital is { } rc)
            {
                Add("資金模擬：總報酬", bc.TotalReturnPct, rc.TotalReturnPct, "+0.0;-0.0;0.0", "%");
                if (bc.AnnualizedPct is double ba && rc.AnnualizedPct is double ra) Add("資金模擬：年化報酬", ba, ra, "+0.0;-0.0;0.0", "%");
                Add("資金模擬：最大回落", bc.MaxDrawdownPct, rc.MaxDrawdownPct, "0.0", "%", lowerIsBetter: true);
            }
            return rows;
        }

        protected static string Dim(bool enabled) => enabled ? string.Empty : "dim";

        protected async Task RunAsync()
        {
            if (IsRunning) return;
            bool dividend = State.Strategy == "dividend";
            string error = string.Empty;
            DividendArbitrageOptions? divOptions = null;
            if (dividend && !TryGetDividendOptions(out divOptions, out error)) { State.Message = error; return; }
            // 股利套利有自己的進出場，不需要型態回測的出場條件 (成本、資金模擬、樣本切分仍沿用)
            if (!TryGetRules(out var rules, out string rulesError, requireExit: !dividend)) { State.Message = rulesError; return; }

            var source = new SignalSourceOptions();
            if (!dividend && !TryGetSource(out source, out error)) { State.Message = error; return; }

            var built = await ScanRequestBuilder.BuildAsync(Scan);
            if (built.Request is not { } request) { State.Message = built.Error ?? "訊號設定有誤。"; return; }

            IsRunning = true;
            State.Message = string.Empty;
            State.Result = null;
            State.Baseline = null;
            _sorted = null;
            await ClearChartsAsync();
            StateHasChanged();
            await Task.Delay(30);   // SQLite 查詢實際上是同步完成的，先讓出執行緒讓「回測中」畫面更新

            try
            {
                if (dividend)
                    State.Result = await DividendService.RunAsync(request, rules, divOptions!);
                else
                {
                    // 用模型時可並排比較：先用同樣的規則跑一次手寫型態當基準
                    if (State.Source != SignalSource.Pattern && State.Compare)
                        State.Baseline = await BacktestService.RunAsync(request, rules);
                    State.Result = await BacktestService.RunAsync(request, rules, source);
                }
                State.PageIndex = 0;
                _chartsNeedRender = true;
                if (State.Result.Trades.Count == 0 && dividend)
                    State.Message = "沒有符合條件的交易：需要年配股票的除權息資料（先到「API 資料更新」按「除權除息同步」）、至少 3 年股利，且 1~3 月收盤要低於買進倍數。";
                else if (State.Result.Trades.Count == 0 && State.Source != SignalSource.Pattern)
                    State.Message = "模型在這個範圍內沒有產生任何訊號（可以調低門檻，或放寬訊號設定的日期、成交量範圍）。";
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
                        result.Histogram.Select(b => b.Label), result.Histogram.Select(b => b.Count), result.Histogram.Select(b => b.IsLoss),
                        State.Baseline?.Equity.Select(p => p.Date) ?? Array.Empty<string>(), State.Baseline?.Equity.Select(p => p.Cumulative) ?? Array.Empty<double>());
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
