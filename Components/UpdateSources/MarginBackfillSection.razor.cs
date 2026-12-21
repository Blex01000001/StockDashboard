using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StockDashboard.Services;

namespace StockDashboard.Components.UpdateSources
{
    /// <summary>全市場融資融券歷史回補卡片 (逐日、可停止續跑；離開頁面就取消)；與其他證交所同步共用閘門，一次只跑一個</summary>
    public partial class MarginBackfillSection : ComponentBase, IDisposable
    {
        [Inject] private IMarginMarketBackfillService Backfill { get; set; } = default!;
        [Inject] private ITwseSyncGate Gate { get; set; } = default!;
        [Inject] private IJSRuntime Js { get; set; } = default!;

        public int Years { get; set; } = 5;
        public bool IsRunning { get; set; }
        public string StatusMessage { get; set; } = string.Empty;
        public bool IsError { get; set; }

        private CancellationTokenSource? _cts;

        protected override void OnInitialized() => Gate.Changed += OnGateChanged;

        private void OnGateChanged() => _ = InvokeAsync(StateHasChanged);

        public void Dispose()
        {
            Gate.Changed -= OnGateChanged;
            _cts?.Cancel();
        }

        public async Task Stop()
        {
            if (_cts == null || !await SyncUi.ConfirmStopAsync(Js, "融資融券回補", "再按一次「回補歷史」會從沒抓齊的日期接著跑")) return;
            _cts.Cancel();
        }

        public async Task Start()
        {
            if (IsRunning) return;
            if (!Gate.TryEnter("融資融券回補")) return;
            IsRunning = true;
            IsError = false;
            StatusMessage = "準備中...";
            _cts = new CancellationTokenSource();
            // 不用 Progress<T>：它把回報丟到另一個時間點執行，最後一筆可能在「完成」訊息之後才跑，蓋掉結果
            var progress = new InlineProgress(p =>
            {
                StatusMessage = $"回補中：{p.Done} / {p.Total} 個平日...";
                _ = InvokeAsync(StateHasChanged);
            });
            try
            {
                var r = await Backfill.BackfillAsync(Years, progress, _cts.Token);
                string summary = $"共 {r.DaysTotal} 個平日：新寫入 {r.DaysWritten} 個交易日（{r.RowsWritten} 筆）、已抓齊略過 {r.DaysSkipped} 天、假日 {r.Holidays} 天" +
                    (r.OtcMissing > 0 ? $"、櫃買無資料略過 {r.OtcMissing} 天" : "") + $"（請求 {r.Requests} 次）。";
                if (r.Error != null) { StatusMessage = $"融資融券回補失敗：{r.Error}（{summary}）"; IsError = true; }
                else if (r.Cancelled) StatusMessage = $"已停止。{summary}";
                else StatusMessage = $"回補完成。{summary}";
            }
            finally
            {
                IsRunning = false;
                Gate.Exit();
                _cts.Dispose();
                _cts = null;
            }
            await InvokeAsync(StateHasChanged);
        }

        private sealed class InlineProgress : IProgress<(int Done, int Total)>
        {
            private readonly Action<(int Done, int Total)> _report;
            public InlineProgress(Action<(int Done, int Total)> report) => _report = report;
            public void Report((int Done, int Total) value) => _report(value);
        }
    }
}
