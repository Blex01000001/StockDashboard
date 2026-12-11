using StockDashboard.Models.Entities;

namespace StockDashboard.Services
{
    /// <summary>潛力掃描的倍數設定：買進價 = 平均現金股利 × BuyMultiple、賣出價 = × SellMultiple (預設 22／30，使用者指定)</summary>
    public record ValueScanOptions(double BuyMultiple = 22, double SellMultiple = 30, int Years = 5);

    /// <summary>
    /// 潛力掃描的一列：YtdEps = 最新一年到最新季的累計 EPS (YtdLabel 如「2026 Q3」，缺季為 null)；TtmEps = 近四季 EPS 合計；
    /// AvgEps = 近 EpsYears 個完整年度的平均年 EPS；AvgCash = 近 5 年平均現金股利；
    /// BuyPrice／SellPrice = AvgCash × 22／30；ExpectedReturnPct = SellPrice ÷ Close − 1 (%)；
    /// PayoutPct = 股利配發率 (%) = 近 5 年平均現金股利 ÷ 近五年平均 EPS (平均 EPS ≤ 0 為 null)；
    /// Pe = 本益比 = 最近收盤 ÷ 近 N 年平均 EPS (平均 EPS ≤ 0 為 null)；
    /// EstDividend = 近四季估算股利 = 近四季 EPS × 股利配發率；EstReturnPct = EstDividend × 賣出倍數 ÷ 最近收盤 − 1 (%)；
    /// EpsHolds = 近四季 EPS ≥ 近五年平均 EPS (EPS 沒有衰退)；Cheap = 收盤 ≤ BuyPrice (價格還沒反應)。
    /// </summary>
    public record ValueScanRow(string StockId, string? StockName, double? YtdEps, string? YtdLabel, double TtmEps, double AvgEps, int EpsYears,
        double AvgCash, int DividendYears, double Close, string CloseDate, double BuyPrice, double SellPrice, double ExpectedReturnPct,
        double? Pe, bool EpsHolds, bool Cheap, double? PayoutPct, double? EstDividend, double? EstReturnPct);

    public enum ValueScanSkip { NoClose, NoEps, NoDividend }

    /// <summary>EPS／股利潛力掃描的單檔計算 (純函式，不查資料庫)</summary>
    public static class ValueScanner
    {
        /// <summary>平均 EPS 至少要有幾個完整年度才算</summary>
        public const int MinEpsYears = 3;
        public const int AvgYears = 5;   // 預設的平均年數 (畫面可改，傳入 ValueScanOptions.Years)

        /// <summary>
        /// 算一檔股票的一列；資料不足時 Row 為 null、Skip 說明原因。
        /// 近五年平均 EPS = 最近 5 個「四季都有」的年度各自加總後平均 (至少 3 年)；近四季 EPS 必須連續且為正；平均現金股利同股利法 (近 5 年、最新年度沒配滿四季不計)。
        /// </summary>
        public static (ValueScanRow? Row, ValueScanSkip? Skip) Build(string stockId, string? name, IReadOnlyList<StockEpsEntity> eps,
            IReadOnlyList<StockDividendEntity> dividends, double? close, string? closeDate, ValueScanOptions options)
        {
            int years = Math.Max(1, options.Years);
            if (close is not > 0 || closeDate == null) return (null, ValueScanSkip.NoClose);

            var ttm = PeValuation.Build(eps);
            var byQuarter = eps.GroupBy(e => (e.Year, e.Quarter)).ToDictionary(g => g.Key, g => g.Last().Eps);
            var yearTotals = byQuarter.Keys.Select(k => k.Year).Distinct()
                .Where(y => Enumerable.Range(1, 4).All(q => byQuarter.ContainsKey((y, q))))
                .OrderByDescending(y => y).Take(years)
                .Select(y => Enumerable.Range(1, 4).Sum(q => byQuarter[(y, q)])).ToList();
            if (ttm == null || yearTotals.Count < Math.Min(MinEpsYears, years)) return (null, ValueScanSkip.NoEps);

            var range = DividendReport.BuildPriceRange(dividends, years);
            if (range == null || range.AvgCash <= 0) return (null, ValueScanSkip.NoDividend);

            // 目前為止的累計 EPS：最新一季所在年度的 Q1 ~ 該季
            var (lastYear, lastQuarter) = byQuarter.Keys.OrderBy(k => k.Year * 4 + k.Quarter).Last();
            double? ytd = Enumerable.Range(1, lastQuarter).All(q => byQuarter.ContainsKey((lastYear, q)))
                ? Enumerable.Range(1, lastQuarter).Sum(q => byQuarter[(lastYear, q)]) : null;

            double avgEps = yearTotals.Average();
            double? payout = avgEps > 0 ? range.AvgCash / avgEps * 100 : null;
            double? estDiv = payout == null ? null : ttm.TtmEps * payout.Value / 100;
            double buy = range.AvgCash * options.BuyMultiple, sell = range.AvgCash * options.SellMultiple;
            return (new ValueScanRow(stockId, name, ytd, ytd == null ? null : $"{lastYear} Q{lastQuarter}", ttm.TtmEps, avgEps, yearTotals.Count,
                range.AvgCash, range.Years, close.Value, closeDate, Math.Round(buy, 2), Math.Round(sell, 2),
                (sell / close.Value - 1) * 100, avgEps > 0 ? close.Value / avgEps : null, ttm.TtmEps >= avgEps, close.Value <= buy, payout, estDiv,
                estDiv == null ? null : (estDiv.Value * options.SellMultiple / close.Value - 1) * 100), null);
        }
    }
}
