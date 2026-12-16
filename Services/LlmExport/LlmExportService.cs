using StockDashboard.Models;
using StockDashboard.Repositories;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services.LlmExport
{
    public interface ILlmExportService
    {
        /// <summary>讀出個股資料並組成給 LLM 的文字；endDate 空白 = 最新一天；startDate 有值 = 自訂區間 (忽略 days)；查無價量資料回傳 null</summary>
        Task<string?> BuildAsync(string stockId, int days, string? endDate, string? startDate = null);
    }

    public class LlmExportService : ILlmExportService
    {
        private readonly IStockPriceRepository _prices;
        private readonly IStockNameRepository _names;
        private readonly IInstitutionalRepository _institutional;
        private readonly IStockMarginRepository _margin;
        private readonly IStockHoldingLevelRepository _holding;
        private readonly IMarketIndexRepository _marketIndex;
        private readonly IStockDividendRepository _dividends;
        private readonly IStockMonthRevenueRepository _revenue;
        private readonly IStockIncomeRepository _income;
        private readonly IStockEpsRepository _eps;
        private readonly IIndustryRepository _industry;
        private readonly IStockAnnouncementRepository _announcements;

        public const int MinForeignStocks = 500;   // 全市場外資加總至少要有這麼多檔 (只同步幾檔的日子不輸出)
        public const int ContextDays = 220;        // 大環境資料往前讀這麼多日曆天 (涵蓋 120 個交易日加 20 日摘要)

        public LlmExportService(IStockPriceRepository prices, IStockNameRepository names, IInstitutionalRepository institutional, IStockMarginRepository margin,
            IStockHoldingLevelRepository holding, IMarketIndexRepository marketIndex, IStockDividendRepository dividends,
            IStockMonthRevenueRepository revenue, IStockIncomeRepository income, IStockEpsRepository eps, IIndustryRepository industry, IStockAnnouncementRepository announcements)
        {
            _prices = prices; _names = names; _institutional = institutional; _margin = margin; _holding = holding;
            _marketIndex = marketIndex; _dividends = dividends; _revenue = revenue; _income = income; _eps = eps; _industry = industry; _announcements = announcements;
        }

        public async Task<string?> BuildAsync(string stockId, int days, string? endDate, string? startDate = null)
        {
            // 均線 (MA120) 與量比需要窗口之前的資料，所以價量讀全部 (一檔約幾千列，很小)
            var prices = (await _prices.GetHistoricalPricesAsync(stockId, "0000-01-01", "9999-12-31")).ToList();
            if (prices.Count == 0) return null;

            // 股票名稱只是附加顯示：查失敗不可讓主要功能失敗
            string? name = null;
            try { name = await _names.GetStockNameAsync(stockId); } catch { }

            // 其餘資料來源也都是附加：某張表不存在或沒資料就留空，不影響價量
            var input = new LlmExportInput
            {
                StockId = stockId, StockName = name, Days = days, EndDate = endDate, StartDate = startDate, Prices = prices,
                Institutional = await OrEmpty(() => _institutional.GetByStockAsync(stockId)),
                Margin = await OrEmpty(() => _margin.GetByStockIdAsync(stockId)),
                HoldingLevels = await OrEmpty(() => _holding.GetByStockIdAsync(stockId)),
                Twii = await OrEmpty(() => _marketIndex.GetAllAsync(MarketIndexApiClient.TwiiCode)),
                Sox = await OrEmpty(() => _marketIndex.GetAllAsync(MarketIndexApiClient.SoxCode)),
                Dividends = await OrEmpty(() => _dividends.GetByStockIdAsync(stockId)),
                Revenue = await OrEmpty(() => _revenue.GetByStockIdAsync(stockId)),
                Income = await OrEmpty(() => _income.GetByStockIdAsync(stockId)),
                Eps = await OrEmpty(() => _eps.GetByStockIdAsync(stockId)),
                Announcements = await OrEmpty(() => _announcements.GetByStockIdAsync(stockId)),
                Otc = await OrEmpty(() => _marketIndex.GetAllAsync(MarketIndexApiClient.OtcCode)),
                UsdTwd = await OrEmpty(() => _marketIndex.GetAllAsync(MarketIndexApiClient.UsdTwdCode)),
            };

            // 大環境資料：全市場外資、同產業等權漲跌 (都由資料庫現有資料算出，不需另外同步)；失敗一律留空
            string last = string.IsNullOrEmpty(endDate) ? prices.Max(p => p.TradeDate)! : endDate;
            var from0 = (DateTime.TryParse(last, out var lastDate) ? lastDate : DateTime.Today).AddDays(-ContextDays);
            if (DateTime.TryParse(startDate, out var sd) && sd < from0) from0 = sd.AddDays(-30);   // 自訂區間較長時，大環境資料也要涵蓋整段
            string from = from0.ToString("yyyy-MM-dd");
            input.MarketForeign = await OrEmpty(async () => (await _institutional.GetMarketForeignNetAsync(from, last, MinForeignStocks)).AsEnumerable());
            try
            {
                string? code = await _industry.GetIndustryCodeAsync(stockId);
                if (code != null)
                {
                    input.IndustryName = IndustryNames.NameOf(code);
                    var ids = await _industry.GetStockIdsByIndustryAsync(code);
                    input.IndustryPrices = (await _prices.GetMultipleHistoricalPricesAsync(ids, from, last)).ToList();
                }
            }
            catch { /* 附加資料：失敗就不輸出產業欄位 */ }
            return LlmDataBuilder.Build(input);
        }

        private static async Task<List<T>> OrEmpty<T>(Func<Task<IEnumerable<T>>> load)
        {
            try { return (await load()).ToList(); } catch { return new List<T>(); }
        }
    }
}
