using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories.Implements;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Models;
using StockDashboard.Services;

namespace StockDashboard.Components.Pages
{
    public partial class StockChart : ComponentBase, IAsyncDisposable
    {
        private const string ContainerId = "chart-container";

        // 從型態掃描小卡開啟：/stock-chart?id=2330&date=2026-03-30
        [SupplyParameterFromQuery(Name = "id")] public string? QueryStockId { get; set; }
        [SupplyParameterFromQuery(Name = "date")] public string? QueryDate { get; set; }
        [SupplyParameterFromQuery(Name = "adj")] public string? QueryAdjusted { get; set; }   // 1 = 該次掃描用還原股價

        [Inject] private IStockChartService ChartService { get; set; } = default!;
        [Inject] private StockChartState State { get; set; } = default!;
        [Inject] private IJSRuntime JSRuntime { get; set; } = default!;
        [Inject] private IChartEventRepository EventRepository { get; set; } = default!;

        // 標題列：最新價與漲跌 (最後一根對前一根的收盤；台股配色漲紅跌綠)
        private StockDataPoint? Last => State.Data?.FullCandles.Count > 0 ? State.Data.FullCandles[^1] : null;
        private StockDataPoint? Previous => State.Data?.FullCandles.Count > 1 ? State.Data.FullCandles[^2] : null;
        private double Change => Last != null && Previous != null ? Last.Close - Previous.Close : 0;
        private double ChangePct => Previous != null && Previous.Close != 0 ? Change / Previous.Close * 100 : 0;
        private string PriceClass => Change > 0 ? "up" : Change < 0 ? "down" : "flat";

        public string Message { get; set; } = string.Empty;
        private bool _isLoading = false;
        private bool _chartNeedsRender;
        private IJSObjectReference? _jsModule;
        private DotNetObjectReference<StockChart>? _selfRef;   // 讓 JS 在拖曳標題列重排附圖時回呼

        protected override async Task OnInitializedAsync()
        {
            if (!string.IsNullOrWhiteSpace(QueryStockId))
            {
                State.TargetStockId = QueryStockId.Trim();
                State.Adjusted = QueryAdjusted == "1";
                await LoadAsync(QueryDate);
                return;
            }
            // 從其他頁面切回來時，重畫上次的圖表 (事件可能在「事件標記」頁改過，重新查一次)
            if (State.Data != null) State.Events = await EventRepository.GetForStocksOrEmptyAsync(new[] { State.TargetStockId.Trim() });
            _chartNeedsRender = State.Data != null;
        }

        // 按「繪製圖表」：手動查詢，不再標示型態日
        public Task LoadChartData() => LoadAsync(null);

        // 切換還原股價：完整日線會變，要重新載入 (保留標示的型態日)
        protected Task OnAdjustedChanged(ChangeEventArgs e)
        {
            State.Adjusted = e.Value is true;
            return State.Data == null ? Task.CompletedTask : LoadAsync(State.FocusDate);
        }

        // 開關事件標記：用已載入的資料重畫
        protected void OnShowEventsChanged(ChangeEventArgs e)
        {
            State.ShowEvents = e.Value is true;
            if (State.Data != null) _chartNeedsRender = true;
        }

        // 改歷史範圍 (半年／一年／三年／全部)：用已載入的完整日線重切範圍，不查資料庫
        protected void OnCountChanged(int count)
        {
            State.CandleCount = count;
            if (State.Data == null) return;
            StockChartService.SetWindow(State.Data, count, State.Display.Indicators);
            _chartNeedsRender = true;
        }

        private async Task LoadAsync(string? focusDate)
        {
            if (string.IsNullOrWhiteSpace(State.TargetStockId))
            {
                Message = "請輸入有效的股票代號！";
                return;
            }
            if (_isLoading) return;

            try
            {
                _isLoading = true;
                Message = "資料載入中...";

                string stockId = State.TargetStockId.Trim();
                var data = await ChartService.LoadAsync(stockId, State.CandleCount, State.Display.Indicators, State.Adjusted);
                if (data == null)
                {
                    Message = $"找不到代號 {stockId} 的股票資料。";
                    return;
                }

                // 標示的日期若不在顯示範圍內，自動改用能包含它的筆數選項
                State.FocusDate = focusDate;
                if (focusDate != null)
                {
                    int count = StockChartService.CountToInclude(data.FullCandles, focusDate,
                        StockChartState.CountOptions.Select(o => o.Value), State.CandleCount);
                    if (count != State.CandleCount)
                    {
                        State.CandleCount = count;
                        StockChartService.SetWindow(data, count, State.Display.Indicators);
                    }
                }

                Message = string.Empty;
                State.Data = data;
                State.Events = await EventRepository.GetForStocksOrEmptyAsync(new[] { stockId });
                _chartNeedsRender = true;
            }
            catch (Exception ex)
            {
                Message = $"資料庫讀取失敗: {ex.Message}";
            }
            finally
            {
                _isLoading = false;
            }
        }

        // ── 實用工具 (ChartToolsCard)：設定改變時用已載入的資料重畫 ──
        private void OnToolsChanged()
        {
            if (State.Data != null) _chartNeedsRender = true;
        }

        // 圖上框選兩點後由 JS 回呼：算區間漲跌、最大回撤 (收盤對收盤，見 RangeMeasure)
        [JSInvokable]
        public Task<RangeStats?> MeasureRange(int from, int to) =>
            Task.FromResult(State.Data == null ? null : RangeMeasure.Measure(State.Data.Candles, from, to));

        // 匯出檔名用英文 (非 ASCII 檔名在部分瀏覽器／系統會被改成 download)：2330_daily_2026-12-02.png
        private string ExportName(string extension) =>
            $"{new string(State.TargetStockId.Trim().Where(char.IsLetterOrDigit).ToArray())}_daily_{Last?.Date ?? DateTime.Today.ToString("yyyy-MM-dd")}{(State.Adjusted ? "_adj" : "")}.{extension}";

        private async Task ExportPngAsync()
        {
            try { if (_jsModule != null) await _jsModule.InvokeVoidAsync("exportPng", ContainerId, ExportName("png")); }
            catch (Exception ex) { Message = $"匯出圖表失敗: {ex.Message}"; }
        }

        private async Task ExportCsvAsync()
        {
            try { if (_jsModule != null) await _jsModule.InvokeVoidAsync("exportCsv", ContainerId, ExportName("csv")); }
            catch (Exception ex) { Message = $"匯出數據失敗: {ex.Message}"; }
        }

        // 勾選附圖 / 均線、調整指標參數：用已載入的完整日線重算後重畫，不查資料庫
        protected void OnDisplayChanged(bool indicatorsChanged)
        {
            if (State.Data == null) return;
            if (indicatorsChanged) StockChartService.Recompute(State.Data, State.Display.Indicators);
            _chartNeedsRender = true;
        }

        protected override async Task OnAfterRenderAsync(bool firstRender)
        {
            if (!_chartNeedsRender || State.Data == null) return;
            _chartNeedsRender = false;

            try
            {
                _jsModule ??= await JSRuntime.InvokeAsync<IJSObjectReference>(
                    "import", AssetVersion.Module("./Components/Pages/StockChart.razor.js"));
                // 跳空缺口用完整歷史算 (視窗之前形成、至今還沒回補的也要看得到)，JS 依畫面範圍裁切
                var gaps = State.Tools.ShowGaps
                    ? GapDetector.Detect(State.Data.FullCandles, State.Tools.GapMinPct).Select(g => new { date = g.Date, isUp = g.IsUp, bottom = g.Bottom, top = g.Top }).ToList()
                    : null;
                await _jsModule.InvokeVoidAsync("renderStockChart", ContainerId, State.Data.Label, State.Data.Candles,
                    State.Display.VisibleMaNames, State.Display.OrderedSubCharts, State.Display.Indicators, State.FocusDate, _selfRef ??= DotNetObjectReference.Create(this), EventMarkers(), gaps, State.Tools.RulerOn);
            }
            catch (JSDisconnectedException)
            {
                // 連線已中斷 (分頁關閉)，不必再畫
            }
            catch (Exception ex)
            {
                Message = $"圖表渲染失敗: {ex.Message}";
                StateHasChanged();
            }
        }

        // 事件標記：對齊到目前顯示的交易日 (不是交易日時標在下一個交易日)；開關關閉時不畫
        private List<ChartEventMarker> EventMarkers() =>
            !State.ShowEvents || State.Data == null
                ? new List<ChartEventMarker>()
                : ChartEventAligner.Align(State.Events, State.Data.Candles.Select(c => c.Date).ToList(), State.Data.Twii, State.Data.MarketIndex);

        // 在圖表上拖曳附圖標題列：把 dragged 移到 target 的位置 (與勾選列拖曳同一套規則)，勾選列順序一併更新
        [JSInvokable]
        public Task OnSubChartMoved(string dragged, string target)
        {
            if (!State.Display.MoveSubChart(dragged, target)) return Task.CompletedTask;
            return InvokeAsync(() =>
            {
                _chartNeedsRender = true;
                StateHasChanged();
            });
        }

        public async ValueTask DisposeAsync()
        {
            _selfRef?.Dispose();
            if (_jsModule != null)
            {
                try
                {
                    await _jsModule.InvokeVoidAsync("disposeChart", ContainerId);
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
