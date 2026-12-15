using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StockDashboard.Services;

namespace StockDashboard.Components.UpdateSources
{
    /// <summary>集保結算所單檔股權分散歷史回補卡片 (逐週查詢，可停止；離開頁面就取消)</summary>
    public partial class TdccHoldingSection : ComponentBase, IDisposable
    {
        [Inject] private ITdccHoldingBackfillService Backfill { get; set; } = default!;
        [Inject] private IJSRuntime Js { get; set; } = default!;

        public string StockId { get; set; } = string.Empty;
        public bool IsRunning { get; set; }
        public string StatusMessage { get; set; } = string.Empty;
        public bool IsError { get; set; }

        private CancellationTokenSource? _cts;

        public void Dispose() => _cts?.Cancel();

        public async Task Stop()
        {
            if (_cts == null || !await SyncUi.ConfirmStopAsync(Js, "股權分散回補", "再按一次「回補歷史」會從沒抓到的週接著跑")) return;
            _cts.Cancel();
        }

        public async Task Start()
        {
            if (IsRunning) return;
            IsRunning = true;
            IsError = false;
            StatusMessage = "查詢可選日期中...";
            _cts = new CancellationTokenSource();
            var progress = new Progress<(int Done, int Total)>(p =>
            {
                StatusMessage = $"回補中：{p.Done} / {p.Total} 週...";
                _ = InvokeAsync(StateHasChanged);
            });
            try
            {
                var r = await Backfill.BackfillAsync(StockId, progress, _cts.Token);
                string summary = $"{r.StockId}：新寫入 {r.WeeksWritten} 週、已有而略過 {r.WeeksSkipped} 週（集保可選共 {r.WeeksAvailable} 週）。";
                if (r.Error != null) { StatusMessage = $"股權分散回補失敗：{r.Error}（{summary}）"; IsError = true; }
                else if (r.Cancelled) StatusMessage = $"已停止。{summary}";
                else StatusMessage = $"回補完成。{summary}";
            }
            finally
            {
                IsRunning = false;
                _cts.Dispose();
                _cts = null;
            }
        }
    }
}
