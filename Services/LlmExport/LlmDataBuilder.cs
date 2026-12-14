using System.Globalization;
using System.Text;
using StockDashboard.Models.Entities;
using StockDashboard.Services.Patterns;

namespace StockDashboard.Services.LlmExport
{
    /// <summary>組裝「給 LLM 分析」文字所需的原始資料 (全部由資料庫讀出，Builder 本身不碰資料庫)</summary>
    public class LlmExportInput
    {
        public string StockId { get; set; } = string.Empty;
        public string? StockName { get; set; }
        public int Days { get; set; } = 60;
        public string? EndDate { get; set; }   // yyyy-MM-dd；null 或空 = 最新一天
        public List<StockDailyPriceEntity> Prices { get; set; } = new();
        public List<InstitutionalDailyEntity> Institutional { get; set; } = new();
        public List<StockMarginDailyEntity> Margin { get; set; } = new();
        public List<StockHoldingLevelEntity> HoldingLevels { get; set; } = new();
        public List<MarketIndexEntity> Twii { get; set; } = new();
        public List<MarketIndexEntity> Sox { get; set; } = new();
        public List<StockDividendEntity> Dividends { get; set; } = new();
        public List<StockMonthRevenueEntity> Revenue { get; set; } = new();
        public List<StockIncomeEntity> Income { get; set; } = new();
        public List<StockEpsEntity> Eps { get; set; } = new();
    }

    /// <summary>
    /// 把個股資料壓成「省 token」的 CSV 樣式文字：表頭只出現一次、欄名用短代號、日期寫 MMdd (年份寫在標題)、
    /// 量用張、金額用億、空值留空。衍生指標 (乖離、量比、相對大盤…) 由這裡算好，LLM 只負責解讀。
    /// </summary>
    public static class LlmDataBuilder
    {
        public static readonly int[] DaysOptions = { 20, 40, 60, 120 };
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>產生資料文字；沒有任何價量資料時回傳 null</summary>
        public static string? Build(LlmExportInput input)
        {
            var prices = input.Prices.Where(p => p.ClosePrice > 0 && p.OpenPrice != null && p.HighPrice != null && p.LowPrice != null)
                .OrderBy(p => p.TradeDate, StringComparer.Ordinal).ToList();
            if (!string.IsNullOrEmpty(input.EndDate)) prices = prices.Where(p => string.CompareOrdinal(p.TradeDate, input.EndDate) <= 0).ToList();
            if (prices.Count == 0) return null;

            int n = prices.Count;
            var closes = prices.Select(p => p.ClosePrice!.Value).ToList();
            var vols = prices.Select(p => (p.Volume ?? 0) / 1000.0).ToList();   // 股 → 張
            var ma5 = TechnicalIndicators.MovingAverage(closes, 5);
            var ma20 = TechnicalIndicators.MovingAverage(closes, 20);
            var ma60 = TechnicalIndicators.MovingAverage(closes, 60);
            var ma120 = TechnicalIndicators.MovingAverage(closes, 120);
            var rsi = TechnicalIndicators.Rsi(closes, 14, 1);
            var (kArr, dArr) = TechnicalIndicators.Kd(prices.Select(p => p.HighPrice!.Value).ToList(), prices.Select(p => p.LowPrice!.Value).ToList(), closes);

            var twii = input.Twii.OrderBy(x => x.TradeDate, StringComparer.Ordinal).ToList();
            var twiiChg = ChangePct(twii);
            var sox = input.Sox.OrderBy(x => x.TradeDate, StringComparer.Ordinal).ToList();
            var soxChg = ChangePct(sox);
            var inst = input.Institutional.ToDictionary(x => x.TradeDate, x => x, StringComparer.Ordinal);
            var margin = input.Margin.ToDictionary(x => x.TradeDate, x => x, StringComparer.Ordinal);

            // 逐日衍生
            var chg = new double?[n]; var vr = new double?[n]; var rs = new double?[n]; var amp = new double?[n]; var gap = new double?[n];
            for (int i = 0; i < n; i++)
            {
                if (i > 0) { chg[i] = (closes[i] / closes[i - 1] - 1) * 100; gap[i] = (prices[i].OpenPrice!.Value / closes[i - 1] - 1) * 100; amp[i] = (prices[i].HighPrice!.Value - prices[i].LowPrice!.Value) / closes[i - 1] * 100; }
                if (i >= 20) vr[i] = vols[i] / (vols.Skip(i - 20).Take(20).Average() + 1e-9);   // 當日量 ÷ 前 20 日均量
                if (chg[i] != null && twiiChg.TryGetValue(prices[i].TradeDate, out var tc)) rs[i] = chg[i] - tc;
            }

            int start = Math.Max(0, n - Math.Max(1, input.Days));
            var sb = new StringBuilder();
            string first = prices[start].TradeDate, last = prices[n - 1].TradeDate;
            sb.Append('#').Append(input.StockId);
            if (!string.IsNullOrWhiteSpace(input.StockName)) sb.Append(' ').Append(input.StockName);
            sb.Append(' ').Append(first.Replace('-', '/')).Append('~').Append(last.Substring(5).Replace('-', '/')).Append(" 共").Append(n - start).AppendLine("個交易日 日期=MMdd 空白=無資料");
            sb.AppendLine("代號:o開h高l低c收 chg漲跌% vol量(張) ma均線 bias20/60=收盤對均線乖離% vr=量比(當日量÷前20日均量) rs=相對加權強弱(個股漲跌%-加權漲跌%) amp振幅% gap跳空% rsi=RSI14 k/d=KD fi外資 it投信 dl自營=買賣超(張) mg融資餘額(張) sh融券餘額(張) sr券資比% fh外資持股% ix加權收盤 ixc加權漲跌% sox費半漲跌%(美股同日曆日)");
            bool with120 = input.Days >= 120;
            sb.Append("d,o,h,l,c,chg,vol,ma5,ma20,ma60,").Append(with120 ? "ma120," : "").AppendLine("bias20,bias60,vr,rs,amp,gap,rsi,k,d,fi,it,dl,mg,sh,sr,fh,ix,ixc,sox");

            var twiiClose = twii.ToDictionary(x => x.TradeDate, x => x.Close, StringComparer.Ordinal);
            for (int i = start; i < n; i++)
            {
                var p = prices[i]; string d = p.TradeDate;
                inst.TryGetValue(d, out var ins); margin.TryGetValue(d, out var mg);
                double? sr = mg?.ShortBalance != null && mg.MarginBalance > 0 ? (double)mg.ShortBalance.Value / mg.MarginBalance.Value * 100 : null;
                var cols = new List<string>
                {
                    d.Substring(5).Replace("-", ""), F(p.OpenPrice, 2), F(p.HighPrice, 2), F(p.LowPrice, 2), F(p.ClosePrice, 2), F(chg[i], 2), F(vols[i], 0),
                    F(ma5[i], 1), F(ma20[i], 1), F(ma60[i], 1)
                };
                if (with120) cols.Add(F(ma120[i], 1));
                cols.Add(F(Bias(closes[i], ma20[i]), 1)); cols.Add(F(Bias(closes[i], ma60[i]), 1));
                cols.Add(F(vr[i], 1)); cols.Add(F(rs[i], 2)); cols.Add(F(amp[i], 1)); cols.Add(F(gap[i], 2));
                cols.Add(F(rsi[i], 0)); cols.Add(F(kArr[i], 0)); cols.Add(F(dArr[i], 0));
                cols.Add(Lots(ins?.ForeignTotalNet)); cols.Add(Lots(ins?.TrustNet)); cols.Add(Lots(ins?.DealerNet));
                cols.Add(Raw(mg?.MarginBalance)); cols.Add(Raw(mg?.ShortBalance)); cols.Add(F(sr, 1)); cols.Add(F(ins?.ForeignHoldingPct, 1));
                cols.Add(twiiClose.TryGetValue(d, out var ixc) ? F(ixc, 0) : ""); cols.Add(twiiChg.TryGetValue(d, out var tcg) ? F(tcg, 2) : "");
                cols.Add(soxChg.TryGetValue(d, out var scg) ? F(scg, 2) : "");
                sb.AppendLine(string.Join(",", cols));
            }

            AppendSummary(sb, input, prices, closes, vols, chg, margin, inst, start);
            AppendHolding(sb, input, last);
            AppendDividends(sb, input, last);
            AppendRevenue(sb, input, last);
            AppendQuarterly(sb, input, last);
            return sb.ToString().TrimEnd();
        }

        // ── 區間摘要：法人連買賣、累計、融資變化、區間高低、波動度 ──
        private static void AppendSummary(StringBuilder sb, LlmExportInput input, List<StockDailyPriceEntity> prices, List<double> closes, List<double> vols,
            double?[] chg, Dictionary<string, StockMarginDailyEntity> margin, Dictionary<string, InstitutionalDailyEntity> inst, int start)
        {
            int n = prices.Count;
            var dates = prices.Select(p => p.TradeDate).ToList();
            var parts = new List<string>();
            foreach (var (name, sel) in new (string, Func<InstitutionalDailyEntity, long?>)[] { ("外資", x => x.ForeignTotalNet), ("投信", x => x.TrustNet), ("自營", x => x.DealerNet) })
            {
                var series = dates.Select(d => inst.TryGetValue(d, out var r) ? sel(r) : null).ToList();
                if (series.All(v => v == null)) continue;
                int streak = 0; int sign = 0;
                for (int i = n - 1; i >= 0 && series[i] != null && series[i] != 0; i--)
                {
                    int s = Math.Sign(series[i]!.Value);
                    if (sign == 0) sign = s; else if (s != sign) break;
                    streak++;
                }
                string run = streak == 0 ? "" : $"連{(sign > 0 ? "買" : "賣")}{streak}日";
                parts.Add($"{name}{run} 5日{Lots(series.Skip(Math.Max(0, n - 5)).Sum(v => v ?? 0))} 20日{Lots(series.Skip(Math.Max(0, n - 20)).Sum(v => v ?? 0))}");
            }
            if (parts.Count > 0) sb.AppendLine().Append("法人(張):").AppendLine(string.Join("; ", parts));

            var mg = dates.Select(d => margin.TryGetValue(d, out var r) ? r.MarginBalance : null).ToList();
            if (n > 5 && mg[n - 1] != null && mg[n - 6] != null)
                sb.Append("融資5日增減(張):").AppendLine(Raw(mg[n - 1]!.Value - mg[n - 6]!.Value));

            int hi = start, lo = start;
            for (int i = start; i < n; i++) { if (prices[i].HighPrice > prices[hi].HighPrice) hi = i; if (prices[i].LowPrice < prices[lo].LowPrice) lo = i; }
            double c = closes[n - 1];
            sb.Append("區間高").Append(F(prices[hi].HighPrice, 2)).Append('(').Append(Md(prices[hi].TradeDate)).Append(",現價距").Append(F((c / prices[hi].HighPrice!.Value - 1) * 100, 1)).Append("%) ")
              .Append("區間低").Append(F(prices[lo].LowPrice, 2)).Append('(').Append(Md(prices[lo].TradeDate)).Append(",現價距+").Append(F((c / prices[lo].LowPrice!.Value - 1) * 100, 1)).Append("%)");
            var rets = chg.Skip(Math.Max(1, n - 20)).Where(v => v != null).Select(v => v!.Value).ToList();
            if (rets.Count >= 10)
            {
                double m = rets.Average();
                sb.Append(" 20日波動(日報酬標準差%)").Append(F(Math.Sqrt(rets.Sum(v => (v - m) * (v - m)) / (rets.Count - 1)), 2));
            }
            sb.AppendLine();
        }

        // ── 股權分散：大戶比例每週變化 ──
        private static void AppendHolding(StringBuilder sb, LlmExportInput input, string endDate)
        {
            var weeks = input.HoldingLevels.Where(h => string.CompareOrdinal(h.Date, endDate) <= 0).GroupBy(h => h.Date).OrderBy(g => g.Key, StringComparer.Ordinal).TakeLast(6).ToList();
            if (weeks.Count == 0) return;
            sb.AppendLine().AppendLine("股權分散(週):d,>=400張%,>=1000張%,<50張人數");
            foreach (var w in weeks)
            {
                var lv = w.Select(h => (Lower: LevelLower(h.Level), h)).Where(x => x.Lower != null).ToList();
                double big400 = lv.Where(x => x.Lower >= 400_001).Sum(x => x.h.Percent ?? 0);
                double big1000 = lv.Where(x => x.Lower >= 1_000_001).Sum(x => x.h.Percent ?? 0);
                long small = lv.Where(x => x.Lower < 50_001).Sum(x => x.h.People ?? 0);
                sb.Append(Md(w.Key)).Append(',').Append(F(big400, 1)).Append(',').Append(F(big1000, 1)).Append(',').AppendLine(small.ToString(Inv));
            }
        }

        /// <summary>持股分級原文的下限股數：「1-999」→1、「400,001-600,000」→400001、「more than 1,000,001」→1000001；合計列等非分級回傳 null</summary>
        public static long? LevelLower(string level)
        {
            var digits = new StringBuilder();
            foreach (char ch in level)
            {
                if (char.IsDigit(ch)) digits.Append(ch);
                else if (ch == ',') continue;
                else if (digits.Length > 0) break;
            }
            return digits.Length > 0 && long.TryParse(digits.ToString(), out var v) ? v : null;
        }

        private static void AppendDividends(StringBuilder sb, LlmExportInput input, string endDate)
        {
            var rows = input.Dividends.Where(r => (r.CashExDate.Length > 0 ? r.CashExDate : r.StockExDate) is { Length: > 0 } d && string.CompareOrdinal(d, endDate) <= 0)
                .OrderBy(r => r.CashExDate.Length > 0 ? r.CashExDate : r.StockExDate, StringComparer.Ordinal).TakeLast(4).ToList();
            if (rows.Count == 0) return;
            sb.AppendLine().AppendLine("除權息:期間,除息日,現金股利,股票股利");
            foreach (var r in rows) sb.Append(r.Period).Append(',').Append(r.CashExDate).Append(',').Append(F(r.CashDividend, 2)).Append(',').AppendLine(F(r.StockDividend, 2));
        }

        // ── 月營收：近 6 個月，營收(億)、月增%、年增%；公布日 (隔月 10 日前) 之後才算已知 ──
        private static void AppendRevenue(StringBuilder sb, LlmExportInput input, string endDate)
        {
            var all = input.Revenue.OrderBy(r => r.RevenueYear * 100 + r.RevenueMonth).ToList();
            var known = all.Where(r => string.CompareOrdinal(new DateTime(r.RevenueYear, r.RevenueMonth, 1).AddMonths(1).AddDays(9).ToString("yyyy-MM-dd"), endDate) <= 0).TakeLast(6).ToList();
            if (known.Count == 0) return;
            sb.AppendLine().AppendLine("月營收:年月,營收(億),月增%,年增%");
            foreach (var r in known)
            {
                var prev = all.FirstOrDefault(x => x.RevenueYear * 12 + x.RevenueMonth == r.RevenueYear * 12 + r.RevenueMonth - 1);
                var yoy = all.FirstOrDefault(x => x.RevenueYear == r.RevenueYear - 1 && x.RevenueMonth == r.RevenueMonth);
                sb.Append(r.RevenueYear % 100).Append(r.RevenueMonth.ToString("00")).Append(',').Append(F(r.Revenue / 1e8, 2)).Append(',')
                  .Append(prev is { Revenue: > 0 } ? F((r.Revenue / (double)prev.Revenue - 1) * 100, 1) : "").Append(',')
                  .AppendLine(yoy is { Revenue: > 0 } ? F((r.Revenue / (double)yoy.Revenue - 1) * 100, 1) : "");
            }
        }

        // ── 單季：EPS 與三率，近 4 季；季底 + 60 天後才算已公布 ──
        private static void AppendQuarterly(StringBuilder sb, LlmExportInput input, string endDate)
        {
            bool Known(int y, int q) => string.CompareOrdinal(new DateTime(y, q * 3, 1).AddMonths(1).AddDays(-1).AddDays(60).ToString("yyyy-MM-dd"), endDate) <= 0;
            var keys = input.Eps.Select(e => (e.Year, e.Quarter)).Union(input.Income.Select(i => (i.Year, i.Quarter))).Where(k => Known(k.Year, k.Quarter)).OrderBy(k => k.Year * 10 + k.Quarter).TakeLast(4).ToList();
            if (keys.Count == 0) return;
            sb.AppendLine().AppendLine("單季:季,EPS,毛利率%,營益率%,淨利率%");
            foreach (var (y, q) in keys)
            {
                var e = input.Eps.FirstOrDefault(x => x.Year == y && x.Quarter == q);
                var i = input.Income.FirstOrDefault(x => x.Year == y && x.Quarter == q);
                double? Rate(double? v) => v != null && i?.Revenue > 0 ? v / i.Revenue * 100 : null;
                sb.Append(y % 100).Append('Q').Append(q).Append(',').Append(e == null ? "" : F(e.Eps, 2)).Append(',')
                  .Append(F(Rate(i?.GrossProfit), 1)).Append(',').Append(F(Rate(i?.OperatingIncome), 1)).Append(',').AppendLine(F(Rate(i?.NetIncome), 1));
            }
        }

        // ── 工具 ──
        private static Dictionary<string, double> ChangePct(List<MarketIndexEntity> rows)
        {
            var map = new Dictionary<string, double>(StringComparer.Ordinal);
            for (int i = 1; i < rows.Count; i++) if (rows[i - 1].Close > 0) map[rows[i].TradeDate] = (rows[i].Close / rows[i - 1].Close - 1) * 100;
            return map;
        }
        private static double? Bias(double close, double? ma) => ma is > 0 ? (close / ma.Value - 1) * 100 : null;
        private static string Md(string date) => date.Length >= 10 ? date.Substring(5).Replace("-", "") : date;
        private static string Lots(long? shares) => shares == null ? "" : Math.Round(shares.Value / 1000.0).ToString("0", Inv);   // 股 → 張
        private static string Raw(long? lots) => lots?.ToString("0", Inv) ?? "";   // 融資券本來就是張
        private static string F(double? v, int decimals) => v == null || double.IsNaN(v.Value) ? "" : v.Value.ToString("0." + new string('#', decimals), Inv);
    }
}
