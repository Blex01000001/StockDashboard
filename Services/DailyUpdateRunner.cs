namespace StockDashboard.Services
{
    public interface IDailyUpdateRunner
    {
        bool IsRunning { get; }
        DailyUpdateProgress? Progress { get; }
        DailyUpdateResult? LastResult { get; }

        // 狀態改變時觸發 (頁面據此重繪；可能在背景執行緒呼叫)
        event Action? Changed;

        // 開始一鍵更新 (背景執行，立即返回)；已在執行中或有其他證交所同步在跑則忽略，回傳是否真的開始
        bool Start();
        void Stop();
    }

    /// <summary>
    /// 一鍵更新的背景執行者 (單例)：不綁頁面／連線 (關閉分頁也繼續跑)；做法同 MarketDailySyncRunner。
    /// 與其他證交所同步共用 ITwseSyncGate：一次只跑一個，避免請求頻率變兩倍。
    /// </summary>
    public class DailyUpdateRunner : IDailyUpdateRunner
    {
        public const string GateName = "一鍵更新";

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ITwseSyncGate _gate;
        private readonly object _lock = new();
        private CancellationTokenSource? _cts;

        public DailyUpdateRunner(IServiceScopeFactory scopeFactory, ITwseSyncGate gate)
        {
            _scopeFactory = scopeFactory;
            _gate = gate;
        }

        public bool IsRunning { get; private set; }
        public DailyUpdateProgress? Progress { get; private set; }
        public DailyUpdateResult? LastResult { get; private set; }
        public event Action? Changed;

        public bool Start()
        {
            if (IsRunning || !_gate.TryEnter(GateName)) return false;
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
            return true;
        }

        public void Stop()
        {
            try { _cts?.Cancel(); }
            catch (ObjectDisposedException) { /* 剛好跑完 */ }
        }

        private async Task RunAsync(CancellationToken token)
        {
            DailyUpdateResult result;
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var service = scope.ServiceProvider.GetRequiredService<IDailyUpdateService>();
                result = await service.RunAsync(new DirectProgress(p => { Progress = p; Notify(); }), token);
            }
            catch (Exception ex)
            {
                result = new DailyUpdateResult();
                result.Steps.Add(new DailyStepResult("一鍵更新", DailyStepStatus.Failed, ex.Message));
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
        private sealed class DirectProgress : IProgress<DailyUpdateProgress>
        {
            private readonly Action<DailyUpdateProgress> _action;
            public DirectProgress(Action<DailyUpdateProgress> action) => _action = action;
            public void Report(DailyUpdateProgress value) => _action(value);
        }
    }
}
