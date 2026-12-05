using StockDashboard.Models;
using StockDashboard.Models.Patterns;

namespace StockDashboard.Services.Patterns
{
    /// <summary>MACD 柱狀圖 (OSC = DIF − MACD) 條件</summary>
    public enum MacdCondition
    {
        None,       // 不限
        Positive,   // 正值：OSC &gt; 0
        Negative,   // 負值：OSC &lt; 0
        CrossUp     // 由負轉正：前一天 OSC ≤ 0、當天 OSC &gt; 0
    }

    /// <summary>
    /// 型態掃描的技術條件 (使用者指定)：型態成立「當天」的指標值要符合，才算符合 (與成交量範圍同一種做法：先比對型態，再用條件過濾)。
    /// 指標參數用掃描時的指標設定 (MACD 12/26/9、KD 9/3/3、RSI 長週期 12)；每項預設不限；指標資料不足 (暖機期) 視為不符合。
    /// </summary>
    public class TechnicalConditions
    {
        /// <summary>均線多頭排列：依序列出均線週期 (短到長，例如 5, 20, 60)，要求 MA5 &gt; MA20 &gt; MA60 (嚴格大於)；空 = 不限</summary>
        public int[] MaOrder { get; set; } = Array.Empty<int>();

        /// <summary>RSI (長週期，預設 12) 範圍，含邊界；null = 該端不限</summary>
        public double? RsiMin { get; set; }
        public double? RsiMax { get; set; }

        public MacdCondition Macd { get; set; } = MacdCondition.None;

        /// <summary>KD 黃金交叉 (K 由下往上穿過 D：前一天 K ≤ D、當天 K &gt; D)：近 N 天內 (含型態成立當天) 發生過；0 = 不限，1 = 只看當天</summary>
        public int KdCrossDays { get; set; }

        public bool IsEmpty => MaOrder.Length < 2 && RsiMin == null && RsiMax == null && Macd == MacdCondition.None && KdCrossDays <= 0;

        /// <summary>顯示用：條件摘要，例如「均線 5>20>60、RSI 30~70」；沒有條件為空字串</summary>
        public string Describe()
        {
            var parts = new List<string>();
            if (MaOrder.Length >= 2) parts.Add("均線 " + string.Join(">", MaOrder));
            if (RsiMin != null || RsiMax != null) parts.Add($"RSI {(RsiMin?.ToString("0.##") ?? "")}~{(RsiMax?.ToString("0.##") ?? "")}");
            if (Macd != MacdCondition.None) parts.Add("MACD " + Macd switch { MacdCondition.Positive => "正值", MacdCondition.Negative => "負值", _ => "由負轉正" });
            if (KdCrossDays > 0) parts.Add(KdCrossDays == 1 ? "KD 當天黃金交叉" : $"KD 近 {KdCrossDays} 天黃金交叉");
            return string.Join("、", parts);
        }

        /// <summary>
        /// 對一檔股票的完整日線 (由舊到新) 建立判斷函式：傳入型態成立日的索引，回傳是否符合所有條件。
        /// 只計算有用到的指標；沒有任何條件回傳 null (不過濾)。
        /// </summary>
        public Func<int, bool>? BuildFilter(IReadOnlyList<StockDataPoint> candles, IndicatorSettings settings)
        {
            if (IsEmpty) return null;
            var closes = candles.Select(c => c.Close).ToList();
            var checks = new List<Func<int, bool>>();

            if (MaOrder.Length >= 2)
            {
                var mas = MaOrder.Select(p => TechnicalIndicators.MovingAverage(closes, p)).ToList();
                checks.Add(i =>
                {
                    for (int k = 0; k < mas.Count - 1; k++)
                        if (mas[k][i] is not double a || mas[k + 1][i] is not double b || a <= b) return false;
                    return mas[^1][i] != null;
                });
            }

            if (RsiMin != null || RsiMax != null)
            {
                var rsi = TechnicalIndicators.Rsi(closes, settings.RsiSlow);
                checks.Add(i => rsi[i] is double v && (RsiMin == null || v >= RsiMin) && (RsiMax == null || v <= RsiMax));
            }

            if (Macd != MacdCondition.None)
            {
                var osc = TechnicalIndicators.Macd(closes, settings.MacdFast, settings.MacdSlow, settings.MacdSignal).Histogram;
                var mode = Macd;
                checks.Add(i => osc[i] is double now && mode switch
                {
                    MacdCondition.Positive => now > 0,
                    MacdCondition.Negative => now < 0,
                    _ => i > 0 && osc[i - 1] is double before && before <= 0 && now > 0
                });
            }

            if (KdCrossDays > 0)
            {
                var (k, d) = TechnicalIndicators.Kd(candles.Select(c => c.High).ToList(), candles.Select(c => c.Low).ToList(), closes, settings.KdPeriod, settings.KdKSmooth, settings.KdDSmooth);
                int days = KdCrossDays;
                checks.Add(i =>
                {
                    for (int t = i; t > i - days && t > 0; t--)
                        if (k[t] is double kn && d[t] is double dn && k[t - 1] is double kp && d[t - 1] is double dp && kp <= dp && kn > dn) return true;
                    return false;
                });
            }

            return i => checks.All(c => c(i));
        }
    }
}
