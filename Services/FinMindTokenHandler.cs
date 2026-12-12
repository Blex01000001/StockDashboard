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

        /// <summary>會員 Token 的請求間隔 (毫秒)：額度 600 次／小時 (平均 6 秒一次) 遠比間隔先用完，所以預設只留 1 秒，避免連發被擋；FinMind 官方沒公布每秒上限</summary>
        public static int MemberDelayMs { get; set; } = 1000;   // 啟動時由 FinMind:MemberRequestDelayMs 設定

        /// <summary>目前流程的請求間隔：帶會員 Token 時取較短者，匿名維持原設定</summary>
        public static int DelayMs(int anonymousMs) => string.IsNullOrWhiteSpace(Current) ? anonymousMs : Math.Min(anonymousMs, MemberDelayMs);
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
