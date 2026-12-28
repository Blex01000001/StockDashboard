using System.Globalization;
using System.Text.Json;
using StockDashboard.Models.Entities;

namespace StockDashboard.Services
{
    public interface IMarginMarketApiClient
    {
        /// <summary>證交所某一天全部上市股票的融資融券 (一個請求)。非交易日回傳空清單；格式不符或網路錯誤丟例外，不可當成沒資料。</summary>
        Task<List<StockMarginDailyEntity>> GetTwseAsync(DateTime date, CancellationToken cancellationToken = default);

        /// <summary>櫃買中心某一天全部上櫃股票的融資融券 (一個請求)。非交易日回傳空清單；格式不符或網路錯誤丟例外。</summary>
        Task<List<StockMarginDailyEntity>> GetTpexAsync(DateTime date, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// 全市場每日融資融券 (單位：張)，取代 FinMind 逐檔下載 (每週約 1300 個請求)：
    /// 上市 = 證交所 <c>/rwd/zh/marginTrading/MI_MARGN?date=yyyyMMdd&amp;selectType=STOCK&amp;response=json</c>，
    /// 上櫃 = 櫃買中心 <c>/www/zh-tw/margin/balance?date=yyyy/MM/dd&amp;response=json</c> (OpenAPI 的 tpex_mainboard_margin_balance 只有最新一天，不能指定日期)。
    /// 兩個來源的欄位順序都是固定的，解析時先核對表頭，對不上就丟例外 (格式改版，不當成沒資料)。
    /// </summary>
    public class MarginMarketApiClient : IMarginMarketApiClient
    {
        public const string DefaultTwseUrl = "https://www.twse.com.tw/rwd/zh/marginTrading/MI_MARGN";
        public const string DefaultTpexUrl = "https://www.tpex.org.tw/www/zh-tw/margin/balance";

        private readonly HttpClient _http;
        private readonly string _twseUrl;
        private readonly string _tpexUrl;

        public MarginMarketApiClient(HttpClient http, IConfiguration? configuration = null)
        {
            _http = http;
            _twseUrl = configuration?["Twse:MarginUrl"] ?? DefaultTwseUrl;
            _tpexUrl = configuration?["Tpex:MarginUrl"] ?? DefaultTpexUrl;
        }

        public async Task<List<StockMarginDailyEntity>> GetTwseAsync(DateTime date, CancellationToken cancellationToken = default) =>
            ParseTwse(await GetBodyAsync($"{_twseUrl}?response=json&date={date:yyyyMMdd}&selectType=STOCK", "證交所", cancellationToken), date);

        public async Task<List<StockMarginDailyEntity>> GetTpexAsync(DateTime date, CancellationToken cancellationToken = default) =>
            ParseTpex(await GetBodyAsync($"{_tpexUrl}?response=json&id=&date={date:yyyy/MM/dd}", "櫃買中心", cancellationToken), date);

        private async Task<string> GetBodyAsync(string url, string who, CancellationToken cancellationToken)
        {
            using var response = await _http.GetAsync(url, cancellationToken);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"{who}回應 HTTP {(int)response.StatusCode} {response.StatusCode}" +
                    ((int)response.StatusCode is 403 or 429 ? "（可能因請求過於頻繁被暫時封鎖，請稍候再試）" : ""));
            return body;
        }

        /// <summary>
        /// 證交所 {"stat":"OK","tables":[{},{"fields":[代號,名稱,(融資)買進,賣出,現金償還,前日餘額,今日餘額,次一營業日限額,(融券)買進,賣出,現券償還,前日餘額,今日餘額,次一營業日限額,資券互抵,註記],"data":[...]}]}。
        /// 融券的「買進」是回補、「賣出」是融券賣出。代號空白的「合計」列略過。stat 不是 OK (非交易日) 或沒有資料列回傳空清單。
        /// </summary>
        public static List<StockMarginDailyEntity> ParseTwse(string body, DateTime date)
        {
            using var doc = ParseJson(body, "證交所");
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("證交所融資融券回應格式不符 (不是 JSON 物件)");
            if (!root.TryGetProperty("stat", out var stat) || stat.GetString() != "OK") return new();
            if (!root.TryGetProperty("tables", out var tables) || tables.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("證交所融資融券回應找不到 tables");

            foreach (var table in tables.EnumerateArray())
            {
                if (table.ValueKind != JsonValueKind.Object || !table.TryGetProperty("fields", out var fieldsEl) || !table.TryGetProperty("data", out var data)) continue;
                var fields = fieldsEl.EnumerateArray().Select(f => (f.GetString() ?? "").Trim()).ToList();
                if (fields.Count == 0 || fields[0] != "代號") continue;
                string[] expected = ["代號", "名稱", "買進", "賣出", "現金償還", "前日餘額", "今日餘額", "次一營業日限額", "買進", "賣出", "現券償還", "前日餘額", "今日餘額", "次一營業日限額", "資券互抵"];
                if (fields.Count < expected.Length || !expected.Select((e, i) => fields[i] == e).All(x => x))
                    throw new InvalidOperationException("證交所融資融券的欄位格式無法辨識 (網站可能改版)");

                string tradeDate = date.ToString("yyyy-MM-dd");
                var rows = new List<StockMarginDailyEntity>();
                foreach (var row in data.EnumerateArray())
                {
                    string id = Cell(row, 0)?.Trim() ?? "";
                    if (id.Length == 0) continue;   // 合計
                    rows.Add(new StockMarginDailyEntity
                    {
                        StockId = id, TradeDate = tradeDate,
                        MarginBuy = Num(row, 2), MarginSell = Num(row, 3), MarginCashRepay = Num(row, 4),
                        MarginPrevBalance = Num(row, 5), MarginBalance = Num(row, 6), MarginLimit = Num(row, 7),
                        ShortBuy = Num(row, 8), ShortSell = Num(row, 9), ShortCashRepay = Num(row, 10),
                        ShortPrevBalance = Num(row, 11), ShortBalance = Num(row, 12), ShortLimit = Num(row, 13),
                        OffsetLoanAndShort = Num(row, 14)
                    });
                }
                return rows.GroupBy(r => r.StockId).Select(g => g.Last()).ToList();
            }
            throw new InvalidOperationException("證交所融資融券回應找不到「代號」開頭的資料表");
        }

        /// <summary>
        /// 櫃買中心 {"tables":[{"fields":[代號,名稱,前資餘額(張),資買,資賣,現償,資餘額,資屬證金,資使用率(%),資限額,前券餘額(張),券賣,券買,券償,券餘額,券屬證金,券使用率(%),券限額,資券相抵(張),備註],"data":[...]}]}。
        /// 依欄位名稱取值；非交易日 data 為空，回傳空清單。
        /// </summary>
        public static List<StockMarginDailyEntity> ParseTpex(string body, DateTime date)
        {
            using var doc = ParseJson(body, "櫃買中心");
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("tables", out var tables) || tables.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("櫃買中心融資融券回應格式不符 (找不到 tables)");

            foreach (var table in tables.EnumerateArray())
            {
                if (table.ValueKind != JsonValueKind.Object || !table.TryGetProperty("fields", out var fieldsEl) || !table.TryGetProperty("data", out var data)) continue;
                var fields = fieldsEl.EnumerateArray().Select(f => string.Concat((f.GetString() ?? "").Where(c => !char.IsWhiteSpace(c)))).ToList();
                int Idx(string name) => fields.IndexOf(name);
                int code = Idx("代號"), mBuy = Idx("資買"), mSell = Idx("資賣"), mRepay = Idx("現償"), mPrev = Idx("前資餘額(張)"), mBal = Idx("資餘額"), mLimit = Idx("資限額");
                int sSell = Idx("券賣"), sBuy = Idx("券買"), sRepay = Idx("券償"), sPrev = Idx("前券餘額(張)"), sBal = Idx("券餘額"), sLimit = Idx("券限額"), offset = Idx("資券相抵(張)");
                if (new[] { code, mBuy, mSell, mRepay, mPrev, mBal, mLimit, sSell, sBuy, sRepay, sPrev, sBal, sLimit, offset }.Any(i => i < 0))
                    throw new InvalidOperationException("櫃買中心融資融券的欄位格式無法辨識 (網站可能改版)");

                string tradeDate = date.ToString("yyyy-MM-dd");
                var rows = new List<StockMarginDailyEntity>();
                foreach (var row in data.EnumerateArray())
                {
                    string id = Cell(row, code)?.Trim() ?? "";
                    if (id.Length == 0) continue;
                    rows.Add(new StockMarginDailyEntity
                    {
                        StockId = id, TradeDate = tradeDate,
                        MarginBuy = Num(row, mBuy), MarginSell = Num(row, mSell), MarginCashRepay = Num(row, mRepay),
                        MarginPrevBalance = Num(row, mPrev), MarginBalance = Num(row, mBal), MarginLimit = Num(row, mLimit),
                        ShortSell = Num(row, sSell), ShortBuy = Num(row, sBuy), ShortCashRepay = Num(row, sRepay),
                        ShortPrevBalance = Num(row, sPrev), ShortBalance = Num(row, sBal), ShortLimit = Num(row, sLimit),
                        OffsetLoanAndShort = Num(row, offset)
                    });
                }
                return rows.GroupBy(r => r.StockId).Select(g => g.Last()).ToList();
            }
            throw new InvalidOperationException("櫃買中心融資融券回應找不到資料表");
        }

        private static JsonDocument ParseJson(string body, string who)
        {
            try { return JsonDocument.Parse(body); }
            catch (JsonException)
            {
                string head = body.Length > 60 ? body[..60] : body;
                throw new InvalidOperationException($"{who}回傳的不是 JSON 資料（可能被暫時封鎖或網址已變更）。回應開頭：{head.ReplaceLineEndings(" ")}");
            }
        }

        private static string? Cell(JsonElement row, int index)
        {
            if (row.ValueKind != JsonValueKind.Array || index < 0 || index >= row.GetArrayLength()) return null;
            var c = row[index];
            return c.ValueKind == JsonValueKind.String ? c.GetString() : c.ValueKind == JsonValueKind.Number ? c.GetRawText() : null;
        }

        // 去千分位逗號；空白或 "--" 為 null
        private static long? Num(JsonElement row, int index)
        {
            string? s = Cell(row, index)?.Replace(",", "").Trim();
            return !string.IsNullOrEmpty(s) && long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : null;
        }
    }
}
