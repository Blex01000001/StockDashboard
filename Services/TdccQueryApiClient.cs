using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using StockDashboard.Models.Entities;

namespace StockDashboard.Services
{
    public interface ITdccQueryApiClient
    {
        // 集保「股權分散表查詢」頁可選的資料日期 (約近一年，每週一個，新到舊)，格式 yyyy-MM-dd
        Task<List<string>> GetAvailableDatesAsync(string stockId, CancellationToken cancellationToken = default);

        // 單一股票某一週的股權分散表 (分級 1~15 與合計)
        Task<List<StockHoldingLevelEntity>> GetWeekAsync(string stockId, string date, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// 集保結算所「集保戶股權分散表查詢」網頁 (<c>smWeb/qryStock</c>)：免費，可選約近一年的每一週，但一次只能查一檔一週，回傳 HTML 表格。
    /// 先 GET 頁面取得可選日期與隱藏欄位 (含防重送 token、cookie)，再 POST 查詢；表格列用第一欄序號 1~15、17 對應
    /// <see cref="TdccHoldingApiClient.LevelNames"/>，16 (差異數調整) 略過。
    /// 沙盒連不到集保，表單欄位名稱與 HTML 格式只依公開資料與測試資料寫成，未實測。
    /// </summary>
    public class TdccQueryApiClient : ITdccQueryApiClient
    {
        public const string DefaultUrl = "https://www.tdcc.com.tw/portal/zh/smWeb/qryStock";

        private readonly HttpClient _http;
        private readonly string _url;

        public TdccQueryApiClient(HttpClient http, IConfiguration? configuration = null)
        {
            _http = http;
            _url = configuration?["Tdcc:QueryUrl"] ?? DefaultUrl;
        }

        public async Task<List<string>> GetAvailableDatesAsync(string stockId, CancellationToken cancellationToken = default)
        {
            var (html, _) = await GetPageAsync(cancellationToken);
            var dates = ParseAvailableDates(html);
            if (dates.Count == 0) throw new InvalidOperationException("集保查詢頁找不到可選的資料日期 (頁面格式可能改版)");
            return dates;
        }

        public async Task<List<StockHoldingLevelEntity>> GetWeekAsync(string stockId, string date, CancellationToken cancellationToken = default)
        {
            var (_, hidden) = await GetPageAsync(cancellationToken);
            var form = new Dictionary<string, string>(hidden)
            {
                ["REQ_OPR"] = "SELECT",
                ["clkStockNo"] = stockId,
                ["clkStockName"] = "",
                ["scaDate"] = date.Replace("-", ""),
                ["sqlMethod"] = "StockNo",
                ["stockNo"] = stockId,
                ["stockName"] = ""
            };
            using var response = await _http.PostAsync(_url, new FormUrlEncodedContent(form), cancellationToken);
            string html = await response.Content.ReadAsStringAsync(cancellationToken);
            return ParseTable(html, (int)response.StatusCode, stockId, date);
        }

        private async Task<(string Html, Dictionary<string, string> Hidden)> GetPageAsync(CancellationToken cancellationToken)
        {
            using var response = await _http.GetAsync(_url, cancellationToken);
            string html = await response.Content.ReadAsStringAsync(cancellationToken);
            if ((int)response.StatusCode >= 400) throw new InvalidOperationException($"集保查詢頁回應錯誤 (HTTP {(int)response.StatusCode})");
            return (html, ParseHiddenInputs(html));
        }

        /// <summary>頁面上 <c>scaDate</c> 下拉選單的日期 (value 為 yyyyMMdd)，轉成 yyyy-MM-dd、新到舊</summary>
        public static List<string> ParseAvailableDates(string html)
        {
            var select = Regex.Match(html, @"<select[^>]*name\s*=\s*[""']scaDate[""'][^>]*>(.*?)</select>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            string scope = select.Success ? select.Groups[1].Value : html;
            var list = new List<string>();
            foreach (Match m in Regex.Matches(scope, @"<option[^>]*value\s*=\s*[""'](\d{8})[""']", RegexOptions.IgnoreCase))
                if (DateTime.TryParseExact(m.Groups[1].Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                    list.Add(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            return list.Distinct().OrderByDescending(x => x, StringComparer.Ordinal).ToList();
        }

        /// <summary>所有 type=hidden 的 input (name → value)，查詢時原樣送回 (防重送 token 等)</summary>
        public static Dictionary<string, string> ParseHiddenInputs(string html)
        {
            var result = new Dictionary<string, string>();
            foreach (Match tag in Regex.Matches(html, @"<input\b[^>]*>", RegexOptions.IgnoreCase))
            {
                string t = tag.Value;
                if (!Regex.IsMatch(t, @"type\s*=\s*[""']hidden[""']", RegexOptions.IgnoreCase)) continue;
                var name = Regex.Match(t, @"name\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase);
                if (!name.Success) continue;
                var value = Regex.Match(t, @"value\s*=\s*[""']([^""']*)[""']", RegexOptions.IgnoreCase);
                result[name.Groups[1].Value] = WebUtility.HtmlDecode(value.Success ? value.Groups[1].Value : "");
            }
            return result;
        }

        /// <summary>
        /// 解析結果表格：每列 &lt;td&gt; 依序為 序號、持股分級、人數、股數、占集保庫存數比例%。
        /// 序號 1~15、17 才收 (16 差異數調整略過)；完全沒有符合的列丟 InvalidOperationException (查無資料、被擋或改版，不當成沒資料)。
        /// </summary>
        public static List<StockHoldingLevelEntity> ParseTable(string html, int httpStatus, string stockId, string date)
        {
            if (httpStatus >= 400) throw new InvalidOperationException($"集保回應錯誤 (HTTP {httpStatus})");
            var rows = new List<StockHoldingLevelEntity>();
            foreach (Match tr in Regex.Matches(html, @"<tr\b[^>]*>(.*?)</tr>", RegexOptions.Singleline | RegexOptions.IgnoreCase))
            {
                var cells = Regex.Matches(tr.Groups[1].Value, @"<td\b[^>]*>(.*?)</td>", RegexOptions.Singleline | RegexOptions.IgnoreCase)
                    .Select(c => WebUtility.HtmlDecode(Regex.Replace(c.Groups[1].Value, "<.*?>", "")).Trim()).ToArray();
                if (cells.Length < 5 || !int.TryParse(cells[0], out int code) || !TdccHoldingApiClient.LevelNames.TryGetValue(code, out var level)) continue;
                rows.Add(new StockHoldingLevelEntity
                {
                    StockId = stockId,
                    Date = date,
                    Level = level,
                    People = ToLong(cells[2]),
                    Units = ToLong(cells[3]),
                    Percent = double.TryParse(cells[4].Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var p) ? p : null
                });
            }
            if (rows.Count == 0) throw new InvalidOperationException($"集保查無 {stockId} 在 {date} 的股權分散資料 (查詢被擋、查無此股或頁面改版)");
            return rows.GroupBy(r => r.Level).Select(g => g.Last()).ToList();
        }

        private static long? ToLong(string s) => long.TryParse(s.Replace(",", ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
    }
}
