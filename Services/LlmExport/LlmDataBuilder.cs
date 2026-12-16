using System.Globalization;
using System.Text;
using StockDashboard.Models.Entities;
using StockDashboard.Repositories.Interfaces;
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
        public string? StartDate { get; set; } // yyyy-MM-dd；有值 = 自訂區間模式 (忽略 Days)，均線等暖機資料仍取起日之前的價量
        public List<StockDailyPriceEntity> Prices { get; set; } = new();
        public List<InstitutionalDailyEntity> Institutional { get; set; } = new();
        public List<StockMarginDailyEntity> Margin { get; set; } = new();
        public List<StockHoldingLevelEntity> HoldingLevels { get; set; } = new();
        public List<MarketIndexEntity> Twii { get; set; } = new();
        public List<MarketIndexEntity> Sox { get; set; } = new();
        public List<MarketIndexEntity> Otc { get; set; } = new();       // 櫃買指數
        public List<MarketIndexEntity> UsdTwd { get; set; } = new();    // 美元兌新台幣 (Close = 1 美元兌幾元)
        public List<MarketForeignNet> MarketForeign { get; set; } = new();   // 全市場外資買賣超 (億元)
        public string? IndustryName { get; set; }                              // 這檔股票的產業別名稱 (StockList 沒有這檔時為 null)
        public List<StockDailyPriceEntity> IndustryPrices { get; set; } = new();   // 同產業全部股票的日線 (算等權漲跌用)
        public List<StockDividendEntity> Dividends { get; set; } = new();
        public List<StockMonthRevenueEntity> Revenue { get; set; } = new();
        public List<StockIncomeEntity> Income { get; set; } = new();
        public List<StockEpsEntity> Eps { get; set; } = new();
        public List<StockAnnouncementEntity> Announcements { get; set; } = new();   // 重大訊息 (已濾掉除權息公告)
    }

    /// <summary>
    /// 把個股資料壓成「省 token」的 CSV 樣式文字：表頭只出現一次、欄名用短代號、日期寫 MMdd (年份寫在標題)、
    /// 量用張、金額用億、空值留空。衍生指標 (乖離、量比、相對大盤…) 由這裡算好，LLM 只負責解讀。
    /// </summary>
    public static class LlmDataBuilder
    {
        public static readonly int[] DaysOptions = { 20, 40, 60, 120 };
        /// <summary>自訂區間最多輸出幾個交易日 (約一年)；超過時保留最近的，避免 token 過多</summary>
        public const int MaxCustomRows = 250;

        /// <summary>輸出區間的第一列索引：自訂起日優先 (超過上限時截成最近 MaxCustomRows 列)，否則取最後 Days 列</summary>
        private static int StartIndex(LlmExportInput input, List<StockDailyPriceEntity> prices)
        {
            int n = prices.Count;
            if (string.IsNullOrEmpty(input.StartDate)) return Math.Max(0, n - Math.Max(1, input.Days));
            int idx = prices.FindIndex(p => string.CompareOrdinal(p.TradeDate, input.StartDate) >= 0);
            if (idx < 0) idx = n - 1;   // 起日晚於最後一筆資料：至少輸出最後一天
            return Math.Max(idx, n - MaxCustomRows);
        }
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
            var otcChg = ChangePct(input.Otc.OrderBy(x => x.TradeDate, StringComparer.Ordinal).ToList());
            var fx = input.UsdTwd.GroupBy(x => x.TradeDate, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last().Close, StringComparer.Ordinal);
            var ffn = input.MarketForeign.ToDictionary(x => x.TradeDate, x => x.Amount, StringComparer.Ordinal);
            var indChg = IndustryChange(input.IndustryPrices, prices.Select(p => p.TradeDate).ToList(), out int indStocks);
            // 這幾組大環境資料只有真的有值才輸出欄位 (沒同步的資料不佔 token)
            int startIdx = StartIndex(input, prices);
            var windowDates = prices.Skip(startIdx).Select(p => p.TradeDate).ToList();
            bool hasOtc = windowDates.Any(otcChg.ContainsKey), hasFx = windowDates.Any(fx.ContainsKey);
            bool hasInd = windowDates.Any(indChg.ContainsKey), hasFfn = windowDates.Any(ffn.ContainsKey);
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

            int start = startIdx;
            var sb = new StringBuilder();
            string first = prices[start].TradeDate, last = prices[n - 1].TradeDate;
            sb.Append('#').Append(input.StockId);
            if (!string.IsNullOrWhiteSpace(input.StockName)) sb.Append(' ').Append(input.StockName);
            if (!string.IsNullOrWhiteSpace(input.IndustryName)) sb.Append(" 產業:").Append(input.IndustryName);
            sb.Append(' ').Append(first.Replace('-', '/')).Append('~').Append(last.Substring(5).Replace('-', '/')).Append(" 共").Append(n - start).AppendLine("個交易日 日期=MMdd 空白=無資料");
            sb.AppendLine("代號:o開h高l低c收 chg漲跌% vol量(張) ma均線 bias20/60=收盤對均線乖離% vr=量比(當日量÷前20日均量) rs=相對加權強弱(個股漲跌%-加權漲跌%) amp振幅% gap跳空% rsi=RSI14 k/d=KD fi外資 it投信 dl自營=買賣超(張) mg融資餘額(張) sh融券餘額(張) sr券資比% fh外資持股% ix加權收盤 ixc加權漲跌% sox費半漲跌%(美股同日曆日)"
                + (hasOtc ? " otc櫃買漲跌%" : "")
                + (hasInd ? $" ind同產業等權平均漲跌%({indStocks}檔,StockList同產業、已排除單日漲跌逾10.5%的除權息或異常)" : "")
                + (hasFfn ? " ffn全市場上市外資買賣超(億元,約=Σ股數×收盤價)" : "")
                + (hasFx ? " fx美元兌台幣" : ""));
            bool with120 = n - start >= 120;   // 區間夠長 (120 日選項或自訂區間) 才輸出 MA120
            sb.Append("d,o,h,l,c,chg,vol,ma5,ma20,ma60,").Append(with120 ? "ma120," : "").AppendLine("bias20,bias60,vr,rs,amp,gap,rsi,k,d,fi,it,dl,mg,sh,sr,fh,ix,ixc,sox" + (hasOtc ? ",otc" : "") + (hasInd ? ",ind" : "") + (hasFfn ? ",ffn" : "") + (hasFx ? ",fx" : ""));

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
                if (hasOtc) cols.Add(otcChg.TryGetValue(d, out var oc) ? F(oc, 2) : "");
                if (hasInd) cols.Add(indChg.TryGetValue(d, out var ic) ? F(ic, 2) : "");
                if (hasFfn) cols.Add(ffn.TryGetValue(d, out var fv) ? F(fv, 0) : "");
                if (hasFx) cols.Add(fx.TryGetValue(d, out var xv) ? F(xv, 3) : "");
                sb.AppendLine(string.Join(",", cols));
            }

            AppendSummary(sb, input, prices, closes, vols, chg, margin, inst, start);
            AppendMarketForeign(sb, ffn, prices.Select(p => p.TradeDate).ToList());
            AppendHolding(sb, input, first, last);
            AppendDividends(sb, input, last);
            AppendAnnouncements(sb, input, first, last);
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

        // ── 全市場外資：近 5／20 個交易日累計 (億元)；缺資料的日子不計，但缺太多時不輸出 ──
        private static void AppendMarketForeign(StringBuilder sb, Dictionary<string, double> ffn, List<string> dates)
        {
            if (ffn.Count == 0) return;
            double Sum(int k) => dates.Skip(Math.Max(0, dates.Count - k)).Sum(d => ffn.TryGetValue(d, out var v) ? v : 0);
            int have5 = dates.Skip(Math.Max(0, dates.Count - 5)).Count(ffn.ContainsKey);
            int have20 = dates.Skip(Math.Max(0, dates.Count - 20)).Count(ffn.ContainsKey);
            if (have5 < 5) return;
            sb.Append("全市場外資(億元):5日").Append(F(Sum(5), 0));
            if (have20 >= 15) sb.Append(" 20日").Append(F(Sum(20), 0));
            sb.AppendLine();
        }

        /// <summary>
        /// 同產業等權平均漲跌%：以個股的交易日曆 (dates) 為準，每個相鄰交易日，同產業每檔股票 (兩天都有收盤價者)
        /// 的漲跌幅取平均。單日漲跌逾 ±10.5% 的 (除權息未還原、資料缺漏造成) 不計入。
        /// stockCount 回傳這段期間有資料的股票檔數 (最大值)。
        /// </summary>
        public static Dictionary<string, double> IndustryChange(List<StockDailyPriceEntity> rows, List<string> dates, out int stockCount)
        {
            var result = new Dictionary<string, double>(StringComparer.Ordinal);
            stockCount = 0;
            if (rows.Count == 0 || dates.Count < 2) return result;
            var closes = rows.Where(r => r.ClosePrice > 0).GroupBy(r => r.StockId)
                .ToDictionary(g => g.Key, g => g.GroupBy(r => r.TradeDate, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.Last().ClosePrice!.Value, StringComparer.Ordinal));
            stockCount = closes.Count;
            for (int i = 1; i < dates.Count; i++)
            {
                var changes = new List<double>();
                foreach (var series in closes.Values)
                {
                    if (!series.TryGetValue(dates[i - 1], out var prev) || !series.TryGetValue(dates[i], out var cur)) continue;
                    double c = (cur / prev - 1) * 100;
                    if (Math.Abs(c) <= 10.5) changes.Add(c);
                }
                if (changes.Count >= 3) result[dates[i]] = changes.Average();   // 太少檔 (多半是資料沒補齊) 不算
            }
            return result;
        }

        // ── 股權分散：四個族群 (<50、50-400、400-1K、>=1K 張) 的持股占比與人數，週數跟著輸出區間 (近 N 日或自訂日期)，至少 2 週 ──
        private static void AppendHolding(StringBuilder sb, LlmExportInput input, string startDate, string endDate)
        {
            var upTo = input.HoldingLevels.Where(h => string.CompareOrdinal(h.Date, endDate) <= 0).GroupBy(h => h.Date).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
            var weeks = upTo.Where(g => string.CompareOrdinal(g.Key, startDate) >= 0).ToList();
            if (weeks.Count < 2) weeks = upTo.TakeLast(2).ToList();
            if (weeks.Count == 0) return;
            sb.AppendLine().AppendLine("股權分散(週):d,<50張%,<50張人,50-400張%,50-400張人,400-1K張%,400-1K張人,>=1K張%,>=1K張人");
            // 各族群的下限股數 (含) 與上限股數 (不含)；1 張 = 1,000 股，分級的下限為 50,001、400,001、1,000,001
            var bounds = new (long Min, long Max)[] { (0, 50_001), (50_001, 400_001), (400_001, 1_000_001), (1_000_001, long.MaxValue) };
            foreach (var w in weeks)
            {
                var lv = w.Select(h => (Lower: LevelLower(h.Level), h)).Where(x => x.Lower != null).ToList();
                sb.Append(Md(w.Key));
                foreach (var (min, max) in bounds)
                {
                    var g = lv.Where(x => x.Lower >= min && x.Lower < max).ToList();
                    sb.Append(',').Append(F(g.Sum(x => x.h.Percent ?? 0), 1)).Append(',').Append(g.Sum(x => x.h.People ?? 0).ToString(Inv));
                }
                sb.AppendLine();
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

        /// <summary>重大訊息最多列幾則 (只列主旨，不放全文，省 token)</summary>
        public const int MaxAnnouncements = 10;
        private const int MaxSubjectLength = 60;

        // ── 重大訊息：輸出區間內 (起日到截止日) 最近 MaxAnnouncements 則，日期寫 MMdd、只列主旨；除權息公告在寫入資料庫前已濾掉 ──
        private static void AppendAnnouncements(StringBuilder sb, LlmExportInput input, string firstDate, string endDate)
        {
            var rows = input.Announcements
                .Where(a => a.Subject.Length > 0 && string.CompareOrdinal(a.Date, firstDate) >= 0 && string.CompareOrdinal(a.Date, endDate) <= 0)
                .OrderBy(a => a.Date, StringComparer.Ordinal).ThenBy(a => a.Time, StringComparer.Ordinal).TakeLast(MaxAnnouncements).ToList();
            if (rows.Count == 0) return;
            sb.AppendLine().AppendLine("重大訊息(區間內最近" + rows.Count + "則,已排除除權息公告):日期,主旨");
            foreach (var a in rows)
            {
                string subj = a.Subject.Replace("\r", " ").Replace("\n", " ").Replace(',', '，').Trim();
                if (subj.Length > MaxSubjectLength) subj = subj.Substring(0, MaxSubjectLength) + "…";
                sb.Append(Md(a.Date)).Append(',').AppendLine(subj);
            }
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
