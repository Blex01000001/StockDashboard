using System.Globalization;
using System.Text;

namespace StockDashboard.Services
{
    /// <summary>券商交易明細 CSV 的一列 (已解析)；Order 是檔內由上往下的序號 (同一天的先後順序)</summary>
    public record BrokerCsvRow(string Date, string Name, string Kind, long Shares, double Price, int Order);

    public record BrokerCsvParseResult(List<BrokerCsvRow> Rows, List<string> Warnings);

    /// <summary>
    /// 券商整理的交易明細 CSV：表頭「交易日期,商品名稱,交易別,成交股數,成交價格」，
    /// 日期 yyyy/M/d，交易別如「融資買進」「現股賣出」，商品名稱是簡稱 (不是代號)。
    /// 欄位依表頭名稱找 (順序可變)；支援 BOM、雙引號、千分位逗號。
    /// </summary>
    public static class BrokerCsvParser
    {
        private static readonly string[] DateFormats = { "yyyy/M/d", "yyyy-M-d", "yyyyMMdd" };

        /// <summary>UTF-8 (含 BOM) 優先；不是合法 UTF-8 時改用 Big5 (cp950)，券商匯出常見</summary>
        public static string Decode(byte[] bytes)
        {
            try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
            catch (ArgumentException)
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return Encoding.GetEncoding(950).GetString(bytes).TrimStart('\uFEFF');
            }
        }

        public static BrokerCsvParseResult Parse(string text)
        {
            var rows = new List<BrokerCsvRow>();
            var warnings = new List<string>();
            var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0).ToList();
            if (lines.Count == 0) return new(rows, warnings);

            var header = SplitLine(lines[0]).Select(h => h.Trim()).ToList();
            int iDate = header.IndexOf("交易日期"), iName = header.IndexOf("商品名稱"), iKind = header.IndexOf("交易別"),
                iShares = header.IndexOf("成交股數"), iPrice = header.IndexOf("成交價格");
            if (new[] { iDate, iName, iKind, iShares, iPrice }.Any(i => i < 0))
                throw new InvalidDataException("表頭不符：需要「交易日期、商品名稱、交易別、成交股數、成交價格」五欄。");

            int need = new[] { iDate, iName, iKind, iShares, iPrice }.Max();
            for (int n = 1; n < lines.Count; n++)
            {
                var f = SplitLine(lines[n]);
                if (f.Count > iDate && f[iDate].Trim() == "交易日期") continue;   // 檔內重複出現的表頭 (多頁合併的檔案)
                if (f.Count <= need) { warnings.Add($"第 {n + 1} 行欄位不足，已略過。"); continue; }
                string rawDate = f[iDate].Trim();
                if (!DateTime.TryParseExact(rawDate, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                { warnings.Add($"第 {n + 1} 行日期「{rawDate}」看不懂，已略過。"); continue; }
                if (!long.TryParse(f[iShares].Replace(",", "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long shares) || shares <= 0
                    || !double.TryParse(f[iPrice].Replace(",", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double price) || price < 0)
                { warnings.Add($"第 {n + 1} 行股數或價格看不懂，已略過。"); continue; }
                rows.Add(new BrokerCsvRow(date.ToString("yyyy-MM-dd"), f[iName].Trim(), f[iKind].Trim(), shares, price, rows.Count));
            }
            return new(rows, warnings);
        }

        /// <summary>交易別 → B／S；看不懂 (融券、現股當沖…) 回傳 null</summary>
        public static string? SideOf(string kind)
        {
            if (kind.EndsWith("買進", StringComparison.Ordinal) && (kind.StartsWith("現股") || kind.StartsWith("融資"))) return "B";
            if (kind.EndsWith("賣出", StringComparison.Ordinal) && (kind.StartsWith("現股") || kind.StartsWith("融資"))) return "S";
            return null;
        }

        /// <summary>交易別是融資 (融資買進／融資賣出)</summary>
        public static bool IsMargin(string kind) => kind.StartsWith("融資", StringComparison.Ordinal);

        // 簡單的 CSV 切欄：雙引號內可含逗號，"" 代表一個引號
        private static List<string> SplitLine(string line)
        {
            var result = new List<string>();
            var sb = new StringBuilder();
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (quoted)
                {
                    if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                    else if (c == '"') quoted = false;
                    else sb.Append(c);
                }
                else if (c == '"') quoted = true;
                else if (c == ',') { result.Add(sb.ToString()); sb.Clear(); }
                else sb.Append(c);
            }
            result.Add(sb.ToString());
            return result;
        }
    }
}
