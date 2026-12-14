using System.Globalization;
using System.Text.Json;
using StockDashboard.Models.Entities;

namespace StockDashboard.Services
{
    public interface ITpexIndexApiClient
    {
        // 櫃買指數近期日收盤 (櫃買中心開放資料，只有近期、沒有完整歷史)，由舊到新
        Task<List<MarketIndexEntity>> GetRecentAsync(CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// 櫃買中心 OpenAPI <c>/openapi/v1/tpex_index</c>：櫃買指數的日收盤與漲跌 (Yahoo 的 ^TWOII 已下架，查不到資料)。
    /// 只回傳近期幾天 (約當月)，沒有開高低與成交量，所以開高低都用收盤價，成交量 0；靠每次更新累積歷史。
    /// </summary>
    public class TpexIndexApiClient : ITpexIndexApiClient
    {
        public const string DefaultUrl = "https://www.tpex.org.tw/openapi/v1/tpex_index";

        private readonly HttpClient _http;
        private readonly string _url;

        public TpexIndexApiClient(HttpClient http, IConfiguration? configuration = null)
        {
            _http = http;
            _url = configuration?["Tpex:IndexUrl"] ?? DefaultUrl;
        }

        public async Task<List<MarketIndexEntity>> GetRecentAsync(CancellationToken cancellationToken = default)
        {
            using var response = await _http.GetAsync(_url, cancellationToken);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            return ParseResponse(body, (int)response.StatusCode);
        }

        /// <summary>
        /// 解析 [{"Date":"1151111","Close":"250.12","Change":"1.2"},...]：欄位名稱不分大小寫；
        /// 日期可能是民國 7 碼 (1151111)、西元 8 碼 (20261111) 或帶分隔符號；收盤價可能是字串且帶千分位逗號。
        /// 日期或收盤價無法解析的列略過，同一天以最後一筆為準；回傳由舊到新。格式不符丟 InvalidOperationException。
        /// </summary>
        public static List<MarketIndexEntity> ParseResponse(string body, int httpStatus)
        {
            if (httpStatus >= 400) throw new InvalidOperationException($"櫃買中心回應錯誤 (HTTP {httpStatus})");
            JsonDocument doc;
            try { doc = JsonDocument.Parse(body); }
            catch (JsonException) { throw new InvalidOperationException($"櫃買中心回應不是 JSON (HTTP {httpStatus})"); }

            using (doc)
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("櫃買中心回應格式不符 (預期陣列)");
                var byDate = new SortedDictionary<string, MarketIndexEntity>(StringComparer.Ordinal);
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    string? date = ParseDate(Field(item, "Date"));
                    double? close = ParseNumber(Field(item, "Close"));
                    if (date == null || close is not > 0) continue;
                    double c = Math.Round(close.Value, 2);
                    byDate[date] = new MarketIndexEntity { Code = MarketIndexApiClient.OtcCode, TradeDate = date, Open = c, High = c, Low = c, Close = c, Volume = 0 };
                }
                return byDate.Values.ToList();
            }
        }

        private static string? Field(JsonElement obj, string name)
        {
            foreach (var p in obj.EnumerateObject())
                if (p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    return p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.ValueKind == JsonValueKind.Number ? p.Value.GetRawText() : null;
            return null;
        }

        public static string? ParseDate(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string digits = new(text.Where(char.IsDigit).ToArray());
            int year, month, day;
            if (digits.Length == 8) { year = int.Parse(digits[..4]); month = int.Parse(digits[4..6]); day = int.Parse(digits[6..]); }
            else if (digits.Length is 6 or 7) { year = int.Parse(digits[..^4]) + 1911; month = int.Parse(digits[^4..^2]); day = int.Parse(digits[^2..]); }   // 民國
            else return null;
            try { return new DateTime(year, month, day).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
            catch (ArgumentOutOfRangeException) { return null; }
        }

        private static double? ParseNumber(string? text) =>
            double.TryParse(text?.Replace(",", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }
}
