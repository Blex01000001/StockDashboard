namespace StockDashboard.Services
{
    public interface IMarketDailySyncRunner
    {
        bool IsRunning { get; }
        MarketDailySyncProgress? Progress { get; }
        MarketDailySyncResult? LastResult { get; }

        // 狀態改變時觸發 (頁面據此重繪；可能在背景執行緒呼叫)
        event Action? Changed;

        // 開始回補 (2004 年起，背景執行，立即返回)；已在執行中或有其他證交所同步在跑則忽略
        void Start();
        void Stop();
    }

    /// <summary>
    /// 逐日全市場日線「回補」的背景執行者 (單例)：回補要跑好幾個小時，所以不綁在頁面或連線上，
    /// 關閉分頁、切換頁面都會繼續跑 (網站程式本身關掉才會中止)；做法同 IndustryPriceSyncRunner。
    /// </summary>
    public class MarketDailySyncRunner : IMarketDailySyncRunner
    {
        public const string GateName = "全市場日線";

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ITwseSyncGate _gate;
        private readonly object _lock = new();
        private CancellationTokenSource? _cts;

        public MarketDailySyncRunner(IServiceScopeFactory scopeFactory, ITwseSyncGate gate)
        {
            _scopeFactory = scopeFactory;
            _gate = gate;
        }

        public bool IsRunning { get; private set; }
        public MarketDailySyncProgress? Progress { get; private set; }
        public MarketDailySyncResult? LastResult { get; private set; }
        public event Action? Changed;

        public void Start()
        {
            if (IsRunning || !_gate.TryEnter(GateName)) return;   // 證交所同步一次只跑一個
            lock (_lock)
            {
                IsRunning = true;
                Progress = null;
                LastResult = null;
                _cts = new CancellationTokenSource();
            }
            Notify();
            var token = _cts!.Token;
            _ = Task.Run(() => RunAsync(token));
        }

        public void Stop()
        {
            try { _cts?.Cancel(); }
            catch (ObjectDisposedException) { /* 剛好跑完 */ }
        }

        private async Task RunAsync(CancellationToken token)
        {
            MarketDailySyncResult result;
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var service = scope.ServiceProvider.GetRequiredService<IMarketDailySyncService>();
                var progress = new DirectProgress(p => { Progress = p; Notify(); });
                result = await service.BackfillAsync(progress, token);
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
            _gate.Exit();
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
