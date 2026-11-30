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
        public static List<ChartEventMarker> Align(IEnumerable<ChartEventEntity> events, IReadOnlyList<string> dates, IReadOnlyList<MarketIndexEntity>? taiex = null)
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
                result.Add(new ChartEventMarker
                {
                    Date = dates[index], EventDate = e.EventDate, Title = e.Title, Note = e.Note,
                    TwiiChangePct = position == null ? null : ChangePct(taiex!, position, dates[index])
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
