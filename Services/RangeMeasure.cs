using StockDashboard.Models.Patterns;

namespace StockDashboard.Services
{
    /// <summary>區間測距的結果 (收盤對收盤)</summary>
    public class RangeStats
    {
        public string StartDate { get; set; } = string.Empty;
        public string EndDate { get; set; } = string.Empty;
        public double StartClose { get; set; }
        public double EndClose { get; set; }
        public double ChangePoints { get; set; }        // 終點收盤 − 起點收盤
        public double ChangePct { get; set; }           // 相對起點收盤的 %
        public int TradingDays { get; set; }            // 區間內的 K 棒數 (含起點與終點)

        // 最大回撤：區間內「從某個高點到之後最低點」的最大跌幅 (收盤價)；區間內沒有下跌時為 null
        public double? MaxDrawdownPct { get; set; }     // 負數 (%)
        public double? MaxDrawdownPoints { get; set; }  // 負數 (點)
        public string? DrawdownPeakDate { get; set; }
        public string? DrawdownTroughDate { get; set; }
        public double? ReboundPct { get; set; }         // 從最大回撤低點到終點收盤的修復幅度 (%)
    }

    /// <summary>
    /// 區間漲跌幅與波段測距 (加權指數頁「多空損益區間測距」，使用者要求)：在 K 線上框選兩點，算區間漲跌點數、百分比、交易日數與期間最大回撤，
    /// 例如量化「4 月關稅衝擊」這類事件波段的跌幅與修復幅度。全部用收盤價。
    /// </summary>
    public static class RangeMeasure
    {
        /// <param name="candles">圖上的 K 線 (由舊到新)</param>
        /// <param name="from">框選的兩個位置 (0 起算，順序不拘；超出範圍會夾回)</param>
        public static RangeStats? Measure(IReadOnlyList<PatternCandle> candles, int from, int to)
        {
            if (candles.Count == 0) return null;
            int a = Math.Clamp(Math.Min(from, to), 0, candles.Count - 1);
            int b = Math.Clamp(Math.Max(from, to), 0, candles.Count - 1);
            double start = candles[a].Close;
            if (start == 0) return null;

            var stats = new RangeStats
            {
                StartDate = candles[a].Date, EndDate = candles[b].Date,
                StartClose = start, EndClose = candles[b].Close,
                ChangePoints = Math.Round(candles[b].Close - start, 2),
                ChangePct = Math.Round((candles[b].Close - start) / start * 100, 2),
                TradingDays = b - a + 1
            };

            // 最大回撤：一路記錄「到目前為止的最高收盤」，取跌幅最大的那一次
            int peak = a, bestPeak = -1, bestTrough = -1;
            double worst = 0;
            for (int i = a; i <= b; i++)
            {
                if (candles[i].Close > candles[peak].Close) peak = i;
                double drawdown = (candles[i].Close - candles[peak].Close) / candles[peak].Close;
                if (drawdown < worst) { worst = drawdown; bestPeak = peak; bestTrough = i; }
            }
            if (bestTrough >= 0)
            {
                stats.MaxDrawdownPct = Math.Round(worst * 100, 2);
                stats.MaxDrawdownPoints = Math.Round(candles[bestTrough].Close - candles[bestPeak].Close, 2);
                stats.DrawdownPeakDate = candles[bestPeak].Date;
                stats.DrawdownTroughDate = candles[bestTrough].Date;
                stats.ReboundPct = Math.Round((candles[b].Close - candles[bestTrough].Close) / candles[bestTrough].Close * 100, 2);
            }
            return stats;
        }
    }
}
