using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StockDashboard.Services;

namespace StockDashboard.Components.UpdateSources
{
    /// <summary>一鍵更新卡片：背景執行者是單例，離開頁面也繼續跑，回來時顯示目前進度或上次結果</summary>
    public partial class DailyUpdateSection : ComponentBase, IDisposable
    {
        [Inject] private IDailyUpdateRunner Runner { get; set; } = default!;
        [Inject] private ITwseSyncGate Gate { get; set; } = default!;
        [Inject] private IJSRuntime JS { get; set; } = default!;

        protected override void OnInitialized()
        {
            Runner.Changed += OnChanged;
            Gate.Changed += OnChanged;
        }

        private void OnChanged() => InvokeAsync(StateHasChanged);

        private void Start() => Runner.Start();

        private async Task StopAsync()
        {
            if (await SyncUi.ConfirmStopAsync(JS, "一鍵更新", "已更新的資料都已存入，再按一次會接著補")) Runner.Stop();
        }

        private static string StatusIcon(DailyStepStatus status) => status switch
        {
            DailyStepStatus.Done => "✅",
            DailyStepStatus.Failed => "❌",
            DailyStepStatus.Cancelled => "⏹",
            _ => "⏭"
        };

        public void Dispose()
        {
            // 只取消訂閱，背景同步繼續跑
            Runner.Changed -= OnChanged;
            Gate.Changed -= OnChanged;
        }
    }
}
