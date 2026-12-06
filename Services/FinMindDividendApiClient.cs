using System.Globalization;
using System.Text.Json;
using StockDashboard.Models.Entities;

namespace StockDashboard.Services
{
    /// <summary>個股股利資料來源 (目前是 FinMind)；回傳與來源無關的股利列。</summary>
    public interface IStockDividendApiClient
    {
        Task<List<StockDividendEntity>> GetDividendsAsync(string stockId, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// FinMind TaiwanStockDividend (股利政策表)：一次請求取回單一股票整段期間的股利決議。
    /// 欄位對應：year → Period；CashEarningsDistribution＋CashStatutorySurplus → CashDividend；
    /// StockEarningsDistribution＋StockStatutorySurplus → StockDividend；CashExDividendTradingDate／StockExDividendTradingDate → 除息日／除權日。
    /// 封鎖 / 達上限沿用 FinMindApiClient 的判斷 (FinMindBlockedException)。
    /// </summary>
    public class FinMindDividendApiClient : IStockDividendApiClient
    {
        public const string Dataset = "TaiwanStockDividend";

        private readonly HttpClient _http;
        private readonly string _dataUrl;
        private readonly Func<DateTime> _today;

        // today 只給測試用 (指定「今天」)；DI 只有一個建構函式可選
        public FinMindDividendApiClient(HttpClient http, IConfiguration? configuration = null, Func<DateTime>? today = null)
        {
            _http = http;
            _dataUrl = configuration?["FinMind:DataUrl"] ?? FinMindApiClient.DefaultDataUrl;
            _today = today ?? (() => DateTime.Today);
        }

        public async Task<List<StockDividendEntity>> GetDividendsAsync(string stockId, CancellationToken cancellationToken = default)
        {
            string url = $"{_dataUrl}?dataset={Dataset}&data_id={Uri.EscapeDataString(stockId)}&start_date={FinMindCorporateActionApiClient.EarliestDate:yyyy-MM-dd}&end_date={_today():yyyy-MM-dd}";
            using var response = await _http.GetAsync(url, cancellationToken);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            return Parse(stockId, FinMindApiClient.ParseResponse(body, (int)response.StatusCode));
        }

        /// <summary>沒有期間 (year) 的列、現金與股票都是 0 的列略過；同期間多筆以最後一筆為準；依期間由舊到新</summary>
        public static List<StockDividendEntity> Parse(string stockId, IEnumerable<JsonElement> data)
        {
            var byPeriod = new Dictionary<string, StockDividendEntity>();
            foreach (var e in data)
            {
                string? period = Str(e, "year");
                double cash = (Number(e, "CashEarningsDistribution") ?? 0) + (Number(e, "CashStatutorySurplus") ?? 0);
                double stock = (Number(e, "StockEarningsDistribution") ?? 0) + (Number(e, "StockStatutorySurplus") ?? 0);
                if (string.IsNullOrWhiteSpace(period) || (cash <= 0 && stock <= 0)) continue;
                byPeriod[period] = new StockDividendEntity
                {
                    StockId = stockId, Period = period, CashDividend = cash, StockDividend = stock,
                    CashExDate = Str(e, "CashExDividendTradingDate") ?? "", StockExDate = Str(e, "StockExDividendTradingDate") ?? ""
                };
            }
            return byPeriod.Values.OrderBy(d => d.Period, StringComparer.Ordinal).ToList();
        }

        private static string? Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static double? Number(JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out var v)) return null;
            if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
            return v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double p) ? p : null;
        }
    }
}
