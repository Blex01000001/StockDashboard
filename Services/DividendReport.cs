using System.Text.RegularExpressions;
using StockDashboard.Models.Entities;

namespace StockDashboard.Services
{
    /// <summary>歷史表的一格：現金股利、股票股利 (元／股)、殖利率 (小數，0.012 = 1.2%；除息前收盤不明為 null)</summary>
    public record DividendCell(double Cash, double Stock, double? Yield);

    /// <summary>歷史表的一列 = 一年 (西元)；Quarters 依序是 Q1~Q4 (該季沒有股利為 null)，Total 是全年合計</summary>
    public record DividendYearRow(int Year, DividendCell?[] Quarters, DividendCell Total);

    /// <summary>K 線上的除權息標記：Date = 對齊到圖上那根 K 棒的日期；Cash／Stock = 該根 K 棒內除息／除權的金額 (元／股)</summary>
    public record DividendMarker(string Date, double Cash, double Stock);

    /// <summary>
    /// 個股除權息資訊的計算 (純函式，不查資料庫)：
    /// - 歷史表：每次股利依「股利所屬期間」(如 111年第3季，民國年轉西元) 放進該年的 Q1~Q4；
    ///   沒有「第N季」的 (年配、半年配) 只計入該年合計。
    /// - 殖利率：現金股利 ÷ 該次除息日的前一交易日收盤 (StockExRightEvent.PreClose，原始價)；找不到對應的除息事件為 null。
    ///   全年合計的殖利率 = 各次殖利率加總，任何一次現金股利算不出殖利率時合計也是 null (不低估)。
    /// </summary>
    public static class DividendReport
    {
        private static readonly Regex PeriodPattern = new(@"^\s*(\d+)\s*年(?:\s*第\s*([1-4])\s*季)?", RegexOptions.Compiled);

        /// <summary>解析「111年第3季」→ (2022, 3)；「111年」→ (2022, null)；無法解析 → null</summary>
        public static (int Year, int? Quarter)? ParsePeriod(string period)
        {
            var m = PeriodPattern.Match(period ?? "");
            if (!m.Success) return null;
            int year = int.Parse(m.Groups[1].Value) + 1911;
            return (year, m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : null);
        }

        public static List<DividendYearRow> BuildTable(IEnumerable<StockDividendEntity> dividends, IEnumerable<StockCorporateActionEntity> exEvents)
        {
            var preClose = exEvents.GroupBy(e => e.ExDate).ToDictionary(g => g.Key, g => g.Last().PreClose);
            var parsed = dividends
                .Select(d => (Dividend: d, Period: ParsePeriod(d.Period)))
                .Where(x => x.Period != null)
                .Select(x => (x.Dividend, Year: x.Period!.Value.Year, Quarter: x.Period.Value.Quarter))
                .ToList();

            return parsed.GroupBy(x => x.Year).OrderBy(g => g.Key).Select(g =>
            {
                var quarters = new DividendCell?[4];
                for (int q = 1; q <= 4; q++)
                {
                    var items = g.Where(x => x.Quarter == q).Select(x => x.Dividend).ToList();
                    if (items.Count > 0) quarters[q - 1] = Cell(items, preClose);
                }
                return new DividendYearRow(g.Key, quarters, Cell(g.Select(x => x.Dividend).ToList(), preClose));
            }).ToList();
        }

        private static DividendCell Cell(List<StockDividendEntity> items, Dictionary<string, double> preClose)
        {
            double cash = items.Sum(d => d.CashDividend), stock = items.Sum(d => d.StockDividend);
            double yield = 0;
            foreach (var d in items.Where(d => d.CashDividend > 0))
            {
                if (!preClose.TryGetValue(d.CashExDate, out double pre) || pre <= 0) return new DividendCell(cash, stock, null);
                yield += d.CashDividend / pre;
            }
            return new DividendCell(cash, stock, cash > 0 ? yield : null);
        }

        /// <summary>
        /// K 線標記：每個除息日／除權日對到圖上的 K 棒 (日線 = 同一天；月線、年線 = 同一個月／年那一根)，同一根的合併。
        /// 不在 candleDates 內的 (早於顯示範圍、非交易日) 略過。
        /// </summary>
        public static List<DividendMarker> BuildMarkers(IEnumerable<StockDividendEntity> dividends, IReadOnlyList<string> candleDates, ChartPeriod period)
        {
            var dateByKey = new Dictionary<string, string>();
            foreach (var d in candleDates) dateByKey[PeriodAggregator.KeyOf(d, period)] = d;

            var byDate = new SortedDictionary<string, (double Cash, double Stock)>(StringComparer.Ordinal);
            void Add(string exDate, double cash, double stock)
            {
                if (string.IsNullOrEmpty(exDate) || (cash <= 0 && stock <= 0)) return;
                if (exDate.Length < 10 || !dateByKey.TryGetValue(PeriodAggregator.KeyOf(exDate, period), out var date)) return;
                byDate.TryGetValue(date, out var cur);
                byDate[date] = (cur.Cash + cash, cur.Stock + stock);
            }
            foreach (var d in dividends)
            {
                Add(d.CashExDate, d.CashDividend, 0);
                Add(d.StockExDate, 0, d.StockDividend);
            }
            return byDate.Select(kv => new DividendMarker(kv.Key, kv.Value.Cash, kv.Value.Stock)).ToList();
        }
    }
}
