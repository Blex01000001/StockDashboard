using System.Globalization;
using System.Text.Json;
using StockDashboard.Models.Entities;

namespace StockDashboard.Services
{
    public interface IFinMindPriceApiClient
    {
        // 個股日線 (TaiwanStockPrice，含上市與上櫃)：一次回傳整段期間，由舊到新
        Task<List<StockDailyPriceEntity>> GetDailyPricesAsync(string stockId, DateTime from, DateTime to, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// FinMind 個股日線 (TaiwanStockPrice)：證交所查不到的上櫃股票用它補。
    /// 欄位：Trading_Volume (股)、Trading_money、open/max/min/close (原始價，未還原)、spread (漲跌價差，有正負)、Trading_turnover (成交筆數)。
    /// </summary>
    public class FinMindPriceApiClient : IFinMindPriceApiClient
    {
        // TaiwanStockPrice 最早的日期 (FinMind 說明：1994-10-01)
        public static readonly DateTime EarliestDate = new(1994, 10, 1);

        private readonly HttpClient _http;
        private readonly string _dataUrl;

        public FinMindPriceApiClient(HttpClient http, IConfiguration? configuration = null)
        {
            _http = http;
            _dataUrl = configuration?["FinMind:DataUrl"] ?? FinMindApiClient.DefaultDataUrl;
        }

        public async Task<List<StockDailyPriceEntity>> GetDailyPricesAsync(string stockId, DateTime from, DateTime to, CancellationToken cancellationToken = default)
        {
            string url = $"{_dataUrl}?dataset=TaiwanStockPrice&data_id={Uri.EscapeDataString(stockId)}&start_date={from:yyyy-MM-dd}&end_date={to:yyyy-MM-dd}";
            using var response = await _http.GetAsync(url, cancellationToken);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            return Parse(stockId, FinMindApiClient.ParseResponse(body, (int)response.StatusCode));
        }

        /// <summary>
        /// FinMind 欄位 → StockDailyPrice。沒有成交的日子 (成交量 0、價格 0) 略過；
        /// 價格為 0 的欄位視為沒有資料 (null)，與證交所「--」的處理一致。
        /// </summary>
        public static List<StockDailyPriceEntity> Parse(string stockId, IEnumerable<JsonElement> data)
        {
            var result = new List<StockDailyPriceEntity>();
            foreach (var e in data)
            {
                string? date = Str(e, "date");
                if (string.IsNullOrEmpty(date)) continue;
                long volume = Long(e, "Trading_Volume") ?? 0;
                double? close = Price(e, "close");
                if (volume == 0 && close == null) continue;

                result.Add(new StockDailyPriceEntity
                {
                    StockId = stockId,
                    TradeDate = date,
                    Volume = volume,
                    Amount = Long(e, "Trading_money"),
                    OpenPrice = Price(e, "open"),
                    HighPrice = Price(e, "max"),
                    LowPrice = Price(e, "min"),
                    ClosePrice = close,
                    PriceChange = Double(e, "spread"),
                    TradeCount = (int?)Long(e, "Trading_turnover")
                });
            }
            return result.OrderBy(r => r.TradeDate, StringComparer.Ordinal).ToList();
        }

        private static double? Price(JsonElement e, string name) => Double(e, name) is double d and > 0 ? d : null;

        private static string? Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static long? Long(JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out var v)) return null;
            if (v.ValueKind == JsonValueKind.Number) return v.TryGetInt64(out long l) ? l : (long)Math.Round(v.GetDouble());
            return v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long p) ? p : null;
        }

        private static double? Double(JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out var v)) return null;
            if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
            return v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double p) ? p : null;
        }
    }
}
