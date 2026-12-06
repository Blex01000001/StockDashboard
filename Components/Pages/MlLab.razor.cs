using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StockDashboard.Models.Ml;
using StockDashboard.Repositories.Interfaces;
using StockDashboard.Services;
using StockDashboard.Services.Ml;

namespace StockDashboard.Components.Pages
{
    public partial class MlLab : ComponentBase, IDisposable
    {
        [Inject] private IScanRequestBuilder ScanRequestBuilder { get; set; } = default!;
        [Inject] private IFeatureExportService ExportService { get; set; } = default!;
        [Inject] private IFeatureStoreRepository FeatureStore { get; set; } = default!;
        [Inject] private IModelCatalog ModelCatalog { get; set; } = default!;
        [Inject] protected MlUiLauncher Launcher { get; set; } = default!;
        [Inject] protected MlPaths Paths { get; set; } = default!;
        [Inject] protected MlLabState State { get; set; } = default!;
        [Inject] private IJSRuntime Js { get; set; } = default!;
        [Inject] protected PatternScanState Scan { get; set; } = default!;

        protected List<FeatureDatasetInfo> Datasets { get; private set; } = new();
        protected List<ModelInfo> Models { get; private set; } = new();
        protected bool UiReachable { get; private set; }

        private Timer? _poll;
        private bool _disposed;
        private bool _openWhenReady;   // 這次是從本頁按「啟動」的：訓練介面準備好時自動開新分頁

        protected int ProgressPercent => State.ProgressTotal == 0 ? 0 : Math.Min(100, State.ProgressDone * 100 / State.ProgressTotal);

        protected static string Dim(bool enabled) => enabled ? string.Empty : "dim";
        protected static string Meta(FeatureDatasetInfo d, string key) => d.Meta.TryGetValue(key, out var v) ? v : "";

        protected override async Task OnInitializedAsync()
        {
            await ReloadAsync();
            // 啟動中的訓練介面每 2 秒檢查一次是否已經可以連線 (第一次安裝套件要幾分鐘)
            _poll = new Timer(_ => _ = InvokeAsync(async () =>
            {
                if (_disposed) return;
                bool reachable = await Task.Run(Launcher.IsReachable);
                if (reachable != UiReachable || Launcher.OwnsRunningProcess) { UiReachable = reachable; StateHasChanged(); }
                if (reachable && _openWhenReady)
                {
                    _openWhenReady = false;
                    // 不是使用者按鍵直接觸發，瀏覽器可能擋彈出視窗；擋掉時用「開啟訓練介面」按鈕
                    try { await Js.InvokeVoidAsync("open", Launcher.Url, "_blank"); } catch (Exception) { /* 連線中斷等，略過 */ }
                }
            }), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
        }

        private async Task ReloadAsync()
        {
            Models = ModelCatalog.List();
            try { Datasets = await FeatureStore.ListAsync(Paths.DataDir); }
            catch (Exception ex) { Datasets = new(); State.Message = $"讀取資料集失敗: {ex.Message}"; }
            UiReachable = await Task.Run(Launcher.IsReachable);
        }

        protected async Task RefreshStatus() => await ReloadAsync();

        protected void StartUi()
        {
            var (ok, message) = Launcher.Start();
            State.Message = ok ? string.Empty : message;
            _openWhenReady = ok;
        }

        protected async Task StopUi()
        {
            _openWhenReady = false;
            Launcher.Stop();
            await Task.Delay(300);
            await ReloadAsync();
        }

        protected async Task DeleteDataset(FeatureDatasetInfo dataset)
        {
            try
            {
                foreach (var file in new[] { dataset.Path, dataset.Path + "-wal", dataset.Path + "-shm" })
                    if (File.Exists(file)) File.Delete(file);
            }
            catch (IOException ex) { State.Message = $"刪除失敗（訓練介面可能正在使用這個檔案）: {ex.Message}"; }
            await ReloadAsync();
        }

        // ── 匯出 ──

        protected void CancelExport() => State.Cancel?.Cancel();

        protected async Task ExportAsync()
        {
            if (State.IsExporting) return;
            State.Message = string.Empty;

            string name = new string(State.DatasetName.Trim().Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' ? c : '_').ToArray()).Trim('_');
            if (name.Length == 0) { State.Message = "請輸入資料集名稱（可用中英文、數字、底線、減號）。"; return; }
            if (!int.TryParse(State.HoldDays?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int hold) || hold < 1 || hold > 250) { State.Message = "標籤持有天數請輸入 1 ~ 250 的整數。"; return; }
            if (!int.TryParse(State.Stride?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int stride) || stride < 1 || stride > 60) { State.Message = "取樣間隔請輸入 1 ~ 60 的整數。"; return; }
            if (!double.TryParse(State.FeeDiscountText?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double discount) || discount < 0 || discount > 10)
            { State.Message = "券商折扣請輸入 0 ~ 10（例如 2 = 兩折）。"; return; }

            var built = await ScanRequestBuilder.BuildAsync(Scan);
            if (built.Request is not { } request) { State.Message = built.Error ?? "訊號設定有誤。"; return; }

            State.IsExporting = true;
            State.LastResult = null;
            State.ProgressDone = 0;
            State.ProgressTotal = request.StockIds.Count;
            State.ProgressText = "準備中…";
            State.Cancel = new CancellationTokenSource();
            StateHasChanged();
            await Task.Delay(30);

            var progress = new Progress<(int Done, int Total, string Message)>(p => InvokeAsync(() =>
            {
                State.ProgressDone = p.Done; State.ProgressTotal = Math.Max(p.Total, 1); State.ProgressText = p.Message;
                StateHasChanged();
            }));
            try
            {
                var options = new FeatureExportOptions { DatasetName = name, Scan = request, Mode = State.Mode, Stride = stride, HoldDays = hold, FeeDiscount = discount / 10 };
                var path = Path.Combine(Paths.DataDir, name + ".db");
                // 匯出是 CPU 與磁碟密集的工作，放到背景執行緒，避免卡住畫面的連線
                State.LastResult = await Task.Run(() => ExportService.ExportAsync(options, path, progress, State.Cancel.Token));
                if (State.LastResult.Rows == 0) State.Message = "沒有產生任何資料列（範圍內沒有足夠的歷史資料或訊號）；請放寬訊號設定的日期、成交量範圍或型態。";
            }
            catch (OperationCanceledException) { State.Message = "已取消匯出（未完成的檔案不可使用，請重新匯出）。"; }
            catch (Exception ex) { State.Message = $"匯出失敗: {ex.Message}"; }
            finally
            {
                State.IsExporting = false;
                State.Cancel?.Dispose();
                State.Cancel = null;
            }
            if (!_disposed) await ReloadAsync();
        }

        public void Dispose()
        {
            _disposed = true;
            _poll?.Dispose();
        }
    }
}
