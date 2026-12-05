using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StockDashboard.Models;
using StockDashboard.Models.Patterns;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services;
using ScanService = StockDashboard.Services.PatternScanService;
using StockDashboard.Services.Patterns;

namespace StockDashboard.Components.Pages
{
    public partial class PatternScan : ComponentBase, IAsyncDisposable
    {
        // 小卡範圍：型態成立日的前 / 後幾個交易日
        protected const int DaysBefore = 10;

        // 掃描中的過場至少顯示多久 (毫秒)，避免查詢太快時畫面一閃而過
        private const int MinLoadingMs = 400;
        protected static readonly int[] PageSizeOptions = { 5, 10, 20, 50 };

        // 成交量範圍下限的預設選項 (張)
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

        protected static readonly int[] VolumePresets = { 500, 1000, 3000, 5000, 10000 };

        [Inject] private IPatternScanService PatternScanService { get; set; } = default!;
        [Inject] private IEnumerable<ICandlePattern> PatternRegistrations { get; set; } = default!;
        [Inject] private IJSRuntime JSRuntime { get; set; } = default!;
        [Inject] private IIndustryRepository IndustryRepository { get; set; } = default!;

        // 畫面狀態放在 Scoped 服務中：切換到其他頁再回來時保留 (見 PatternScanState)
        [Inject] protected PatternScanState State { get; set; } = default!;

        protected List<ICandlePattern> Patterns { get; private set; } = new();
        // 選的是「多型態」：每個型態各用自己的參數一起掃，不顯示單一型態的參數與範例
        // 多型態時有勾選的型態 (依註冊順序)
        protected List<ICandlePattern> SelectedPatterns => Patterns.Where(p => State.SelectedPatternKeys.Contains(p.Key)).ToList();
        protected static string PreviewId(ICandlePattern pattern) => $"pattern-preview-{pattern.Key}";
        protected const string AllPatternsKey = PatternScanState.PatternKeyAll;
        protected bool IsAllPatterns => State.PatternKey == PatternScanState.PatternKeyAll;
        // 目前選的單一型態 (多型態時只在參數／範例區塊以外用不到；退而取第一個)
        protected ICandlePattern Pattern => Patterns.FirstOrDefault(p => p.Key == State.PatternKey) ?? Patterns[0];
        protected PatternParameterValues Values => State.ValuesFor(Pattern);
        protected List<PatternParameterGroup> ParameterLayout => PatternParameterLayout.Build(Pattern.Parameters);
        protected bool IsScanning { get; private set; }

        // 目前輸入的觀察天數 (含 5 / 10 / 20)，以及依此決定的小卡「後 N 天」(標題即時顯示)
        protected List<int> Horizons => ScanService.DefaultHorizons.Concat(ScanService.ParseHorizons(State.ExtraHorizonsInput)).Distinct().OrderBy(d => d).ToList();
        protected int DaysAfter => ScanService.CardDaysAfter(Horizons);

        // 結果小卡篩選 (全部／多頭／空頭) 後的清單與勝率：快取起來，掃描或篩選改變時才清掉重算
        private List<PatternMatch>? _filtered;
        private List<PatternWinRate>? _bullRates, _bearRates;
        protected List<PatternMatch> FilteredMatches => _filtered ??= (State.Result?.Matches ?? new List<PatternMatch>())
            .Where(m => State.ResultFilter switch { "bull" => m.IsBullish, "bear" => !m.IsBullish, _ => true })
            .OrderBy(m => m, new MatchComparer(State.SortKey)).ToList();

        // 排序：date-desc (預設，掃描結果原本的順序)／date-asc／stock／ret-N-desc／ret-N-asc (N 日報酬；資料不足的排最後)
        private sealed class MatchComparer(string key) : IComparer<PatternMatch>
        {
            public int Compare(PatternMatch? x, PatternMatch? y)
            {
                if (x == null || y == null) return 0;
                int Date(bool desc) => desc ? string.CompareOrdinal(y.SignalDate, x.SignalDate) : string.CompareOrdinal(x.SignalDate, y.SignalDate);
                int c;
                if (key == "date-asc") c = Date(false);
                else if (key == "stock") c = string.CompareOrdinal(x.StockId, y.StockId) is var s && s != 0 ? s : Date(true);
                else if (key.StartsWith("ret-") && key.Split('-') is { Length: 3 } parts && int.TryParse(parts[1], out int days))
                {
                    double? a = x.ReturnAfter(days), b = y.ReturnAfter(days);
                    if (a == null || b == null) c = a == null && b == null ? 0 : (a == null ? 1 : -1);   // 資料不足排最後 (不分升降)
                    else c = parts[2] == "asc" ? a.Value.CompareTo(b.Value) : b.Value.CompareTo(a.Value);
                    if (c == 0) c = Date(true);
                }
                else c = Date(true);
                return c != 0 ? c : (string.CompareOrdinal(x.StockId, y.StockId) is var t && t != 0 ? t : 0);
            }
        }

        protected void OnSortChanged(ChangeEventArgs e)
        {
            State.SortKey = e.Value?.ToString() ?? "date-desc";
            State.PageIndex = 0;
            InvalidateFilter();
            _cardsNeedRender = true;
        }

        protected void SetViewMode(string mode)
        {
            State.ViewMode = mode;
            _cardsNeedRender = true;
        }

        // 多頭／空頭型態的各觀察日勝率 (提示文字)
        protected static string RatesTitle(bool bull, List<PatternWinRate> rates) =>
            (bull ? "多頭型態：之後上漲算勝" : "空頭型態：之後下跌算勝") + "；" +
            string.Join("、", rates.Select(w => w.Rate == null ? $"{w.Days}日 -" : $"{w.Days}日 {w.Rate.Value:0.0}% ({w.Wins}/{w.Total})")) + "（之後天數不足的不計入）";
        // 多頭／空頭型態各自的勝率 (用全部結果，不受小卡篩選影響)
        protected List<PatternWinRate> BullRates => _bullRates ??= ScanService.ComputeWinRatesPerMatch(State.Result?.Matches.Where(m => m.IsBullish).ToList() ?? new(), State.Result?.Horizons);
        protected List<PatternWinRate> BearRates => _bearRates ??= ScanService.ComputeWinRatesPerMatch(State.Result?.Matches.Where(m => !m.IsBullish).ToList() ?? new(), State.Result?.Horizons);
        protected int BullCount => State.Result?.Matches.Count(m => m.IsBullish) ?? 0;
        protected int BearCount => State.Result?.Matches.Count(m => !m.IsBullish) ?? 0;
        private void InvalidateFilter() { _filtered = null; _bullRates = null; _bearRates = null; }

        protected void SetResultFilter(string filter)
        {
            State.ResultFilter = filter;
            State.PageIndex = 0;
            InvalidateFilter();
            _cardsNeedRender = true;
        }

        protected int TotalPages => (FilteredMatches.Count + State.PageSize - 1) / State.PageSize;
        protected List<PatternMatch> PagedMatches => FilteredMatches.Skip(State.PageIndex * State.PageSize).Take(State.PageSize).ToList();

        // 右上角設定跳窗 (附圖設定、掃描選項)
        private bool _settingsOpen;
        protected void ToggleSettings() => _settingsOpen = !_settingsOpen;
        protected void CloseSettings() => _settingsOpen = false;
        protected void OnStrengthInput(ChangeEventArgs e)
        {
            if (double.TryParse(e.Value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) State.StrengthMin = Math.Clamp(Math.Round(v, 2), 0, 1);
        }

        protected void ToggleParams()
        {
            State.ParamsOpen = !State.ParamsOpen;
            _previewNeedsRender = State.ParamsOpen;   // 展開時 (重新產生的) 範例區塊要重畫
        }

        private IJSObjectReference? _jsModule;
        private bool _cardsNeedRender;
        private bool _previewNeedsRender;

        protected List<IndustryOption> Industries { get; private set; } = new();   // 讀取失敗或沒有產業別欄位時為空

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

        // 掃描要用的股票代號：自訂 = 輸入框 (允許逗號、空白、頓號分隔)；全部產業 = 每個產業別 (含 ETF) 的聯集；其他 = 該產業別
        private async Task<List<string>> ResolveStockIdsAsync()
        {
            if (State.IndustryCode.Length == 0)
            {
                return State.StockIdsInput
                    .Split(new[] { ',', '，', '、', ' ', ';', '；' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(s => s.Trim().ToUpperInvariant())
                    .Distinct()
                    .ToList();
            }

            var codes = State.IndustryCode == "all" ? Industries.Select(i => i.Code).ToList() : new List<string> { State.IndustryCode };
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var code in codes)
                foreach (var id in await IndustryRepository.GetStockIdsByIndustryAsync(code)) ids.Add(id);
            return ids.OrderBy(i => i, StringComparer.Ordinal).ToList();
        }

        protected static string Num(double value) => value.ToString(CultureInfo.InvariantCulture);

        // ── 參數 ──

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

        // ── 掃描與分頁 ──

        // 成交量範圍下限 (張)：不限 = null；自訂要填大於 0 的整數，否則回傳 false (並設定錯誤訊息)
        private bool TryGetMinVolumeLots(out long? lots)
        {
            lots = null;
            if (State.VolumeMinPreset == string.Empty) return true;
            if (State.VolumeMinPreset != "custom") { lots = long.Parse(State.VolumeMinPreset, CultureInfo.InvariantCulture); return true; }
            if (long.TryParse(State.VolumeMinCustom.Replace(",", "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) && v > 0)
            {
                lots = v;
                return true;
            }
            State.Message = "成交量下限請輸入大於 0 的整數 (單位：張)；不想限制請選「不限」。";
            return false;
        }

        // 自訂範圍 (型態成立日)：起日不能晚於迄日
        private bool ValidateDateRange()
        {
            if (State.RangePreset == "custom" && State.DateFrom.Length > 0 && State.DateTo.Length > 0 && string.CompareOrdinal(State.DateFrom, State.DateTo) > 0)
            {
                State.Message = "自訂範圍的起日不能晚於迄日。";
                return false;
            }
            return true;
        }

        // 技術條件：把下拉選單的選擇轉成 TechnicalConditions (預設都不限)；自訂 RSI 範圍填錯回傳 false (並設定錯誤訊息)
        private bool TryGetTechnical(out TechnicalConditions conditions)
        {
            conditions = new TechnicalConditions
            {
                MaOrder = State.MaOrderPreset.Length == 0 ? Array.Empty<int>() : State.MaOrderPreset.Split('-').Select(int.Parse).ToArray(),
                Macd = State.MacdMode switch { "pos" => MacdCondition.Positive, "neg" => MacdCondition.Negative, "cross" => MacdCondition.CrossUp, _ => MacdCondition.None },
                KdCrossDays = int.TryParse(State.KdCrossDays, out int days) ? days : 0
            };
            if (State.RsiPreset == "custom")
            {
                double? Parse(string text, out bool bad)
                {
                    bad = false;
                    if (string.IsNullOrWhiteSpace(text)) return null;
                    if (double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= 0 && v <= 100) return v;
                    bad = true;
                    return null;
                }
                conditions.RsiMin = Parse(State.RsiMinCustom, out bool badMin);
                conditions.RsiMax = Parse(State.RsiMaxCustom, out bool badMax);
                if (badMin || badMax || (conditions.RsiMin > conditions.RsiMax))
                {
                    State.Message = "RSI 範圍請輸入 0 ~ 100 的數字，且下限不能大於上限 (留白 = 該端不限)。";
                    return false;
                }
            }
            else if (State.RsiPreset.Length > 0)
            {
                var parts = State.RsiPreset.Split('-');
                conditions.RsiMin = double.Parse(parts[0], CultureInfo.InvariantCulture);
                conditions.RsiMax = double.Parse(parts[1], CultureInfo.InvariantCulture);
            }
            return true;
        }

        protected async Task ScanAsync()
        {
            if (IsAllPatterns && SelectedPatterns.Count == 0)
            {
                State.Message = "多型態：請先在「參數設定」勾選至少一個要掃描的型態。";
                return;
            }
            if (!ValidateDateRange()) return;
            if (!TryGetMinVolumeLots(out long? minVolumeLots)) return;
            if (!TryGetTechnical(out var technical)) return;

            List<string> stockIds;
            try { stockIds = await ResolveStockIdsAsync(); }
            catch (Exception ex)
            {
                State.Message = $"讀取產業別失敗: {ex.Message}";
                return;
            }

            if (stockIds.Count == 0)
            {
                State.Message = State.IndustryCode.Length == 0 ? "請輸入至少一檔股票代號！" : "StockList 找不到這個產業分類的股票 (請先匯入 StockList 或到「API 資料更新」更新股票清單)";
                return;
            }

            // 先清掉舊的小卡 (含 ECharts 圖表)，顯示「掃描中」過場，再開始查詢
            IsScanning = true;
            State.Message = string.Empty;
            State.Result = null;
            InvalidateFilter();
            await ClearCardChartsAsync();
            StateHasChanged();
            await Task.Delay(30);   // SQLite 查詢實際上是同步完成的，先讓出執行緒讓畫面更新
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();

            try
            {
                var horizons = Horizons;
                bool custom = State.RangePreset == "custom";
                // 多型態：每個型態用自己目前的參數 (在「型態」選單選單一型態調整過的值會保留)
                var specs = IsAllPatterns
                    ? SelectedPatterns.Select(p => (p, State.ValuesFor(p).Clone())).ToList()
                    : new List<(ICandlePattern, PatternParameterValues)> { (Pattern, Values.Clone()) };
                var result = await PatternScanService.ScanManyAsync(stockIds, specs, DaysBefore,
                    ScanService.CardDaysAfter(horizons), horizons, State.Display.Indicators.Clone(), State.Adjusted, minVolumeLots,
                    custom ? State.DateFrom : null, custom ? State.DateTo : null,
                    int.TryParse(State.RangePreset, out int recent) ? recent : null, technical,
                    State.StrengthMin, int.TryParse(State.BreakoutDays, out int breakout) ? breakout : 0);

                int remaining = MinLoadingMs - (int)stopwatch.ElapsedMilliseconds;
                if (remaining > 0) await Task.Delay(remaining);

                State.Result = result;
                State.PageIndex = 0;
                InvalidateFilter();
                _cardsNeedRender = true;

                if (State.Result.StocksWithoutData.Count > 0)
                {
                    State.Message = $"以下股票在資料庫中沒有日線資料，請先至「API 資料更新」同步：{string.Join("、", State.Result.StocksWithoutData)}";
                }
            }
            catch (Exception ex)
            {
                State.Result = null;
                InvalidateFilter();
                State.Message = $"掃描失敗: {ex.Message}";
            }
            finally
            {
                IsScanning = false;
            }
        }

        // 小卡 →「K線技術指標圖表」頁 (同一連線內切換，型態掃描結果仍保留)
        protected static string ChartLink(Models.Patterns.PatternMatch match, bool adjusted) =>
            $"stock-chart?id={Uri.EscapeDataString(match.StockId)}&date={Uri.EscapeDataString(match.SignalDate)}" + (adjusted ? "&adj=1" : "");

        // ── 附圖、均線、指標參數 (ChartDisplayOptions 元件) ──

        // 指標參數改變時，用掃描時保留的完整日線立即重算小卡上的指標 (不查資料庫)
        protected void OnDisplayChanged(bool indicatorsChanged)
        {
            if (State.Result == null) return;
            if (indicatorsChanged) ScanService.RecomputeIndicators(State.Result, State.Display.Indicators);
            _cardsNeedRender = true;
        }

        private async Task ClearCardChartsAsync()
        {
            if (_jsModule == null) return;
            try { await _jsModule.InvokeVoidAsync("renderPatternCards", Array.Empty<object>(), Array.Empty<string>()); }
            catch (JSDisconnectedException) { }
        }

        protected void OnPageSizeChanged(ChangeEventArgs e)
        {
            if (int.TryParse(e.Value?.ToString(), out int size) && PageSizeOptions.Contains(size))
            {
                State.PageSize = size;
                State.PageIndex = 0;
                _cardsNeedRender = true;
            }
        }

        protected void GoToPage(int page)
        {
            if (page < 0 || page >= TotalPages) return;
            State.PageIndex = page;
            _cardsNeedRender = true;
        }

        // ── 圖表：<div> 要先由 Blazor 畫出來，ECharts 才能在裡面繪圖，所以在 OnAfterRender 呼叫 JS ──

        protected override async Task OnAfterRenderAsync(bool firstRender)
        {
            if (firstRender)
            {
                // 從其他頁回來時，狀態中可能已有結果，要重畫小卡
                _previewNeedsRender = true;
                _cardsNeedRender = State.Result != null;
            }
            if (!_previewNeedsRender && !_cardsNeedRender) return;

            try
            {
                _jsModule ??= await JSRuntime.InvokeAsync<IJSObjectReference>(
                    "import", AssetVersion.Module("./Components/Pages/PatternScan.razor.js"));

                if (_previewNeedsRender)
                {
                    _previewNeedsRender = false;
                    if (State.ParamsOpen)   // 收折時範例區塊不存在
                    {
                        foreach (var pat in IsAllPatterns ? SelectedPatterns : new List<ICandlePattern> { Pattern })
                        {
                            var example = pat.BuildExample(State.ValuesFor(pat));
                            await _jsModule.InvokeVoidAsync("renderPreview", PreviewId(pat), example.Candles, example.SignalIndex, pat.BarCount);
                        }
                    }
                }

                if (_cardsNeedRender)
                {
                    _cardsNeedRender = false;
                    var cards = PagedMatches.Select((m, i) => new
                    {
                        containerId = $"pattern-chart-{i}",
                        signalIndex = m.SignalIndex,
                        barCount = m.PatternBarCount,
                        candles = m.Candles
                    });
                    await _jsModule.InvokeVoidAsync("renderPatternCards", cards, State.Display.VisibleMaNames, State.Result!.Horizons,
                        State.Display.OrderedSubCharts, State.Display.Indicators);
                }
            }
            catch (JSDisconnectedException)
            {
                // 連線已中斷 (關閉分頁)，不需處理
            }
            catch (Exception ex)
            {
                State.Message = $"圖表繪製失敗: {ex.Message}";
                StateHasChanged();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_jsModule != null)
            {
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
}
