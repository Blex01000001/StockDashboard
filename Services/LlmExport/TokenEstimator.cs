namespace StockDashboard.Services.LlmExport
{
    /// <summary>
    /// 粗估文字送進 LLM 會用掉多少 token（只供參考，誤差約 ±20%）：
    /// 中日韓字元約 1 字 1 token；其餘（數字、英文代號、符號）約 3.5 個字元 1 token。
    /// </summary>
    public static class TokenEstimator
    {
        public const int YellowFrom = 10_000;  // 1 萬以上黃色
        public const int RedFrom = 30_000;     // 超過 3 萬紅色

        public static int Estimate(string? text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int cjk = 0, other = 0;
            foreach (var c in text)
            {
                if (IsWide(c)) cjk++;
                else other++;
            }
            return cjk + (int)Math.Ceiling(other / 3.5);
        }

        /// <summary>回傳 CSS 等級：ok（綠）、warn（黃）、high（紅）。</summary>
        public static string Level(int tokens) => tokens > RedFrom ? "high" : tokens >= YellowFrom ? "warn" : "ok";

        private static bool IsWide(char c) =>
            (c >= 0x2E80 && c <= 0x9FFF) || (c >= 0xAC00 && c <= 0xD7AF) || (c >= 0xF900 && c <= 0xFAFF) || (c >= 0xFF00 && c <= 0xFFEF) || (c >= 0x3000 && c <= 0x303F);
    }
}
