using StockDashboard.Repositories;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services.LlmExport
{
    public interface ILlmExportService
    {
        /// <summary>讀出個股資料並組成給 LLM 的文字；endDate 空白 = 最新一天；查無價量資料回傳 null</summary>
        Task<string?> BuildAsync(string stockId, int days, string? endDate);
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

        public LlmExportService(IStockPriceRepository prices, IStockNameRepository names, IInstitutionalRepository institutional, IStockMarginRepository margin,
            IStockHoldingLevelRepository holding, IMarketIndexRepository marketIndex, IStockDividendRepository dividends,
            IStockMonthRevenueRepository revenue, IStockIncomeRepository income, IStockEpsRepository eps)
        {
            _prices = prices; _names = names; _institutional = institutional; _margin = margin; _holding = holding;
            _marketIndex = marketIndex; _dividends = dividends; _revenue = revenue; _income = income; _eps = eps;
        }

        public async Task<string?> BuildAsync(string stockId, int days, string? endDate)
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
                StockId = stockId, StockName = name, Days = days, EndDate = endDate, Prices = prices,
                Institutional = await OrEmpty(() => _institutional.GetByStockAsync(stockId)),
                Margin = await OrEmpty(() => _margin.GetByStockIdAsync(stockId)),
                HoldingLevels = await OrEmpty(() => _holding.GetByStockIdAsync(stockId)),
                Twii = await OrEmpty(() => _marketIndex.GetAllAsync(MarketIndexApiClient.TwiiCode)),
                Sox = await OrEmpty(() => _marketIndex.GetAllAsync(MarketIndexApiClient.SoxCode)),
                Dividends = await OrEmpty(() => _dividends.GetByStockIdAsync(stockId)),
                Revenue = await OrEmpty(() => _revenue.GetByStockIdAsync(stockId)),
                Income = await OrEmpty(() => _income.GetByStockIdAsync(stockId)),
                Eps = await OrEmpty(() => _eps.GetByStockIdAsync(stockId)),
            };
            return LlmDataBuilder.Build(input);
        }

        private static async Task<List<T>> OrEmpty<T>(Func<Task<IEnumerable<T>>> load)
        {
            try { return (await load()).ToList(); } catch { return new List<T>(); }
        }
    }
}
