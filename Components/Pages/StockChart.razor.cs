using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StockDashboard.Components.Shared;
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
        [Inject] private IStockDividendRepository DividendRepository { get; set; } = default!;
        [Inject] private IStockCorporateActionRepository ActionRepository { get; set; } = default!;
        [Inject] private IStockEpsRepository EpsRepository { get; set; } = default!;
        [Inject] private IStockMonthRevenueRepository MonthRevenueRepository { get; set; } = default!;
        [Inject] private IStockIncomeRepository IncomeRepository { get; set; } = default!;
        [Inject] private IStockFinancialRepository FinancialRepository { get; set; } = default!;
        [Inject] private IStockHoldingLevelRepository HoldingRepository { get; set; } = default!;
        [Inject] private IStockPriceRepository PriceRepository { get; set; } = default!;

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
        private ChartTerminalSurface? _surface;
        private bool _moduleShared;

        // 工具列的 K 棒週期按鈕 (原始價格 日／月／年；還原價格 還原日／還原月／還原年)
        private static readonly (ChartPeriod Period, string Text)[] Periods = { (ChartPeriod.Day, "日"), (ChartPeriod.Month, "月"), (ChartPeriod.Year, "年") };

        protected override async Task OnInitializedAsync()
        {
            if (!string.IsNullOrWhiteSpace(QueryStockId))
            {
                State.TargetStockId = QueryStockId.Trim();
                State.Adjusted = QueryAdjusted == "1";
                State.Period = ChartPeriod.Day;
                await LoadAsync(QueryDate);
                return;
            }
            // 從其他頁面切回來時，重畫上次的圖表 (事件可能在「事件標記」頁改過，重新查一次)
            if (State.Data != null)
            {
                State.Events = await EventRepository.GetForStocksOrEmptyAsync(new[] { State.TargetStockId.Trim() });
                await LoadDividendsAsync(State.TargetStockId.Trim());
            }
            _chartNeedsRender = State.Data != null;
        }

        // 按「繪製圖表」：手動查詢，不再標示型態日
        public Task LoadChartData() => LoadAsync(null);

        // 切換 K 棒週期 (日／月／年) 與還原股價：完整 K 線會變，要重新載入；
        // 換週期時歷史區間回到該週期的預設，只換還原與否則保留 (日線時保留標示的型態日)
        protected Task OnModeSelected(ChartPeriod period, bool adjusted)
        {
            if (State.Period == period && State.Adjusted == adjusted) return Task.CompletedTask;
            if (State.Period != period)
            {
                State.Period = period;
                State.CandleCount = StockChartState.DefaultCount(period);
                State.FocusDate = null;   // 型態日只在日線標示
            }
            State.Adjusted = adjusted;
            return State.Data == null ? Task.CompletedTask : LoadAsync(State.FocusDate);
        }

        // 開關事件標記：用已載入的資料重畫
        protected void OnShowEventsChanged(ChangeEventArgs e)
        {
            State.ShowEvents = e.Value is true;
            if (State.Data != null) _chartNeedsRender = true;
        }

        // 改歷史區間 (下拉選單)：用已載入的完整 K 線重切範圍，不查資料庫
        protected void OnCountSelected(ChangeEventArgs e)
        {
            if (!int.TryParse(e.Value?.ToString(), out int count)) return;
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
                var data = await ChartService.LoadAsync(stockId, State.CandleCount, State.Display.Indicators, State.Adjusted, State.Period);
                if (data == null)
                {
                    Message = $"找不到代號 {stockId} 的股票資料。";
                    return;
                }

                // 標示的日期若不在顯示範圍內，自動改用能包含它的筆數選項
                State.FocusDate = focusDate;
                if (focusDate != null && State.Period == ChartPeriod.Day)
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
                await LoadDividendsAsync(stockId);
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

        // 除權息資訊只是附加顯示：查詢失敗 (例如資料表不存在) 只當作沒有資料，不影響圖表
        private async Task LoadDividendsAsync(string stockId)
        {
            try
            {
                State.Dividends = (await DividendRepository.GetByStockIdAsync(stockId)).ToList();
                State.ExEvents = (await ActionRepository.GetByStockIdAsync(stockId)).ToList();
                State.Eps = (await EpsRepository.GetByStockIdAsync(stockId)).ToList();
                State.MonthRevenues = (await MonthRevenueRepository.GetByStockIdAsync(stockId)).ToList();
                State.Incomes = (await IncomeRepository.GetByStockIdAsync(stockId)).ToList();
                State.BalanceItems = (await FinancialRepository.GetBalanceSheetAsync(stockId)).ToList();
                State.CashFlowItems = (await FinancialRepository.GetCashFlowAsync(stockId)).ToList();
                State.Holdings = (await HoldingRepository.GetByStockIdAsync(stockId)).ToList();
                // 歷史區間估價要原始價 (不是還原價)：多取一年，讓最早一天也有「近一年股利」可算殖利率
                string start = DateTime.Today.AddYears(-11).ToString("yyyy-MM-dd"), end = DateTime.Today.ToString("yyyy-MM-dd");
                State.RawCloses = (await PriceRepository.GetHistoricalPricesAsync(stockId, start, end))
                    .Where(p => p.ClosePrice is > 0).Select(p => (p.TradeDate, p.ClosePrice!.Value)).ToList();
            }
            catch
            {
                State.Dividends = new();
                State.ExEvents = new();
                State.Eps = new();
                State.MonthRevenues = new();
                State.Incomes = new();
                State.BalanceItems = new();
                State.CashFlowItems = new();
                State.Holdings = new();
                State.RawCloses = new();
            }
        }

        // 開關除權息標記：用已載入的資料重畫
        protected void OnShowDividendsChanged(bool show)
        {
            State.ShowDividends = show;
            if (State.Data != null) _chartNeedsRender = true;
        }

        // K 線下方「個股詳細」面板：切換 tab、股利法估價線開關
        protected void OnDetailTabChanged(string tab) => State.DetailTab = tab;

        // 股利法改平均年數 (5／10 年)：估價改變，K 線上若正畫著股利法的線就要重畫
        protected void OnDividendAvgYearsChanged(int years)
        {
            State.DividendAvgYears = years;
            if (State.Data != null && State.ValuationLines is "dividend" or "yieldHist") _chartNeedsRender = true;
        }

        // 歷史本益比區間法改回看年數：K 線上若正畫著它就要重畫
        protected void OnPeHistoryYearsChanged(int years)
        {
            State.PeHistoryYears = years;
            if (State.Data != null && State.ValuationLines == "peHist") _chartNeedsRender = true;
        }

        protected void OnValuationLinesChanged(string? method)
        {
            State.ValuationLines = method;
            if (State.Data != null) _chartNeedsRender = true;
        }

        private List<EpsYearRow> EpsYears => EpsReport.BuildYears(State.Eps);
        private List<RevenueRow> RevenueRows => RevenueReport.BuildMonthly(State.MonthRevenues);
        private List<BalanceRow> BalanceRows => FinancialReport.BuildBalance(State.BalanceItems);
        private List<CashFlowRow> CashFlowRows => FinancialReport.BuildCashFlow(State.CashFlowItems);
        private HoldingHistory? HoldingHist => HoldingReport.BuildHistory(State.Holdings);
        private HoldingSnapshot? Holding => HoldingReport.BuildLatest(State.Holdings);
        private List<MarginRow> MarginRows => RevenueReport.BuildMargins(State.Incomes);
        private DividendPriceRange? PriceRange => DividendReport.BuildPriceRange(State.Dividends, State.DividendAvgYears);
        private PeRange? PeRange => PeValuation.Build(State.Eps);
        private HistoricalPeRange? PeHistRange => HistoricalValuation.BuildPe(State.Eps, State.RawCloses, State.PeHistoryYears);
        private HistoricalYieldRange? YieldHistRange => HistoricalValuation.BuildYield(State.Dividends, State.RawCloses, State.DividendAvgYears);

        // K 線上的估價線 (高價／合理價／低價)：一次只畫一組 (State.ValuationLines 選的那一種)；沒選或該估價法沒有資料時不畫。
        // 估價是以「現在」的股利／EPS 算出的現價位：還原股價只調整除權息之前的舊價格，最新價位與原始價相同，所以還原日／月／年也畫在同樣的價位
        private List<object> ValuationLines()
        {
            var (high, fair, low) = State.ValuationLines switch
            {
                "dividend" when PriceRange is { } r => ((double?)r.High, r.Fair, r.Low),
                "pe" when PeRange is { } p => (p.High, p.Fair, p.Low),
                "peHist" when PeHistRange is { } h => (h.High, h.Fair, h.Low),
                "yieldHist" when YieldHistRange is { } y => (y.High, y.Fair, y.Low),
                _ => (null, 0, 0)
            };
            if (high == null) return new();
            return new List<object>
            {
                new { kind = "high", price = high.Value, text = $"高價 {high.Value:0.##}" },
                new { kind = "fair", price = fair, text = $"合理價 {fair:0.##}" },
                new { kind = "low", price = low, text = $"低價 {low:0.##}" },
            };
        }
        private string StockName
        {
            get
            {
                string label = State.Data?.Label ?? "";
                int space = label.IndexOf(' ');
                if (space < 0) return "";
                string name = label[(space + 1)..];
                int paren = name.IndexOf('（');
                return paren >= 0 ? name[..paren] : name;
            }
        }
        private List<DividendYearRow> DividendTable => DividendReport.BuildTable(State.Dividends, State.ExEvents,
            State.Eps.ToDictionary(e => (e.Year, e.Quarter), e => e.Eps));

        // 圖上的「息／權」標記：標籤例如「息 2.75」「權 0.5」「息 2.75 權 0.5」(元／股)；月線、年線同一根 K 棒內的合併
        private List<object> DividendMarkers()
        {
            if (!State.ShowDividends || State.Data == null || State.Dividends.Count == 0) return new();
            var data = State.Data;
            return DividendReport.BuildMarkers(State.Dividends, data.Candles.Select(c => c.Date).ToList(), data.Period)
                .Select(m => (object)new { date = m.Date, text = string.Join(" ", new[] { m.Cash > 0 ? $"息 {m.Cash:0.##}" : null, m.Stock > 0 ? $"權 {m.Stock:0.##}" : null }.Where(t => t != null)) })
                .ToList();
        }

        // 共用終端元件通知：價格軸、波段測距、缺口標記、缺口門檻改變 → 重畫圖表
        private void OnChartChanged()
        {
            if (State.Data != null) _chartNeedsRender = true;
        }

        // 前端畫完一筆 (或按 Esc 取消) 回呼：工具回到十字游標
        [JSInvokable]
        public Task OnDrawDone() => InvokeAsync(() => _surface?.NotifyDrawDone());

        // 圖上框選兩點後由 JS 回呼：算區間漲跌、最大回撤 (收盤對收盤，見 RangeMeasure)
        [JSInvokable]
        public Task<RangeStats?> MeasureRange(int from, int to) =>
            Task.FromResult(State.Data == null ? null : RangeMeasure.Measure(State.Data.Candles, from, to));

        // 匯出檔名用英文 (非 ASCII 檔名在部分瀏覽器／系統會被改成 download)：2330_daily_2026-12-02.png
        private string ExportName(string extension) =>
            $"{new string(State.TargetStockId.Trim().Where(char.IsLetterOrDigit).ToArray())}_{State.Period switch { ChartPeriod.Month => "monthly", ChartPeriod.Year => "yearly", _ => "daily" }}_{Last?.Date ?? DateTime.Today.ToString("yyyy-MM-dd")}{(State.Adjusted ? "_adj" : "")}.{extension}";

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
                var gaps = State.Terminal.Tools.ShowGaps
                    ? GapDetector.Detect(State.Data.FullCandles, State.Terminal.Tools.GapMinPct).Select(g => new { date = g.Date, isUp = g.IsUp, bottom = g.Bottom, top = g.Top }).ToList()
                    : null;
                await _jsModule.InvokeVoidAsync("renderStockChart", ContainerId, State.Data.Label, State.Data.Candles,
                    State.Display.VisibleMaNames, State.Display.OrderedSubCharts, State.Display.Indicators, State.FocusDate, _selfRef ??= DotNetObjectReference.Create(this), EventMarkers(), gaps, State.Terminal.Tools.RulerOn,
                    new { axisRight = State.Terminal.AxisRight, dividends = DividendMarkers(), valuation = ValuationLines(), draw = new { key = DrawKey, tool = State.Terminal.DrawTool, magnet = State.Terminal.Magnet, locked = State.Terminal.DrawLocked } });
                if (!_moduleShared) { _moduleShared = true; StateHasChanged(); }   // 共用終端元件的 Module 參數要等模組載入後才有，通知它更新一次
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

        // 畫線依標的分開存：還原價格與原始價格的價位不同，另存一份 (代號|adj)
        private string DrawKey => State.TargetStockId.Trim().ToUpperInvariant() + (State.Adjusted ? "|adj" : "");

        // 事件標記：日線直接對齊到交易日 (不是交易日時標在下一個交易日)；月線、年線先用日線對齊並算好事件當天的漲跌幅，再對應到該月／年的 K 棒；開關關閉時不畫
        private List<ChartEventMarker> EventMarkers()
        {
            if (!State.ShowEvents || State.Data == null) return new List<ChartEventMarker>();
            var data = State.Data;
            var candleDates = data.Candles.Select(c => c.Date).ToList();
            if (data.Period == ChartPeriod.Day) return ChartEventAligner.Align(State.Events, candleDates, data.Twii, data.MarketIndex);
            var daily = ChartEventAligner.Align(State.Events, data.DailyDates, data.Twii, data.MarketIndex);
            return ChartEventAligner.Remap(daily, candleDates, data.Period);
        }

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
