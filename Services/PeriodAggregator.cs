using StockDashboard.Models;

namespace StockDashboard.Services
{
    /// <summary>K 棒週期 (加權指數頁的「日／月／年」)</summary>
    public enum ChartPeriod { Day, Month, Year }

    /// <summary>
    /// 把日線合併成月線、年線：開盤取期間第一天、收盤取最後一天、最高取最大、最低取最小、成交量加總。
    /// 合併後那根的日期 = 該期間最後一個交易日 (事件對齊時，期間內的事件都對應到這一根)。
    /// </summary>
    public static class PeriodAggregator
    {
        /// <summary>日期所屬期間的代號：月 = "yyyy-MM"、年 = "yyyy"、日 = 日期本身</summary>
        public static string KeyOf(string date, ChartPeriod period) => period switch
        {
            ChartPeriod.Month => date[..7],
            ChartPeriod.Year => date[..4],
            _ => date
        };

        /// <param name="daily">日線 (由舊到新)</param>
        public static List<StockDataPoint> Aggregate(IReadOnlyList<StockDataPoint> daily, ChartPeriod period)
        {
            if (period == ChartPeriod.Day) return daily.ToList();

            var result = new List<StockDataPoint>();
            StockDataPoint? current = null;
            string? currentKey = null;
            foreach (var d in daily)
            {
                string key = KeyOf(d.Date, period);
                if (current == null || key != currentKey)
                {
                    current = new StockDataPoint { Date = d.Date, Open = d.Open, High = d.High, Low = d.Low, Close = d.Close, Volume = d.Volume };
                    currentKey = key;
                    result.Add(current);
                    continue;
                }
                current.Date = d.Date;   // 期間最後一個交易日
                current.High = Math.Max(current.High, d.High);
                current.Low = Math.Min(current.Low, d.Low);
                current.Close = d.Close;
                current.Volume += d.Volume;
            }
            return result;
        }
    }
}
