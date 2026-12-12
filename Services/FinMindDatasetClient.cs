using System.Text.Json;
using StockDashboard.Models.Entities;

namespace StockDashboard.Services
{
    /// <summary>FinMind 個股資料集 (月營收、財報、本益比、融資融券、股權分散表)：一次請求取回單一股票一段期間的資料。</summary>
    public interface IFinMindDatasetClient
    {
        // TaiwanStockMonthRevenue
        Task<List<StockMonthRevenueEntity>> GetMonthRevenueAsync(string stockId, DateTime from, DateTime to, CancellationToken cancellationToken = default);

        // TaiwanStockBalanceSheet (資產負債表)、TaiwanStockCashFlowsStatement (現金流量表)
        Task<List<StockFinancialItemEntity>> GetBalanceSheetAsync(string stockId, DateTime from, DateTime to, CancellationToken cancellationToken = default);
        Task<List<StockFinancialItemEntity>> GetCashFlowAsync(string stockId, DateTime from, DateTime to, CancellationToken cancellationToken = default);

        // TaiwanStockPER (本益比、殖利率、股價淨值比)
        Task<List<StockValuationDailyEntity>> GetValuationAsync(string stockId, DateTime from, DateTime to, CancellationToken cancellationToken = default);

        // TaiwanStockMarginPurchaseShortSale (融資融券)
        Task<List<StockMarginDailyEntity>> GetMarginAsync(string stockId, DateTime from, DateTime to, CancellationToken cancellationToken = default);

        // TaiwanStockHoldingSharesPer (股權分散表)
        Task<List<StockHoldingLevelEntity>> GetHoldingLevelsAsync(string stockId, DateTime from, DateTime to, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// 封鎖 / 達上限 / 會員等級不足的判斷沿用 FinMindApiClient.ParseResponse。
    /// </summary>
    public class FinMindDatasetClient : IFinMindDatasetClient
    {
        private readonly HttpClient _http;
        private readonly string _dataUrl;

        public FinMindDatasetClient(HttpClient http, IConfiguration? configuration = null)
        {
            _http = http;
            _dataUrl = configuration?["FinMind:DataUrl"] ?? FinMindApiClient.DefaultDataUrl;
        }

        public async Task<List<StockMonthRevenueEntity>> GetMonthRevenueAsync(string stockId, DateTime from, DateTime to, CancellationToken cancellationToken = default) =>
            ParseMonthRevenue(stockId, await GetDataAsync("TaiwanStockMonthRevenue", stockId, from, to, cancellationToken));

        public async Task<List<StockFinancialItemEntity>> GetBalanceSheetAsync(string stockId, DateTime from, DateTime to, CancellationToken cancellationToken = default) =>
            ParseFinancialItems(stockId, await GetDataAsync("TaiwanStockBalanceSheet", stockId, from, to, cancellationToken));

        public async Task<List<StockFinancialItemEntity>> GetCashFlowAsync(string stockId, DateTime from, DateTime to, CancellationToken cancellationToken = default) =>
            ParseFinancialItems(stockId, await GetDataAsync("TaiwanStockCashFlowsStatement", stockId, from, to, cancellationToken));

        public async Task<List<StockValuationDailyEntity>> GetValuationAsync(string stockId, DateTime from, DateTime to, CancellationToken cancellationToken = default) =>
            ParseValuation(stockId, await GetDataAsync("TaiwanStockPER", stockId, from, to, cancellationToken));

        /// <summary>欄位 PER、PBR、dividend_yield (大小寫以 FinMind 為準)；缺 date 的列略過；同日以最後一筆為準；由舊到新</summary>
        public static List<StockValuationDailyEntity> ParseValuation(string stockId, IEnumerable<JsonElement> data)
        {
            var byDate = new Dictionary<string, StockValuationDailyEntity>();
            foreach (var e in data)
            {
                string? date = FinMindJson.Str(e, "date");
                if (string.IsNullOrEmpty(date)) continue;
                byDate[date] = new StockValuationDailyEntity
                {
                    StockId = stockId,
                    TradeDate = date,
                    Per = FinMindJson.Double(e, "PER"),
                    Pbr = FinMindJson.Double(e, "PBR"),
                    DividendYield = FinMindJson.Double(e, "dividend_yield")
                };
            }
            return byDate.Values.OrderBy(r => r.TradeDate, StringComparer.Ordinal).ToList();
        }

        public async Task<List<StockMarginDailyEntity>> GetMarginAsync(string stockId, DateTime from, DateTime to, CancellationToken cancellationToken = default) =>
            ParseMargin(stockId, await GetDataAsync("TaiwanStockMarginPurchaseShortSale", stockId, from, to, cancellationToken));

        /// <summary>FinMind 欄位 MarginPurchase* (融資)、ShortSale* (融券)；缺 date 的列略過；同日以最後一筆為準；由舊到新</summary>
        public static List<StockMarginDailyEntity> ParseMargin(string stockId, IEnumerable<JsonElement> data)
        {
            var byDate = new Dictionary<string, StockMarginDailyEntity>();
            foreach (var e in data)
            {
                string? date = FinMindJson.Str(e, "date");
                if (string.IsNullOrEmpty(date)) continue;
                byDate[date] = new StockMarginDailyEntity
                {
                    StockId = stockId,
                    TradeDate = date,
                    MarginBuy = FinMindJson.Long(e, "MarginPurchaseBuy"),
                    MarginSell = FinMindJson.Long(e, "MarginPurchaseSell"),
                    MarginCashRepay = FinMindJson.Long(e, "MarginPurchaseCashRepayment"),
                    MarginPrevBalance = FinMindJson.Long(e, "MarginPurchaseYesterdayBalance"),
                    MarginBalance = FinMindJson.Long(e, "MarginPurchaseTodayBalance"),
                    MarginLimit = FinMindJson.Long(e, "MarginPurchaseLimit"),
                    ShortSell = FinMindJson.Long(e, "ShortSaleSell"),
                    ShortBuy = FinMindJson.Long(e, "ShortSaleBuy"),
                    ShortCashRepay = FinMindJson.Long(e, "ShortSaleCashRepayment"),
                    ShortPrevBalance = FinMindJson.Long(e, "ShortSaleYesterdayBalance"),
                    ShortBalance = FinMindJson.Long(e, "ShortSaleTodayBalance"),
                    ShortLimit = FinMindJson.Long(e, "ShortSaleLimit"),
                    OffsetLoanAndShort = FinMindJson.Long(e, "OffsetLoanAndShort")
                };
            }
            return byDate.Values.OrderBy(r => r.TradeDate, StringComparer.Ordinal).ToList();
        }

        public async Task<List<StockHoldingLevelEntity>> GetHoldingLevelsAsync(string stockId, DateTime from, DateTime to, CancellationToken cancellationToken = default) =>
            ParseHoldingLevels(stockId, await GetDataAsync("TaiwanStockHoldingSharesPer", stockId, from, to, cancellationToken));

        /// <summary>欄位 HoldingSharesLevel (分級原文)、people、percent、unit (股數)；缺 date 或分級的列略過；同日同分級以最後一筆為準；依日期、分級排序</summary>
        public static List<StockHoldingLevelEntity> ParseHoldingLevels(string stockId, IEnumerable<JsonElement> data)
        {
            var byKey = new Dictionary<(string, string), StockHoldingLevelEntity>();
            foreach (var e in data)
            {
                string? date = FinMindJson.Str(e, "date"), level = FinMindJson.Str(e, "HoldingSharesLevel");
                if (string.IsNullOrEmpty(date) || string.IsNullOrEmpty(level)) continue;
                byKey[(date, level)] = new StockHoldingLevelEntity
                {
                    StockId = stockId,
                    Date = date,
                    Level = level,
                    People = FinMindJson.Long(e, "people"),
                    Units = FinMindJson.Long(e, "unit"),
                    Percent = FinMindJson.Double(e, "percent")
                };
            }
            return byKey.Values.OrderBy(r => r.Date, StringComparer.Ordinal).ThenBy(r => r.Level, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// 財報是長格式 (一列一個科目：date、type、value、origin_name)；缺 date／type／value 的列略過；同日同科目以最後一筆為準。
        /// </summary>
        public static List<StockFinancialItemEntity> ParseFinancialItems(string stockId, IEnumerable<JsonElement> data)
        {
            var byKey = new Dictionary<(string, string), StockFinancialItemEntity>();
            foreach (var e in data)
            {
                string? date = FinMindJson.Str(e, "date"), type = FinMindJson.Str(e, "type");
                double? value = FinMindJson.Double(e, "value");
                if (string.IsNullOrEmpty(date) || string.IsNullOrEmpty(type) || value == null) continue;
                byKey[(date, type)] = new StockFinancialItemEntity
                {
                    StockId = stockId,
                    Date = date,
                    Type = type,
                    Value = value.Value,
                    OriginName = FinMindJson.Str(e, "origin_name") ?? string.Empty
                };
            }
            return byKey.Values.OrderBy(r => r.Date, StringComparer.Ordinal).ThenBy(r => r.Type, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// date 是公布日 (當月 1 日)，revenue_year／revenue_month 才是營收所屬年月；缺年月的列略過；同一年月多筆以最後一筆為準。
        /// </summary>
        public static List<StockMonthRevenueEntity> ParseMonthRevenue(string stockId, IEnumerable<JsonElement> data)
        {
            var byMonth = new Dictionary<(int, int), StockMonthRevenueEntity>();
            foreach (var e in data)
            {
                long? year = FinMindJson.Long(e, "revenue_year"), month = FinMindJson.Long(e, "revenue_month"), revenue = FinMindJson.Long(e, "revenue");
                if (year == null || month is null or < 1 or > 12 || revenue == null) continue;
                byMonth[((int)year, (int)month)] = new StockMonthRevenueEntity
                {
                    StockId = stockId,
                    RevenueYear = (int)year,
                    RevenueMonth = (int)month,
                    Revenue = revenue.Value,
                    ReportDate = FinMindJson.Str(e, "date") ?? string.Empty
                };
            }
            return byMonth.Values.OrderBy(r => r.RevenueYear).ThenBy(r => r.RevenueMonth).ToList();
        }

        private async Task<List<JsonElement>> GetDataAsync(string dataset, string stockId, DateTime from, DateTime to, CancellationToken cancellationToken)
        {
            string url = $"{_dataUrl}?dataset={dataset}&data_id={Uri.EscapeDataString(stockId)}&start_date={from:yyyy-MM-dd}&end_date={to:yyyy-MM-dd}";
            using var response = await _http.GetAsync(url, cancellationToken);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            return FinMindApiClient.ParseResponse(body, (int)response.StatusCode);
        }
    }
}
