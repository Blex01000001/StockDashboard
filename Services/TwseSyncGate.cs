namespace StockDashboard.Services
{
    /// <summary>
    /// 證交所背景同步的「一次只跑一個」閘門 (單例)：全市場日線、依產業別批次、一鍵更新都會向證交所發請求，
    /// 同時跑會讓請求頻率變成兩倍 (請求間隔不可調短，會被封鎖)，所以一次只允許一個。
    /// </summary>
    public interface ITwseSyncGate
    {
        /// <summary>目前佔用中的同步名稱；沒有為 null</summary>
        string? Current { get; }

        /// <summary>嘗試取得；已有其他同步在跑回傳 false</summary>
        bool TryEnter(string name);

        void Exit();

        /// <summary>佔用狀態改變時觸發 (頁面據此重繪；可能在背景執行緒呼叫)</summary>
        event Action? Changed;
    }

    public class TwseSyncGate : ITwseSyncGate
    {
        private readonly object _lock = new();
        private string? _current;

        public string? Current { get { lock (_lock) return _current; } }
        public event Action? Changed;

        public bool TryEnter(string name)
        {
            lock (_lock)
            {
                if (_current != null) return false;
                _current = name;
            }
            Notify();
            return true;
        }

        public void Exit()
        {
            lock (_lock) _current = null;
            Notify();
        }

        private void Notify()
        {
            try { Changed?.Invoke(); }
            catch (Exception) { /* 頁面已關閉等情況，不影響同步 */ }
        }
    }
}
