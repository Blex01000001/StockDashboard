using StockDashboard.Models.Entities;

namespace StockDashboard.Services
{
    /// <summary>
    /// 把事件日期對齊到圖表的交易日 (使用者指定：不是交易日時對齊到「下一個交易日」)。
    /// 事件早於第一個交易日、或晚於最後一個交易日 (沒有下一個交易日) 時不顯示。
    /// </summary>
    public static class ChartEventAligner
    {
        /// <param name="events">已依股票篩選過的事件</param>
        /// <param name="dates">圖表的交易日 (yyyy-MM-dd，由舊到新)</param>
        /// <param name="taiex">加權指數日線 (由舊到新)；有給才會算「當天大盤漲跌幅」(TwiiChangePct)</param>
        /// <param name="sox">費半日線 (由舊到新)；有給才會算「事件日當天美股漲跌幅」(SoxChangePct，用事件原日期、不是對齊後的台股日)</param>
        public static List<ChartEventMarker> Align(IEnumerable<ChartEventEntity> events, IReadOnlyList<string> dates,
            IReadOnlyList<MarketIndexEntity>? taiex = null, IReadOnlyList<MarketIndexEntity>? sox = null)
        {
            var result = new List<ChartEventMarker>();
            if (dates.Count == 0) return result;

            // 日期 → 在加權指數序列的位置，用來找當天與前一個交易日的收盤
            Dictionary<string, int>? position = null;
            if (taiex is { Count: > 0 })
            {
                position = new Dictionary<string, int>();
                for (int r = 0; r < taiex.Count; r++) position[taiex[r].TradeDate] = r;
            }

            foreach (var e in events.OrderBy(e => e.EventDate, StringComparer.Ordinal).ThenBy(e => e.Id))
            {
                if (string.CompareOrdinal(e.EventDate, dates[0]) < 0) continue;   // 在資料範圍之前
                int index = FirstOnOrAfter(dates, e.EventDate);
                if (index < 0) continue;                                          // 在最後一個交易日之後
                var marker = new ChartEventMarker
                {
                    Date = dates[index], EventDate = e.EventDate, Title = e.Title, Note = e.Note,
                    TwiiChangePct = position == null ? null : ChangePct(taiex!, position, dates[index])
                };
                if (sox is { Count: > 0 }) (marker.SoxChangePct, marker.SoxDate) = SoxChange(sox, e.EventDate);
                result.Add(marker);
            }
            return result;
        }

        /// <summary>
        /// 月線、年線用：把「以日線對齊好的事件標記」對應到該月／年的 K 棒 (Date 改成那一根的日期)。
        /// 漲跌幅仍是事件當天的 (在日線上算好的)；該期間不在 candleDates 內 (例如早於顯示範圍) 的標記不顯示。
        /// </summary>
        public static List<ChartEventMarker> Remap(IEnumerable<ChartEventMarker> markers, IReadOnlyList<string> candleDates, ChartPeriod period)
        {
            var byKey = new Dictionary<string, string>();
            foreach (var d in candleDates) byKey[PeriodAggregator.KeyOf(d, period)] = d;
            var result = new List<ChartEventMarker>();
            foreach (var m in markers)
            {
                if (!byKey.TryGetValue(PeriodAggregator.KeyOf(m.Date, period), out var date)) continue;
                result.Add(new ChartEventMarker
                {
                    Date = date, EventDate = m.EventDate, Title = m.Title, Note = m.Note,
                    TwiiChangePct = m.TwiiChangePct, SoxChangePct = m.SoxChangePct, SoxDate = m.SoxDate
                });
            }
            return result;
        }

        // 該日加權指數收盤對前一個指數交易日的漲跌幅 (%，小數 1 位)；沒有該日資料或沒有前一日回傳 null
        private static double? ChangePct(IReadOnlyList<MarketIndexEntity> taiex, Dictionary<string, int> position, string date)
        {
            if (!position.TryGetValue(date, out int r) || r == 0 || taiex[r - 1].Close == 0) return null;
            return Math.Round((taiex[r].Close - taiex[r - 1].Close) / taiex[r - 1].Close * 100, 1);
        }

        // 事件日當天的美股漲跌：事件日 (不是美股交易日時取其後第一個美股交易日) 的收盤對前一個美股交易日。
        // 第一筆資料沒有前一日、或最近的美股交易日離事件日太遠 (來源資料沒涵蓋到事件日) 時回傳 null
        private const int MaxSoxGapDays = 7;

        private static (double? Pct, string? Date) SoxChange(IReadOnlyList<MarketIndexEntity> sox, string eventDate)
        {
            int lo = 0, hi = sox.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (string.CompareOrdinal(sox[mid].TradeDate, eventDate) < 0) lo = mid + 1; else hi = mid;
            }
            if (lo >= sox.Count || lo == 0 || sox[lo - 1].Close == 0) return (null, null);
            if (DateTime.TryParse(sox[lo].TradeDate, out var found) && DateTime.TryParse(eventDate, out var wanted) && (found - wanted).TotalDays > MaxSoxGapDays)
                return (null, null);
            return (Math.Round((sox[lo].Close - sox[lo - 1].Close) / sox[lo - 1].Close * 100, 1), sox[lo].TradeDate);
        }

        // 第一個 >= date 的位置，沒有回傳 -1 (二分搜尋)
        private static int FirstOnOrAfter(IReadOnlyList<string> dates, string date)
        {
            int lo = 0, hi = dates.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (string.CompareOrdinal(dates[mid], date) < 0) lo = mid + 1; else hi = mid;
            }
            return lo < dates.Count ? lo : -1;
        }
    }
}
