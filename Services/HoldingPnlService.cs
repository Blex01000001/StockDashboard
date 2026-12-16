using StockDashboard.Repositories.Interfaces;

namespace StockDashboard.Services
{
    /// <summary>持股總覽的一列</summary>
    public record HoldingOverviewRow(string StockId, HoldingSummary Summary, bool HasWarning);

    public interface IHoldingPnlService
    {
        /// <summary>單檔：完整損益 (含累積損益曲線、交易與股利明細)</summary>
        Task<HoldingResult> GetStockAsync(string stockId);

        /// <summary>所有有交易紀錄的股票 (含已全部賣出的)，各一列</summary>
        Task<List<HoldingOverviewRow>> GetOverviewAsync();
    }

    /// <summary>把交易、股利政策、股價載入後交給 <see cref="HoldingPnl"/> 計算。</summary>
    public class HoldingPnlService : IHoldingPnlService
    {
        private readonly IHoldingTradeRepository _trades;
        private readonly IStockDividendRepository _dividends;
        private readonly IStockPriceRepository _prices;
        private readonly ILatestCloseRepository _latest;

        public HoldingPnlService(IHoldingTradeRepository trades, IStockDividendRepository dividends,
            IStockPriceRepository prices, ILatestCloseRepository latest)
        {
            _trades = trades;
            _dividends = dividends;
            _prices = prices;
            _latest = latest;
        }

        public async Task<HoldingResult> GetStockAsync(string stockId)
        {
            var trades = (await _trades.GetByStockIdAsync(stockId)).ToList();
            if (trades.Count == 0) return new HoldingResult();
            var policies = await _dividends.GetByStockIdAsync(stockId);
            var overrides = await _trades.GetOverridesAsync(stockId);
            var rows = await _prices.GetHistoricalPricesAsync(stockId, trades.Select(t => t.TradeDate).Min(StringComparer.Ordinal)!, "9999-12-31");
            // 損益用原始 (未還原) 收盤價：交易價格是當時實際成交價，股利另外計入
            var prices = rows.Where(r => r.ClosePrice is > 0).Select(r => (r.TradeDate, r.ClosePrice!.Value));
            return HoldingPnl.Calculate(trades, policies, overrides, prices);
        }

        public async Task<List<HoldingOverviewRow>> GetOverviewAsync()
        {
            var all = (await _trades.GetAllAsync()).GroupBy(t => t.StockId).ToList();
            if (all.Count == 0) return new();
            var closes = await _latest.GetLatestClosesAsync(all.Select(g => g.Key));
            var list = new List<HoldingOverviewRow>();
            foreach (var g in all)
            {
                var policies = await _dividends.GetByStockIdAsync(g.Key);
                var overrides = await _trades.GetOverridesAsync(g.Key);
                var prices = closes.TryGetValue(g.Key, out var c) ? new[] { (c.Date, c.Close) } : Array.Empty<(string, double)>();
                var r = HoldingPnl.Calculate(g, policies, overrides, prices);
                list.Add(new HoldingOverviewRow(g.Key, r.Summary, r.Warnings.Count > 0));
            }
            // 持有中的在前 (依代號)，已全部賣出的在後
            return list.OrderBy(r => r.Summary.Shares > 0 ? 0 : 1).ThenBy(r => r.StockId, StringComparer.Ordinal).ToList();
        }
    }
}
