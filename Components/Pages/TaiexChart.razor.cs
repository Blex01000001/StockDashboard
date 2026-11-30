using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StockDashboard.Models.Entities;
using StockDashboard.Models.Patterns;
using StockDashboard.Repositories.Implements;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services;

namespace StockDashboard.Components.Pages
{
    /// <summary>
    /// /taiex-chart 加權指數頁：把 MarketIndexDaily 的 TWII 當主圖，沿用技術圖表的繪圖程式 (StockChart.razor.js) 與設定面板。
    /// </summary>
    public partial class TaiexChart : ComponentBase, IAsyncDisposable
    {
        private const string ContainerId = "taiex-chart-container";
        private const string Label = "加權指數";

        [Inject] private IStockChartService ChartService { get; set; } = default!;
        [Inject] private IChartEventRepository EventRepository { get; set; } = default!;
        [Inject] private TaiexChartState State { get; set; } = default!;
        [Inject] private IJSRuntime JSRuntime { get; set; } = default!;

        public string Message { get; set; } = string.Empty;
        private bool _isLoading;
        private bool _chartNeedsRender;
        private IJSObjectReference? _jsModule;
        private DotNetObjectReference<TaiexChart>? _selfRef;   // 讓 JS 在拖曳標題列重排附圖時回呼

        protected override async Task OnInitializedAsync()
        {
            if (State.Data == null)
            {
                await LoadAsync();
                return;
            }
            // 從其他頁面切回來：重畫上次的圖表 (事件可能在「事件標記」頁改過，重新查一次)
            State.Events = await EventRepository.GetForStocksOrEmptyAsync(new[] { MarketIndexApiClient.TwiiCode });
            _chartNeedsRender = true;
        }

        public async Task LoadAsync()
        {
            if (_isLoading) return;
            try
            {
                _isLoading = true;
                Message = "資料載入中...";
                var data = await ChartService.LoadIndexAsync(MarketIndexApiClient.TwiiCode, Label, State.CandleCount, State.Display.Indicators);
                if (data == null)
                {
                    Message = "資料庫中沒有加權指數資料，請先到「API 資料更新」的 Yahoo Finance 卡片按「同步加權指數」。";
                    return;
                }
                State.Data = data;
                State.Events = await EventRepository.GetForStocksOrEmptyAsync(new[] { MarketIndexApiClient.TwiiCode });
                Message = string.Empty;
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

        // 改顯示筆數：用已載入的完整資料重切範圍，不查資料庫
        protected void OnCountChanged(ChangeEventArgs e)
        {
            if (!int.TryParse(e.Value?.ToString(), out int count)) return;
            State.CandleCount = count;
            if (State.Data == null) return;
            StockChartService.SetWindow(State.Data, count, State.Display.Indicators);
            _chartNeedsRender = true;
        }

        protected void OnShowEventsChanged(ChangeEventArgs e)
        {
            State.ShowEvents = e.Value is true;
            if (State.Data != null) _chartNeedsRender = true;
        }

        // 勾選附圖 / 均線、調整指標參數：用已載入的資料重算後重畫，不查資料庫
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
                // 沿用技術圖表頁的繪圖模組 (版面、縮放、附圖拖曳都相同)
                _jsModule ??= await JSRuntime.InvokeAsync<IJSObjectReference>(
                    "import", AssetVersion.Module("./Components/Pages/StockChart.razor.js"));
                var events = State.ShowEvents
                    ? ChartEventAligner.Align(State.Events, State.Data.Candles.Select(c => c.Date).ToList(), State.Data.Twii, State.Data.MarketIndex)
                    : new List<ChartEventMarker>();
                await _jsModule.InvokeVoidAsync("renderStockChart", ContainerId, State.Data.Label, State.Data.Candles,
                    State.Display.VisibleMaNames, State.Display.OrderedSubCharts, State.Display.Indicators, null, _selfRef ??= DotNetObjectReference.Create(this), events);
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

        // 在圖表上拖曳附圖標題列：重排附圖 (同技術圖表頁)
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
                    // 使用者直接關閉分頁時，SignalR 連線已中斷，忽略即可
                }
            }
        }
    }
}
