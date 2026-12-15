using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StockDashboard.Services;

namespace StockDashboard.Components.UpdateSources
{
    /// <summary>重大訊息單檔歷史回補卡片 (逐年查詢，可停止；離開頁面就取消)</summary>
    public partial class AnnouncementSection : ComponentBase, IDisposable
    {
        [Inject] private IAnnouncementBackfillService Backfill { get; set; } = default!;
        [Inject] private IJSRuntime Js { get; set; } = default!;

        public string StockId { get; set; } = string.Empty;
        public bool IsRunning { get; set; }
        public string StatusMessage { get; set; } = string.Empty;
        public bool IsError { get; set; }

        private CancellationTokenSource? _cts;

        public void Dispose() => _cts?.Cancel();

        public async Task Stop()
        {
            if (_cts == null || !await SyncUi.ConfirmStopAsync(Js, "重大訊息回補", "再按一次「回補歷史」會從沒抓到的年度接著跑")) return;
            _cts.Cancel();
        }

        public async Task Start()
        {
            if (IsRunning) return;
            IsRunning = true;
            IsError = false;
            StatusMessage = "查詢觀測站中...";
            _cts = new CancellationTokenSource();
            // 不用 Progress<T>：它把回報丟到另一個時間點執行，最後一筆可能在「完成」訊息之後才跑，蓋掉結果而卡在「回補中」
            var progress = new InlineProgress(p =>
            {
                StatusMessage = $"回補中：{p.Done} / {p.Total} 年...";
                _ = InvokeAsync(StateHasChanged);
            });
            try
            {
                var r = await Backfill.BackfillAsync(StockId, progress, _cts.Token);
                string summary = $"{r.StockId}：查詢 {r.YearsFetched} 年、略過已補過的 {r.YearsSkipped} 年（共 {r.YearsTotal} 年），新增 {r.Inserted} 則、濾掉除權息 {r.Filtered} 則。";
                if (r.Error != null) { StatusMessage = $"重大訊息回補失敗：{r.Error}（{summary}）"; IsError = true; }
                else if (r.Cancelled) StatusMessage = $"已停止。{summary}";
                else StatusMessage = $"回補完成。{summary}";
            }
            finally
            {
                IsRunning = false;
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
