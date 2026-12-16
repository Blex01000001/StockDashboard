using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;

namespace StockDashboard.Services
{
    /// <summary>PDF 裡的一個字詞與位置 (X 往右、Y 往上，單位 pt)</summary>
    public record TdccPdfWord(string Text, double X, double Y);

    /// <summary>
    /// 集保交易明細的一列。Delta：正 = 存入 (買進、配發)，負 = 提出 (賣出)；摘要看不懂時為 null。
    /// Order = 在 PDF 裡出現的順序 (集保表是新到舊，同一天的先後要反過來看)。
    /// </summary>
    public record TdccTxnRow(string Date, string StockId, string Memo, long Shares, long? Delta, long? Balance, int Order, string RawLine);

    public record TdccParseResult(List<TdccTxnRow> Rows, List<string> Warnings, List<string> MaskedLines);

    /// <summary>
    /// 讀集保 e 手掌握「交易明細」PDF (電腦產生的文字 PDF，不是掃描圖)。
    /// 做法：只取水平文字 (浮水印是斜的，直接丟掉) → 依高度併成一行 → 找「民國日期＋證券代號」開頭的行 →
    /// 代號後面找摘要 (買進／賣出／劃撥配發) → 摘要之後的數字依序是 提出或存入數額、餘額。
    /// 證券名稱換行時只有日期那一行有數字，其餘行沒有日期，會被略過。
    /// </summary>
    public static class TdccTransactionPdfParser
    {
        private static readonly string[] KnownMemos = { "劃撥配發", "買進", "賣出" };
        private const double LineTolerance = 4;

        // 114 12 08 006208 ... 或 114/12/08 ... 或 1141208 ...
        private static readonly Regex Head = new(
            @"^(?:(\d{3,4})[\s/.\-]+(\d{1,2})[\s/.\-]+(\d{1,2})|(\d{3})(\d{2})(\d{2}))\s+(\d{4,6}[A-Z]{0,2})\b(.*)$",
            RegexOptions.Compiled);
        private static readonly Regex Number = new(@"\d[\d,]*", RegexOptions.Compiled);

        /// <summary>讀 PDF 檔 (password 可空白)。密碼錯誤或不是 PDF 會丟出說明清楚的 <see cref="InvalidDataException"/>。</summary>
        public static TdccParseResult ParseFile(Stream pdf, string? password)
        {
            var pages = new List<IReadOnlyList<TdccPdfWord>>();
            try
            {
                var options = new ParsingOptions { Password = password ?? string.Empty, UseLenientParsing = true };
                using var doc = PdfDocument.Open(pdf, options);
                foreach (var page in doc.GetPages())
                {
                    // 浮水印通常是斜的：只留水平文字
                    var letters = page.Letters.Where(l => l.TextOrientation == TextOrientation.Horizontal).ToList();
                    var words = NearestNeighbourWordExtractor.Instance.GetWords(letters)
                        .Where(w => !string.IsNullOrWhiteSpace(w.Text))
                        .Select(w => new TdccPdfWord(w.Text, w.BoundingBox.Left, w.BoundingBox.Centroid.Y))
                        .ToList();
                    pages.Add(words);
                }
            }
            catch (InvalidDataException) { throw; }
            catch (Exception ex)
            {
                string m = ex.Message;
                bool pwd = ex.GetType().Name.Contains("Encrypt", StringComparison.OrdinalIgnoreCase) || m.Contains("password", StringComparison.OrdinalIgnoreCase);
                throw new InvalidDataException(pwd
                    ? "PDF 需要密碼，或密碼不正確 (集保的密碼通常是身分證字號)。"
                    : $"無法讀取這個 PDF：{m}", ex);
            }
            return ParseWords(pages);
        }

        /// <summary>把每頁的字詞解析成交易列 (與 PDF 函式庫無關，方便測試)</summary>
        public static TdccParseResult ParseWords(IEnumerable<IReadOnlyList<TdccPdfWord>> pages)
        {
            var rows = new List<TdccTxnRow>();
            var warnings = new List<string>();
            var masked = new List<string>();
            int order = 0;
            int pageNo = 0;
            foreach (var page in pages)
            {
                pageNo++;
                foreach (var line in ToLines(page))
                {
                    if (masked.Count < 40) masked.Add($"p{pageNo}: " + Mask(line));
                    var row = ParseLine(line, order, warnings);
                    if (row != null) { rows.Add(row); order++; }
                }
            }
            return new TdccParseResult(rows, warnings, masked);
        }

        /// <summary>字詞依高度分行 (同一行的 Y 差在容許範圍內)，行內依 X 排序後以空白相連；全形字轉半形</summary>
        internal static List<string> ToLines(IReadOnlyList<TdccPdfWord> words)
        {
            var result = new List<string>();
            var sorted = words.OrderByDescending(w => w.Y).ToList();
            var current = new List<TdccPdfWord>();
            double lineY = 0;
            void Flush()
            {
                if (current.Count == 0) return;
                string text = string.Join(" ", current.OrderBy(w => w.X).Select(w => w.Text));
                // 全形數字、逗號轉半形；千分位逗號前後若被切成兩個字詞 (「7, 743」) 要接回「7,743」，否則會讀成兩個數字
                text = Regex.Replace(text.Normalize(NormalizationForm.FormKC), @"\s+", " ").Trim();
                result.Add(Regex.Replace(text, @"(?<=\d)\s*,\s*(?=\d)", ","));
                current.Clear();
            }
            foreach (var w in sorted)
            {
                if (current.Count > 0 && lineY - w.Y > LineTolerance) Flush();
                if (current.Count == 0) lineY = w.Y;
                current.Add(w);
            }
            Flush();
            return result;
        }

        internal static TdccTxnRow? ParseLine(string line, int order, List<string> warnings)
        {
            var m = Head.Match(line);
            if (!m.Success) return null;
            string yy = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[4].Value;
            string mm = m.Groups[1].Success ? m.Groups[2].Value : m.Groups[5].Value;
            string dd = m.Groups[1].Success ? m.Groups[3].Value : m.Groups[6].Value;
            int year = int.Parse(yy);
            if (year < 1911) year += 1911;
            if (!DateTime.TryParseExact($"{year:0000}-{int.Parse(mm):00}-{int.Parse(dd):00}", "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                warnings.Add($"日期無法辨識，略過：{Mask(line)}");
                return null;
            }
            string stockId = m.Groups[7].Value;
            string rest = m.Groups[8].Value;

            string? memo = KnownMemos.Select(k => (k, i: rest.IndexOf(k, StringComparison.Ordinal))).Where(x => x.i >= 0)
                .OrderBy(x => x.i).Select(x => x.k).FirstOrDefault();
            string afterMemo;
            if (memo != null) afterMemo = rest[(rest.IndexOf(memo, StringComparison.Ordinal) + memo.Length)..];
            else
            {
                // 沒看過的摘要：最後一段非數字文字當摘要；數字照樣讀出來，只是不匯入
                var tail = Regex.Match(rest, @"([^\d\s,]+)\s*[\d,\s]*$");
                memo = tail.Success ? tail.Groups[1].Value : "?";
                int idx = rest.LastIndexOf(memo, StringComparison.Ordinal);
                afterMemo = idx >= 0 ? rest[(idx + memo.Length)..] : rest;
            }

            var nums = Number.Matches(afterMemo).Select(x => long.Parse(x.Value.Replace(",", ""))).Take(2).ToList();
            if (nums.Count == 0)
            {
                warnings.Add($"{date:yyyy-MM-dd} {stockId}：找不到股數，略過 ({Mask(line)})");
                return null;
            }
            long? delta = memo switch { "買進" or "劃撥配發" => nums[0], "賣出" => -nums[0], _ => null };
            return new TdccTxnRow(date.ToString("yyyy-MM-dd"), stockId, memo, nums[0], delta, nums.Count > 1 ? nums[1] : null, order, line);
        }

        /// <summary>遮蔽版文字：數字全換成 9，只留版面結構 (回報格式問題時用，不洩漏帳號、金額)</summary>
        public static string Mask(string line) => Regex.Replace(line, @"\d", "9");
    }
}
