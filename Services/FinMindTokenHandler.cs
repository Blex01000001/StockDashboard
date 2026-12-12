namespace StockDashboard.Services
{
    /// <summary>
    /// 目前這段非同步流程要使用的 FinMind 會員 Token (AsyncLocal：只影響設定它的那條流程，
    /// 所以「會員回補」帶 Token、其他同步仍是匿名，互不干擾)。
    /// </summary>
    public static class FinMindToken
    {
        private static readonly AsyncLocal<string?> _current = new();
        public static string? Current { get => _current.Value; set => _current.Value = value; }

        private static readonly AsyncLocal<int?> _delay = new();

        /// <summary>這次回補指定的請求間隔 (毫秒)：匿名與會員共用，只影響設定它的那條流程；null = 用各同步服務自己的設定 (FinMind:RequestDelayMs)</summary>
        public static int? DelayOverrideMs { get => _delay.Value; set => _delay.Value = value; }

        /// <summary>目前流程的請求間隔：回補指定了就用它，否則維持原設定</summary>
        public static int DelayMs(int configuredMs) => DelayOverrideMs ?? configuredMs;
    }

    /// <summary>有設定 FinMindToken.Current 時，在 FinMind 請求加上 Authorization: Bearer (會員額度 600 次／小時)；沒設定就維持匿名</summary>
    public class FinMindTokenHandler : DelegatingHandler
    {
        /// <summary>連線層錯誤 (DNS、連線被重設、逾時等，請求沒到達 FinMind，不佔額度) 的重試等待；全部用完仍失敗才丟出例外</summary>
        public TimeSpan[] RetryDelays { get; set; } = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15)];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string? token = FinMindToken.Current;
            for (int attempt = 0; ; attempt++)
            {
                // HttpRequestMessage 送出後不能重送，每次重試都複製一份 (FinMind 都是 GET，沒有內容)
                var message = attempt == 0 ? request : Clone(request);
                if (!string.IsNullOrWhiteSpace(token))
                    message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                try
                {
                    return await base.SendAsync(message, cancellationToken);
                }
                catch (HttpRequestException ex) when (!cancellationToken.IsCancellationRequested)
                {
                    if (attempt >= RetryDelays.Length)
                        throw new HttpRequestException($"{ex.Message}（{Innermost(ex)}；已重試 {attempt} 次）", ex);
                    await Task.Delay(RetryDelays[attempt], cancellationToken);
                }
            }
        }

        private static string Innermost(Exception ex)
        {
            while (ex.InnerException != null) ex = ex.InnerException;
            return $"{ex.GetType().Name}: {ex.Message}";
        }

        private static HttpRequestMessage Clone(HttpRequestMessage request)
        {
            var clone = new HttpRequestMessage(request.Method, request.RequestUri) { Version = request.Version };
            foreach (var h in request.Headers) clone.Headers.TryAddWithoutValidation(h.Key, h.Value);
            return clone;
        }
    }
}
