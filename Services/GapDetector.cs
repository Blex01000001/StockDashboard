using StockDashboard.Models;

namespace StockDashboard.Services
{
    /// <summary>一個尚未完全回補的跳空缺口</summary>
    public class GapZone
    {
        public string Date { get; set; } = string.Empty;   // 缺口形成的那一天 (向上：當天最低價 > 前一天最高價；向下：當天最高價 < 前一天最低價)
        public bool IsUp { get; set; }
        public double Bottom { get; set; }                  // 目前還沒被回補的區間 (被部分回補後會縮小)
        public double Top { get; set; }
    }

    /// <summary>
    /// 跳空缺口自動偵測 (加權指數頁「跳空缺口標記」，使用者要求)：
    /// - 向上缺口：某天最低價 &gt; 前一天最高價，缺口 = [前一天最高價, 當天最低價]；向下缺口：某天最高價 &lt; 前一天最低價，缺口 = [當天最高價, 前一天最低價]
    /// - 缺口大小 (相對前一天的價格) 要 ≥ minPct (%) 才算，濾掉雜訊
    /// - 之後的 K 棒回到缺口內就縮小未回補區間，完全穿過就算回補、不再列出；只回傳「還沒完全回補」的缺口 (支撐／壓力帶)
    /// </summary>
    public static class GapDetector
    {
        public const double DefaultMinPct = 0.3;

        /// <param name="candles">由舊到新的 K 線 (用完整歷史，才看得到視窗之前形成、至今還沒回補的缺口)</param>
        public static List<GapZone> Detect(IReadOnlyList<StockDataPoint> candles, double minPct = DefaultMinPct)
        {
            var result = new List<GapZone>();
            for (int i = 1; i < candles.Count; i++)
            {
                var prev = candles[i - 1];
                var cur = candles[i];
                GapZone? gap = null;

                if (cur.Low > prev.High && prev.High > 0 && (cur.Low - prev.High) / prev.High * 100 >= minPct)
                    gap = new GapZone { Date = cur.Date, IsUp = true, Bottom = prev.High, Top = cur.Low };
                else if (cur.High < prev.Low && prev.Low > 0 && (prev.Low - cur.High) / prev.Low * 100 >= minPct)
                    gap = new GapZone { Date = cur.Date, IsUp = false, Bottom = cur.High, Top = prev.Low };
                if (gap == null) continue;

                bool filled = false;
                for (int j = i + 1; j < candles.Count && !filled; j++)
                {
                    var later = candles[j];
                    if (gap.IsUp)
                    {
                        if (later.Low <= gap.Bottom) filled = true;                 // 完全穿過：回補
                        else if (later.Low < gap.Top) gap.Top = later.Low;          // 部分回補：未回補區間縮小
                    }
                    else
                    {
                        if (later.High >= gap.Top) filled = true;
                        else if (later.High > gap.Bottom) gap.Bottom = later.High;
                    }
                }
                if (!filled) result.Add(gap);
            }
            return result;
        }
    }
}
