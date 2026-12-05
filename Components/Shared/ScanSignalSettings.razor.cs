using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StockDashboard.Models;
using StockDashboard.Models.Patterns;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services;
using StockDashboard.Services.Patterns;

namespace StockDashboard.Components.Shared
{
    /// <summary>
    /// 型態掃描與策略回測共用的「訊號設定」：市場設定、型態設定、技術條件三張卡片，加上可收折的型態參數卡 (含型態範例)。
    /// 所有選擇都存在 Scoped 的 <see cref="PatternScanState"/>，兩個頁面看到同一份設定。
    /// </summary>
    public partial class ScanSignalSettings : ComponentBase, IAsyncDisposable
    {
        // 自訂範圍的「近 N 日」選項
        protected static readonly int[] RecentDaysPresets = { 20, 60, 120 };
        // 技術條件的下拉選項 (value, 顯示文字)：均線多頭排列 (短 > 長)、RSI 範圍 (含邊界)、KD 黃金交叉的近 N 天
        protected static readonly (string Value, string Label)[] MaOrderOptions =
        {
            ("5-10-20", "5 / 10 / 20"), ("5-20-60", "5 / 20 / 60"), ("10-20-60", "10 / 20 / 60"),
            ("20-60-120", "20 / 60 / 120"), ("5-10-20-60", "5 / 10 / 20 / 60"), ("5-20", "5 / 20"), ("20-60", "20 / 60")
        };
        protected static readonly (string Value, string Label)[] RsiOptions =
        {
            ("0-30", "0 ~ 30（超賣）"), ("30-50", "30 ~ 50"), ("50-70", "50 ~ 70"), ("30-70", "30 ~ 70"), ("70-100", "70 ~ 100（超買）")
        };
        protected static readonly int[] BreakoutOptions = { 5, 10, 20, 60 };
        protected static readonly int[] KdCrossOptions = { 1, 3, 4, 5 };
        // 成交量範圍下限的預設選項 (張)
        protected static readonly int[] VolumePresets = { 500, 1000, 3000, 5000, 10000 };

        [Inject] private IEnumerable<ICandlePattern> PatternRegistrations { get; set; } = default!;
        [Inject] private IJSRuntime JSRuntime { get; set; } = default!;
        [Inject] private IIndustryRepository IndustryRepository { get; set; } = default!;

        // 畫面狀態放在 Scoped 服務中：切換頁面再回來時保留 (見 PatternScanState)
        [Inject] protected PatternScanState State { get; set; } = default!;

        protected List<ICandlePattern> Patterns { get; private set; } = new();
        protected List<IndustryOption> Industries { get; private set; } = new();   // 讀取失敗或沒有產業別欄位時為空

        // 選的是「多型態」：每個型態各用自己的參數一起掃；多型態時有勾選的型態 (依註冊順序)
        protected const string AllPatternsKey = PatternScanState.PatternKeyAll;
        protected bool IsAllPatterns => State.PatternKey == PatternScanState.PatternKeyAll;
        protected List<ICandlePattern> SelectedPatterns => Patterns.Where(p => State.SelectedPatternKeys.Contains(p.Key)).ToList();
        // 目前選的單一型態 (多型態時只在參數／範例區塊以外用不到；退而取第一個)
        protected ICandlePattern Pattern => Patterns.FirstOrDefault(p => p.Key == State.PatternKey) ?? Patterns[0];
        protected static string PreviewId(ICandlePattern pattern) => $"pattern-preview-{pattern.Key}";

        private IJSObjectReference? _jsModule;
        private bool _previewNeedsRender;

        protected override async Task OnInitializedAsync()
        {
            Patterns = PatternRegistrations.ToList();
            if (!IsAllPatterns && Patterns.All(p => p.Key != State.PatternKey)) State.PatternKey = PatternScanState.PatternKeyAll;
            if (!State.PatternSelectionInitialized)
            {
                foreach (var p in Patterns) State.SelectedPatternKeys.Add(p.Key);
                State.PatternSelectionInitialized = true;
            }

            try { Industries = await IndustryRepository.GetIndustriesAsync(); }
            catch (Exception) { Industries = new(); }
        }

        // 選產業分類：記下選擇，掃描時才取該產業 (或全部產業) 的股票代號；自訂股票代號則用輸入框的清單
        protected void OnIndustryChanged(ChangeEventArgs e) => State.IndustryCode = e.Value?.ToString() ?? string.Empty;

        protected void OnStrengthInput(ChangeEventArgs e)
        {
            if (double.TryParse(e.Value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) State.StrengthMin = Math.Clamp(Math.Round(v, 2), 0, 1);
        }

        protected static string Num(double value) => value.ToString(CultureInfo.InvariantCulture);

        // ── 參數 ──

        protected void ToggleParams()
        {
            State.ParamsOpen = !State.ParamsOpen;
            _previewNeedsRender = State.ParamsOpen;   // 展開時 (重新產生的) 範例區塊要重畫
        }

        protected void OnPatternChanged(ChangeEventArgs e)
        {
            State.PatternKey = e.Value?.ToString() ?? PatternScanState.PatternKeyAll;
            if (!IsAllPatterns) State.ResetValues(Pattern);   // 選型態時先帶入預設參數 (使用者指定)
            _previewNeedsRender = true;
        }

        protected void OnNumberInput(ICandlePattern pattern, PatternParameter parameter, ChangeEventArgs e)
        {
            // 輸入到一半 (例如空白) 無法解析時不更新，預覽維持上一個有效值
            if (State.ValuesFor(pattern).TrySetFromInput(parameter, e.Value?.ToString())) _previewNeedsRender = true;
        }

        protected void OnToggle(ICandlePattern pattern, PatternParameter parameter, ChangeEventArgs e)
        {
            State.ValuesFor(pattern).Set(parameter.Key, e.Value is true);
            _previewNeedsRender = true;
        }

        protected void ResetValues(ICandlePattern pattern)
        {
            State.ResetValues(pattern);
            _previewNeedsRender = true;
        }

        // 參數卡右上角的「恢復預設」：單一型態 = 它自己；多型態 = 有勾選的全部
        protected void ResetShownValues()
        {
            foreach (var p in IsAllPatterns ? SelectedPatterns : new List<ICandlePattern> { Pattern }) State.ResetValues(p);
            _previewNeedsRender = true;
        }

        protected void OnPatternSelected(string key, ChangeEventArgs e)
        {
            if (e.Value is true) State.SelectedPatternKeys.Add(key); else State.SelectedPatternKeys.Remove(key);
            _previewNeedsRender = true;
        }

        protected void SelectAllPatterns()
        {
            foreach (var p in Patterns) State.SelectedPatternKeys.Add(p.Key);
            _previewNeedsRender = true;
        }

        protected void ClearPatternSelection() => State.SelectedPatternKeys.Clear();

        // ── 型態範例圖：<div> 要先由 Blazor 畫出來，ECharts 才能在裡面繪圖，所以在 OnAfterRender 呼叫 JS ──

        protected override async Task OnAfterRenderAsync(bool firstRender)
        {
            if (firstRender) _previewNeedsRender = true;   // 從其他頁回來時，參數卡可能是展開的
            if (!_previewNeedsRender) return;
            _previewNeedsRender = false;
            if (!State.ParamsOpen) return;   // 收折時範例區塊不存在

            try
            {
                _jsModule ??= await JSRuntime.InvokeAsync<IJSObjectReference>(
                    "import", AssetVersion.Module("./Components/Shared/ScanSignalSettings.razor.js"));
                foreach (var pat in IsAllPatterns ? SelectedPatterns : new List<ICandlePattern> { Pattern })
                {
                    var example = pat.BuildExample(State.ValuesFor(pat));
                    await _jsModule.InvokeVoidAsync("renderPreview", PreviewId(pat), example.Candles, example.SignalIndex, pat.BarCount);
                }
            }
            catch (JSDisconnectedException)
            {
                // 連線已中斷 (關閉分頁)，不需處理
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_jsModule == null) return;
            try
            {
                await _jsModule.InvokeVoidAsync("disposeAll");
                await _jsModule.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
                // 使用者直接關閉分頁時，SignalR 連線已中斷，JS 端物件已不存在，忽略即可
            }
        }
    }
}
