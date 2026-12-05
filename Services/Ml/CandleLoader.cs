using StockDashboard.Models;
using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services.Ml
{
    /// <summary>讀單檔股票的完整日線 (由舊到新)，可選還原股價 (與型態掃描同一套：依除權息事件還原；沒有事件的股票不變)</summary>
    public interface ICandleLoader
    {
        Task<List<StockDataPoint>> LoadAsync(string stockId, bool adjusted);
    }

    public class CandleLoader : ICandleLoader
    {
        private readonly IStockPriceRepository _prices;
        private readonly IStockCorporateActionRepository _actions;

        public CandleLoader(IStockPriceRepository prices, IStockCorporateActionRepository actions)
        {
            _prices = prices;
            _actions = actions;
        }

        public async Task<List<StockDataPoint>> LoadAsync(string stockId, bool adjusted)
        {
            var candles = (await _prices.GetAllCandlesAsync(stockId)).ToList();
            if (adjusted && candles.Count > 0) candles = PriceAdjuster.ApplyToCandles(candles, await _actions.GetByStockIdAsync(stockId));
            return candles;
        }
    }
}
