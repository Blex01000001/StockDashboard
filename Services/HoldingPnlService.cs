using StockDashboard.Models.Entities;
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

        /// <summary>所有交易過的股票，逐日重建的資產變化 (市值、累積投入、回收現金、股利)</summary>
        Task<HoldingAssetHistory> GetAssetHistoryAsync();

        /// <summary>
        /// 防呆：新增／刪除交易後，持股會不會出現「賣出超過當時持股」(含只賣沒買、減到負數)。
        /// 回傳「比目前多出來」的警告 (空清單 = 可以儲存)；原本就有的問題不擋，才能靠補記漏掉的買進來修正。
        /// </summary>
        Task<List<string>> CheckChangeAsync(string stockId, HoldingTradeEntity? add, long? deleteId);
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
            var trades = HoldingPnl.ApplyFeeDiscount(await _trades.GetByStockIdAsync(stockId), await _trades.GetFeeDiscountAsync());
            if (trades.Count == 0) return new HoldingResult();
            var policies = await _dividends.GetByStockIdAsync(stockId);
            var overrides = await _trades.GetOverridesAsync(stockId);
            var rows = await _prices.GetHistoricalPricesAsync(stockId, trades.Select(t => t.TradeDate).Min(StringComparer.Ordinal)!, "9999-12-31");
            // 損益用原始 (未還原) 收盤價：交易價格是當時實際成交價，股利另外計入
            var prices = rows.Where(r => r.ClosePrice is > 0).Select(r => (r.TradeDate, r.ClosePrice!.Value));
            return HoldingPnl.Calculate(trades, policies, overrides, prices);
        }

        // 檢查持股用：給一筆假股價，避免「查無股價」警告混進結果
        private static readonly (string, double)[] NoPrice = { ("9999-12-31", 1) };

        public async Task<List<string>> CheckChangeAsync(string stockId, HoldingTradeEntity? add, long? deleteId)
        {
            var current = (await _trades.GetByStockIdAsync(stockId)).ToList();
            var next = current.Where(t => t.Id != deleteId).ToList();
            if (add != null)
            {
                // 同一天排在最後 (與 Repository 新增時的 Seq 規則一致)
                int seq = add.Seq > 0 ? add.Seq : current.Where(t => t.TradeDate == add.TradeDate).Select(t => t.Seq).DefaultIfEmpty(0).Max() + 1;
                next.Add(new HoldingTradeEntity
                {
                    Id = long.MaxValue, StockId = stockId, TradeDate = add.TradeDate, Seq = seq, Side = add.Side,
                    Shares = add.Shares, Price = add.Price, Fee = add.Fee, Tax = add.Tax
                });
            }
            var policies = await _dividends.GetByStockIdAsync(stockId);
            // 不帶股價：只檢查持股數 (配股會增加股數，所以股利政策要帶)
            var before = HoldingPnl.Calculate(current, policies, Array.Empty<HoldingDividendOverrideEntity>(), NoPrice).Warnings;
            var after = HoldingPnl.Calculate(next, policies, Array.Empty<HoldingDividendOverrideEntity>(), NoPrice).Warnings;
            return after.Count > before.Count ? after.Except(before).ToList() : new List<string>();
        }

        public async Task<HoldingAssetHistory> GetAssetHistoryAsync()
        {
            double factor = await _trades.GetFeeDiscountAsync();
            var all = HoldingPnl.ApplyFeeDiscount(await _trades.GetAllAsync(), factor).GroupBy(t => t.StockId).ToList();
            var perStock = new Dictionary<string, List<HoldingAssetPoint>>();
            foreach (var g in all)
            {
                var trades = g.ToList();
                var policies = await _dividends.GetByStockIdAsync(g.Key);
                var overrides = await _trades.GetOverridesAsync(g.Key);
                var rows = await _prices.GetHistoricalPricesAsync(g.Key, trades.Select(t => t.TradeDate).Min(StringComparer.Ordinal)!, "9999-12-31");
                var prices = rows.Where(r => r.ClosePrice is > 0).Select(r => (r.TradeDate, r.ClosePrice!.Value));
                perStock[g.Key] = HoldingPnl.Calculate(trades, policies, overrides, prices).Assets;
            }
            return HoldingPnl.AlignAssets(perStock);
        }

        public async Task<List<HoldingOverviewRow>> GetOverviewAsync()
        {
            double factor = await _trades.GetFeeDiscountAsync();
            var all = HoldingPnl.ApplyFeeDiscount(await _trades.GetAllAsync(), factor).GroupBy(t => t.StockId).ToList();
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
