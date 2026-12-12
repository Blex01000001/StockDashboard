namespace StockDashboard.Services
{
    /// <summary>
    /// 月資料、季資料的「最近一次應該更新的日期」：同步日期 &gt;= 這個日期就視為最新 (一個月／一季只需要更新一次)。
    /// 月營收：每月 10 日前公布上月營收 → 每月 11 日起才抓得到新的一個月。
    /// 財報與股利 (季)：Q1 5/15、Q2 8/14、Q3 11/14 前公布，年報 3/31 前公布 → 4/1、5/16、8/15、11/15 起才有新一季。
    /// </summary>
    public static class ReleaseCalendar
    {
        public static DateTime MonthlySince(DateTime today)
        {
            var since = new DateTime(today.Year, today.Month, 11);
            return today.Date < since ? since.AddMonths(-1) : since;
        }

        public static DateTime QuarterlySince(DateTime today)
        {
            DateTime best = DateTime.MinValue;
            foreach (int year in new[] { today.Year - 1, today.Year })
                foreach (var d in new[] { new DateTime(year, 4, 1), new DateTime(year, 5, 16), new DateTime(year, 8, 15), new DateTime(year, 11, 15) })
                    if (d <= today.Date && d > best) best = d;
            return best;
        }
    }
}
