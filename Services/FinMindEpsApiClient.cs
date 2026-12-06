using System.Globalization;
using System.Text.Json;
using StockDashboard.Models.Entities;

namespace StockDashboard.Services
{
    /// <summary>個股單季 EPS 資料來源 (目前是 FinMind)。</summary>
    public interface IStockEpsApiClient
    {
        Task<List<StockEpsEntity>> GetEpsAsync(string stockId, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// FinMind TaiwanStockFinancialStatements (綜合損益表)：一次請求取回單一股票整段期間的全部科目，只取 type = EPS (基本每股盈餘)。
    /// 每列的 date 是財報期間的季底 (03-31、06-30、09-30、12-31)，value 是該季單季 EPS。
    /// 封鎖 / 達上限沿用 FinMindApiClient 的判斷 (FinMindBlockedException)。
    /// </summary>
    public class FinMindEpsApiClient : IStockEpsApiClient
    {
        public const string Dataset = "TaiwanStockFinancialStatements";

        private readonly HttpClient _http;
        private readonly string _dataUrl;
        private readonly Func<DateTime> _today;

        // today 只給測試用 (指定「今天」)；DI 只有一個建構函式可選
        public FinMindEpsApiClient(HttpClient http, IConfiguration? configuration = null, Func<DateTime>? today = null)
        {
            _http = http;
            _dataUrl = configuration?["FinMind:DataUrl"] ?? FinMindApiClient.DefaultDataUrl;
            _today = today ?? (() => DateTime.Today);
        }

        public async Task<List<StockEpsEntity>> GetEpsAsync(string stockId, CancellationToken cancellationToken = default)
        {
            string url = $"{_dataUrl}?dataset={Dataset}&data_id={Uri.EscapeDataString(stockId)}&start_date={FinMindCorporateActionApiClient.EarliestDate:yyyy-MM-dd}&end_date={_today():yyyy-MM-dd}";
            using var response = await _http.GetAsync(url, cancellationToken);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            return Parse(stockId, FinMindApiClient.ParseResponse(body, (int)response.StatusCode));
        }

        /// <summary>只取 type = EPS 且日期是季底月份 (3/6/9/12) 的列；同一季多筆以最後一筆為準；由舊到新</summary>
        public static List<StockEpsEntity> Parse(string stockId, IEnumerable<JsonElement> data)
        {
            var byQuarter = new Dictionary<(int, int), StockEpsEntity>();
            foreach (var e in data)
            {
                if (Str(e, "type") != "EPS") continue;
                if (!DateTime.TryParseExact(Str(e, "date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) || date.Month % 3 != 0) continue;
                if (!e.TryGetProperty("value", out var v) || v.ValueKind != JsonValueKind.Number) continue;
                int quarter = date.Month / 3;
                byQuarter[(date.Year, quarter)] = new StockEpsEntity { StockId = stockId, Year = date.Year, Quarter = quarter, Eps = v.GetDouble() };
            }
            return byQuarter.Values.OrderBy(r => r.Year).ThenBy(r => r.Quarter).ToList();
        }

        private static string? Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }
}
