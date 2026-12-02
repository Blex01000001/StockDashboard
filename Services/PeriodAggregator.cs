using StockDashboard.Models;
using StockDashboard.Models.Entities;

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

        /// <summary>
        /// 三大法人 (個股，逐日) 合併成月、年：買賣超 (外資、外資自營商、投信、自營商、合計) 在期間內加總；
        /// 發行股數、外資持股、持股比率取期間最後一筆；日期 = 該期間 K 棒的日期 (periodDates 裡同期間的那一天)，這樣 K 棒才對得到。
        /// 不在 periodDates 內的期間 (例如早於顯示的資料) 略過；日線原樣回傳。
        /// </summary>
        public static List<InstitutionalDailyEntity> AggregateInstitutional(IEnumerable<InstitutionalDailyEntity> rows, IReadOnlyList<string> periodDates, ChartPeriod period)
        {
            if (period == ChartPeriod.Day) return rows.ToList();

            var dateByKey = new Dictionary<string, string>();
            foreach (var d in periodDates) dateByKey[KeyOf(d, period)] = d;

            static long? Sum(IEnumerable<long?> values) => values.Any(v => v != null) ? values.Sum(v => v ?? 0) : null;

            var result = new List<InstitutionalDailyEntity>();
            foreach (var group in rows.OrderBy(r => r.TradeDate, StringComparer.Ordinal).GroupBy(r => KeyOf(r.TradeDate, period)))
            {
                if (!dateByKey.TryGetValue(group.Key, out var date)) continue;
                var list = group.ToList();
                var last = list[^1];
                result.Add(new InstitutionalDailyEntity
                {
                    StockId = last.StockId, TradeDate = date,
                    ForeignNet = Sum(list.Select(r => r.ForeignNet)), ForeignDealerNet = Sum(list.Select(r => r.ForeignDealerNet)),
                    TrustNet = Sum(list.Select(r => r.TrustNet)), DealerNet = Sum(list.Select(r => r.DealerNet)), TotalNet = Sum(list.Select(r => r.TotalNet)),
                    IssuedShares = list.LastOrDefault(r => r.IssuedShares != null)?.IssuedShares,
                    ForeignShares = list.LastOrDefault(r => r.ForeignShares != null)?.ForeignShares,
                    ForeignHoldingPct = list.LastOrDefault(r => r.ForeignHoldingPct != null)?.ForeignHoldingPct
                });
            }
            return result;
        }
    }
}
