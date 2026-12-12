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
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!string.IsNullOrWhiteSpace(FinMindToken.Current))
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", FinMindToken.Current);
            return base.SendAsync(request, cancellationToken);
        }
    }
}
