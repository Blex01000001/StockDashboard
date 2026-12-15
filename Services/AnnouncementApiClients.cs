using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using StockDashboard.Models.Entities;

namespace StockDashboard.Services
{
    public interface ITwseAnnouncementApiClient
    {
        // 證交所 OpenAPI：上市公司「當日」重大訊息 (已排除格式不符的列；尚未過濾除權息)
        Task<List<StockAnnouncementEntity>> GetTodayAsync(CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// 證交所 OpenAPI <c>opendata/t187ap04_L</c> (設定 <c>Twse:AnnouncementUrl</c>)：JSON 陣列，欄位 出表日期、發言日期 (民國 7 碼)、發言時間、公司代號、公司名稱、主旨、符合條款、事實發生日、說明。
    /// 只有當日資料，所以每天更新才會累積歷史。欄位名稱的前後空白會去掉再比對。沙盒連不到證交所，格式只依公開說明與測試資料驗證。
    /// </summary>
    public class TwseAnnouncementApiClient : ITwseAnnouncementApiClient
    {
        public const string DefaultUrl = "https://openapi.twse.com.tw/v1/opendata/t187ap04_L";
        private readonly HttpClient _http;
        private readonly string _url;

        public TwseAnnouncementApiClient(HttpClient http, IConfiguration? configuration = null)
        {
            _http = http;
            _url = configuration?["Twse:AnnouncementUrl"] ?? DefaultUrl;
        }

        public async Task<List<StockAnnouncementEntity>> GetTodayAsync(CancellationToken cancellationToken = default)
        {
            using var response = await _http.GetAsync(_url, cancellationToken);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            if ((int)response.StatusCode >= 400) throw new InvalidOperationException($"證交所重大訊息回應錯誤 (HTTP {(int)response.StatusCode})");
            return Parse(body);
        }

        public static List<StockAnnouncementEntity> Parse(string json)
        {
            JsonDocument doc;
            try { doc = JsonDocument.Parse(json); }
            catch (JsonException) { throw new InvalidOperationException("證交所重大訊息不是有效的 JSON (可能被封鎖或改版)"); }
            using (doc)
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("證交所重大訊息格式不符 (預期 JSON 陣列)");
                var list = new List<StockAnnouncementEntity>();
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var f = new Dictionary<string, string>();
                    foreach (var p in item.EnumerateObject()) f[p.Name.Trim()] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? "" : p.Value.ToString();
                    string id = f.GetValueOrDefault("公司代號", "").Trim();
                    string subject = f.GetValueOrDefault("主旨", "").Trim();
                    string? date = AnnouncementFilter.ParseRocDate(f.GetValueOrDefault("發言日期"));
                    if (id.Length == 0 || subject.Length == 0 || date == null) continue;
                    string content = f.GetValueOrDefault("說明", "").Trim();
                    list.Add(new StockAnnouncementEntity
                    {
                        StockId = id, Date = date, Time = AnnouncementFilter.ParseTime(f.GetValueOrDefault("發言時間")),
                        Subject = subject, Content = content.Length == 0 ? null : content, Source = "twse"
                    });
                }
                return list;
            }
        }
    }

    public interface IMopsAnnouncementApiClient
    {
        // 公開資訊觀測站「歷史重大訊息」：單一股票某一年 (西元) 的重大訊息；查無資料回傳空清單
        Task<List<StockAnnouncementEntity>> GetYearAsync(string stockId, int year, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// 公開資訊觀測站 t05st01 歷史重大訊息 (設定 <c>Mops:QueryUrl</c>)：POST 表單 (co_id、year 民國年)，回傳 HTML 表格，一次是該檔該年全部。
    /// 擋連續請求很兇，被擋 (頁面含「頁面無法執行」「查詢過於頻繁」等) 一律丟例外，不當成沒資料。
    /// 表格列只取 發言日期、發言時間、主旨，不含說明全文 (全文要再逐則查詢，請求量太大)。
    /// 沙盒連不到觀測站且觀測站改版過，表單欄位與 HTML 格式未實測；網址與格式變了請先改 Mops:QueryUrl。
    /// </summary>
    public class MopsAnnouncementApiClient : IMopsAnnouncementApiClient
    {
        public const string DefaultUrl = "https://mops.twse.com.tw/mops/web/ajax_t05st01";
        private readonly HttpClient _http;
        private readonly string _url;

        public MopsAnnouncementApiClient(HttpClient http, IConfiguration? configuration = null)
        {
            _http = http;
            _url = configuration?["Mops:QueryUrl"] ?? DefaultUrl;
        }

        public async Task<List<StockAnnouncementEntity>> GetYearAsync(string stockId, int year, CancellationToken cancellationToken = default)
        {
            var form = new Dictionary<string, string>
            {
                ["encodeURIComponent"] = "1", ["step"] = "1", ["firstin"] = "1", ["off"] = "1",
                ["TYPEK"] = "all", ["queryName"] = "co_id", ["inpuType"] = "co_id", ["isnew"] = "false",
                ["co_id"] = stockId, ["year"] = (year - 1911).ToString(), ["month"] = "", ["day"] = ""
            };
            using var response = await _http.PostAsync(_url, new FormUrlEncodedContent(form), cancellationToken);
            string html = await response.Content.ReadAsStringAsync(cancellationToken);
            return ParseTable(html, (int)response.StatusCode, stockId);
        }

        public static List<StockAnnouncementEntity> ParseTable(string html, int httpStatus, string stockId)
        {
            if (httpStatus >= 400) throw new InvalidOperationException($"觀測站回應錯誤 (HTTP {httpStatus})");
            if (Regex.IsMatch(html, "頁面無法執行|查詢過於頻繁|THE PAGE CANNOT BE ACCESSED|Overrun|安全性考量|請稍後再試", RegexOptions.IgnoreCase))
                throw new InvalidOperationException("觀測站拒絕查詢 (請求太頻繁被擋，請稍後再試)");
            var list = new List<StockAnnouncementEntity>();
            foreach (Match tr in Regex.Matches(html, @"<tr\b[^>]*>(.*?)</tr>", RegexOptions.Singleline | RegexOptions.IgnoreCase))
            {
                var cells = Regex.Matches(tr.Groups[1].Value, @"<td\b[^>]*>(.*?)</td>", RegexOptions.Singleline | RegexOptions.IgnoreCase)
                    .Select(c => WebUtility.HtmlDecode(Regex.Replace(c.Groups[1].Value, "<.*?>", "")).Trim()).ToArray();
                // 欄位順序：公司代號、公司名稱、發言日期、發言時間、主旨、(詳細資料按鈕)
                if (cells.Length < 5) continue;
                string? date = AnnouncementFilter.ParseRocDate(cells[2]);
                if (date == null || cells[4].Length == 0) continue;
                list.Add(new StockAnnouncementEntity { StockId = stockId, Date = date, Time = AnnouncementFilter.ParseTime(cells[3]), Subject = cells[4], Source = "mops" });
            }
            if (list.Count == 0 && !html.Contains("查無") && !html.Contains("無資料"))
                throw new InvalidOperationException("觀測站回應找不到重大訊息表格 (被擋或頁面改版)");
            return list;
        }
    }
}
