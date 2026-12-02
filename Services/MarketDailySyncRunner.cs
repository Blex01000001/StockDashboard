namespace StockDashboard.Services
{
    /// <summary>逐日全市場日線同步的模式</summary>
    public enum MarketDailyMode
    {
        Backfill,   // 回補：2004 年起到今天
        Recent      // 更新到今天：從最後一個有資料的日期補到今天
    }

    public interface IMarketDailySyncRunner
    {
        bool IsRunning { get; }
        MarketDailyMode Mode { get; }
        MarketDailySyncProgress? Progress { get; }
        MarketDailySyncResult? LastResult { get; }

        // 狀態改變時觸發 (頁面據此重繪；可能在背景執行緒呼叫)
        event Action? Changed;

        // 開始同步 (背景執行，立即返回)；已在執行中則忽略
        void Start(MarketDailyMode mode);
        void Stop();
    }

    /// <summary>
    /// 逐日全市場日線同步的背景執行者 (單例)：回補要跑好幾個小時，所以不綁在頁面或連線上，
    /// 關閉分頁、切換頁面都會繼續跑 (網站程式本身關掉才會中止)；做法同 IndustryPriceSyncRunner。
    /// </summary>
    public class MarketDailySyncRunner : IMarketDailySyncRunner
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly object _lock = new();
        private CancellationTokenSource? _cts;

        public MarketDailySyncRunner(IServiceScopeFactory scopeFactory) => _scopeFactory = scopeFactory;

        public bool IsRunning { get; private set; }
        public MarketDailyMode Mode { get; private set; }
        public MarketDailySyncProgress? Progress { get; private set; }
        public MarketDailySyncResult? LastResult { get; private set; }
        public event Action? Changed;

        public void Start(MarketDailyMode mode)
        {
            lock (_lock)
            {
                if (IsRunning) return;
                IsRunning = true;
                Mode = mode;
                Progress = null;
                LastResult = null;
                _cts = new CancellationTokenSource();
            }
            Notify();
            var token = _cts!.Token;
            _ = Task.Run(() => RunAsync(mode, token));
        }

        public void Stop()
        {
            try { _cts?.Cancel(); }
            catch (ObjectDisposedException) { /* 剛好跑完 */ }
        }

        private async Task RunAsync(MarketDailyMode mode, CancellationToken token)
        {
            MarketDailySyncResult result;
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var service = scope.ServiceProvider.GetRequiredService<IMarketDailySyncService>();
                var progress = new DirectProgress(p => { Progress = p; Notify(); });
                result = mode == MarketDailyMode.Backfill
                    ? await service.BackfillAsync(progress, token)
                    : await service.SyncRecentAsync(progress, token);
            }
            catch (Exception ex)
            {
                result = new MarketDailySyncResult { Error = ex.Message };
            }
            lock (_lock)
            {
                LastResult = result;
                IsRunning = false;
                _cts?.Dispose();
                _cts = null;
            }
            Notify();
        }

        private void Notify()
        {
            try { Changed?.Invoke(); }
            catch (Exception) { /* 頁面已關閉等情況，不影響同步 */ }
        }

        // 不用 Progress<T>：它會用 SynchronizationContext 轉送，背景執行緒上直接更新即可
        private sealed class DirectProgress : IProgress<MarketDailySyncProgress>
        {
            private readonly Action<MarketDailySyncProgress> _action;
            public DirectProgress(Action<MarketDailySyncProgress> action) => _action = action;
            public void Report(MarketDailySyncProgress value) => _action(value);
        }
    }
}
