using StockDashboard.Models.Entities;

namespace StockDashboard.Services
{
    /// <summary>
    /// 資產負債表的一列 (一季底的存量，元)：科目沒有資料為 null。
    /// Equity 沒有直接的科目時用 資產總額 − 負債總額；DebtRatio = 負債 ÷ 資產 (%)；CurrentRatio = 流動資產 ÷ 流動負債 (%)
    /// </summary>
    public record BalanceRow(int Year, int Quarter, double? Cash, double? CurrentAssets, double? TotalAssets,
        double? CurrentLiabilities, double? Liabilities, double? Equity, double? DebtRatio, double? CurrentRatio);

    /// <summary>
    /// 現金流量表的一列 (單季，元)：FinMind 給的是年初累計，單季 = 本季累計 − 上季累計 (Q1 就是累計本身；上季缺資料為 null)。
    /// FreeCashFlow = 營業 + 投資活動現金流 (簡化算法，不單獨扣資本支出)
    /// </summary>
    public record CashFlowRow(int Year, int Quarter, double? Operating, double? Investing, double? Financing, double? FreeCashFlow);

    /// <summary>資產負債表、現金流量表的整理 (純函式，不查資料庫)。科目先比 FinMind 英文代號，找不到再比中文原名。</summary>
    public static class FinancialReport
    {
        private static readonly string[] CashTypes = { "CashAndCashEquivalents" };
        private static readonly string[] CurrentAssetTypes = { "CurrentAssets", "TotalCurrentAssets" };
        private static readonly string[] AssetTypes = { "TotalAssets", "Assets" };
        private static readonly string[] CurrentLiabilityTypes = { "CurrentLiabilities", "TotalCurrentLiabilities" };
        private static readonly string[] LiabilityTypes = { "Liabilities", "TotalLiabilities" };
        private static readonly string[] EquityTypes = { "Equity", "TotalEquity" };

        private static readonly string[] OperatingTypes = { "CashFlowsFromOperatingActivities", "NetCashInflowFromOperatingActivities", "CashProvidedByOperatingActivities" };
        private static readonly string[] InvestingTypes = { "CashProvidedByInvestingActivities", "CashFlowsFromInvestingActivities", "NetCashInflowFromInvestingActivities" };
        private static readonly string[] FinancingTypes = { "CashFlowsProvidedFromFinancingActivities", "CashFlowsFromFinancingActivities", "NetCashInflowFromFinancingActivities" };

        /// <summary>由新到舊的資產負債表列</summary>
        public static List<BalanceRow> BuildBalance(IEnumerable<StockFinancialItemEntity> items)
        {
            return ByQuarter(items).OrderByDescending(kv => kv.Key.Year).ThenByDescending(kv => kv.Key.Quarter).Select(kv =>
            {
                var q = kv.Value;
                double? cash = Pick(q, CashTypes, "現金及約當現金");
                double? ca = Pick(q, CurrentAssetTypes, "流動資產合計", "流動資產總計");
                double? assets = Pick(q, AssetTypes, "資產總額", "資產總計");
                double? cl = Pick(q, CurrentLiabilityTypes, "流動負債合計", "流動負債總計");
                double? liab = Pick(q, LiabilityTypes, "負債總額", "負債總計");
                double? equity = Pick(q, EquityTypes, "權益總額", "權益總計") ?? (assets != null && liab != null ? assets - liab : null);
                double? debt = assets is { } a && a != 0 && liab is { } l ? l / a * 100 : null;
                double? current = cl is { } c && c != 0 && ca is { } x ? x / c * 100 : null;
                return new BalanceRow(kv.Key.Year, kv.Key.Quarter, cash, ca, assets, cl, liab, equity, debt, current);
            }).Where(r => r.TotalAssets != null || r.Liabilities != null || r.Equity != null).ToList();
        }

        /// <summary>由新到舊的單季現金流量列 (累計相減)</summary>
        public static List<CashFlowRow> BuildCashFlow(IEnumerable<StockFinancialItemEntity> items)
        {
            var byQ = ByQuarter(items);
            double? Single(int year, int quarter, string[] types, string name)
            {
                if (!byQ.TryGetValue((year, quarter), out var cur) || Pick(cur, types, name) is not { } now) return null;
                if (quarter == 1) return now;
                return byQ.TryGetValue((year, quarter - 1), out var prev) && Pick(prev, types, name) is { } before ? now - before : null;
            }
            return byQ.Keys.OrderByDescending(k => k.Year).ThenByDescending(k => k.Quarter).Select(k =>
            {
                double? op = Single(k.Year, k.Quarter, OperatingTypes, "營業活動之淨現金");
                double? inv = Single(k.Year, k.Quarter, InvestingTypes, "投資活動之淨現金");
                double? fin = Single(k.Year, k.Quarter, FinancingTypes, "籌資活動之淨現金");
                return new CashFlowRow(k.Year, k.Quarter, op, inv, fin, op != null && inv != null ? op + inv : null);
            }).Where(r => r.Operating != null || r.Investing != null || r.Financing != null).ToList();
        }

        // 季底月份 (3/6/9/12) → (年, 季)；其餘日期略過
        private static Dictionary<(int Year, int Quarter), List<StockFinancialItemEntity>> ByQuarter(IEnumerable<StockFinancialItemEntity> items)
        {
            var map = new Dictionary<(int, int), List<StockFinancialItemEntity>>();
            foreach (var i in items)
            {
                if (!DateTime.TryParseExact(i.Date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) || d.Month % 3 != 0) continue;
                var key = (d.Year, d.Month / 3);
                if (!map.TryGetValue(key, out var list)) map[key] = list = new();
                list.Add(i);
            }
            return map.ToDictionary(kv => (kv.Key.Item1, kv.Key.Item2), kv => kv.Value);
        }

        // 先比英文代號 (完全相同)，再比中文原名 (開頭相同，如「營業活動之淨現金流入（流出）」)
        private static double? Pick(List<StockFinancialItemEntity> q, string[] types, params string[] originNames)
        {
            foreach (var t in types)
                if (q.LastOrDefault(i => i.Type == t) is { } hit) return hit.Value;
            foreach (var n in originNames)
                if (q.LastOrDefault(i => i.OriginName.StartsWith(n, StringComparison.Ordinal)) is { } hit) return hit.Value;
            return null;
        }
    }
}
