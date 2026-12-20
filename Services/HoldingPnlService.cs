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
        /// <param name="benchmarkId">對照組用的 ETF 代號 (預設 0050；可選 006208)</param>
        Task<HoldingAssetHistory> GetAssetHistoryAsync(string benchmarkId = "0050");

        /// <summary>
        /// 防呆：新增／刪除交易後，持股會不會出現「賣出超過當時持股」(含只賣沒買、減到負數)。
        /// 回傳「比目前多出來」的警告 (空清單 = 可以儲存)；原本就有的問題不擋，才能靠補記漏掉的買進來修正。
        /// </summary>
        Task<List<string>> CheckChangeAsync(string stockId, HoldingTradeEntity? add, long? deleteId);

        /// <summary>從 fromDate 起該股票原始收盤價裡偵測到的股票分割 (股數要跟著調整)</summary>
        Task<List<StockSplit>> GetSplitsAsync(string stockId, string fromDate);
    }

    /// <summary>把交易、股利政策、股價載入後交給 <see cref="HoldingPnl"/> 計算。</summary>
    public class HoldingPnlService : IHoldingPnlService
    {
        private readonly IHoldingTradeRepository _trades;
        private readonly IStockDividendRepository _dividends;
        private readonly IStockPriceRepository _prices;
        private readonly ILatestCloseRepository _latest;
        private readonly IStockCorporateActionRepository? _actions;

        /// <summary>對照組用的 ETF</summary>
        public const string BenchmarkStockId = "0050";

        /// <summary>對照組可選的 ETF (0050 元大台灣50、006208 富邦台50)</summary>
        public static readonly string[] BenchmarkChoices = { "0050", "006208" };

        public HoldingPnlService(IHoldingTradeRepository trades, IStockDividendRepository dividends,
            IStockPriceRepository prices, ILatestCloseRepository latest, IStockCorporateActionRepository? actions = null)
        {
            _actions = actions;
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
            var priceList = prices.ToList();
            return HoldingPnl.Calculate(trades, policies, overrides, priceList, await _trades.GetMarginRateAsync(), await _trades.GetMarginRatioAsync(), HoldingPnl.DetectSplits(priceList));
        }

        // 檢查持股用：給一筆假股價，避免「查無股價」警告混進結果
        private static readonly (string, double)[] NoPrice = { ("9999-12-31", 1) };

        // 從第一筆交易日起的原始收盤價找出分割 (股數要跟著調整)
        private async Task<List<StockSplit>> LoadSplitsAsync(string stockId, IEnumerable<string> tradeDates)
        {
            var dates = tradeDates.ToList();
            return dates.Count == 0 ? new() : await GetSplitsAsync(stockId, dates.Min(StringComparer.Ordinal)!);
        }

        public async Task<List<StockSplit>> GetSplitsAsync(string stockId, string fromDate)
        {
            var rows = await _prices.GetHistoricalPricesAsync(stockId, fromDate, "9999-12-31");
            return HoldingPnl.DetectSplits(rows.Where(r => r.ClosePrice is > 0).Select(r => (r.TradeDate, r.ClosePrice!.Value)));
        }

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
                    Shares = add.Shares, Price = add.Price, Fee = add.Fee, Tax = add.Tax, Margin = add.Margin
                });
            }
            var policies = await _dividends.GetByStockIdAsync(stockId);
            var splits = await LoadSplitsAsync(stockId, current.Concat(next).Select(t => t.TradeDate));
            // 不帶股價：只檢查持股數 (配股會增加股數，所以股利政策要帶)
            var before = HoldingPnl.Calculate(current, policies, Array.Empty<HoldingDividendOverrideEntity>(), NoPrice, splits: splits).Warnings;
            var after = HoldingPnl.Calculate(next, policies, Array.Empty<HoldingDividendOverrideEntity>(), NoPrice, splits: splits).Warnings;
            return after.Count > before.Count ? after.Except(before).ToList() : new List<string>();
        }

        public async Task<HoldingAssetHistory> GetAssetHistoryAsync(string benchmarkId = BenchmarkStockId)
        {
            if (!BenchmarkChoices.Contains(benchmarkId)) benchmarkId = BenchmarkStockId;
            double factor = await _trades.GetFeeDiscountAsync();
            var all = HoldingPnl.ApplyFeeDiscount(await _trades.GetAllAsync(), factor).GroupBy(t => t.StockId).ToList();
            double marginRate = await _trades.GetMarginRateAsync(), marginRatio = await _trades.GetMarginRatioAsync();
            var perStock = new Dictionary<string, List<HoldingAssetPoint>>();
            var cashFlows = new List<CashFlow>();
            foreach (var g in all)
            {
                var trades = g.ToList();
                var policies = await _dividends.GetByStockIdAsync(g.Key);
                var overrides = await _trades.GetOverridesAsync(g.Key);
                var rows = await _prices.GetHistoricalPricesAsync(g.Key, trades.Select(t => t.TradeDate).Min(StringComparer.Ordinal)!, "9999-12-31");
                var prices = rows.Where(r => r.ClosePrice is > 0).Select(r => (r.TradeDate, r.ClosePrice!.Value));
                var priceList = prices.ToList();
                var res = HoldingPnl.Calculate(trades, policies, overrides, priceList, marginRate, marginRatio, HoldingPnl.DetectSplits(priceList));
                perStock[g.Key] = res.Assets;
                cashFlows.AddRange(res.CashFlows);
            }
            var history = HoldingPnl.AlignAssets(perStock);
            if (history.Dates.Count == 0 || _actions == null) return history;

            // 對照組 (0050／006208) ：用還原股價 (0050 含 2025 年一拆四)，從第一筆交易日開始
            string start = all.SelectMany(g => g.Select(t => t.TradeDate)).Min(StringComparer.Ordinal)!;
            var etfRows = (await _prices.GetHistoricalPricesAsync(benchmarkId, start, "9999-12-31")).ToList();
            if (etfRows.Count == 0) return history;
            // 還原係數要看完整歷史的除權息，但只套用到起始日之後的價格列
            var adjusted = PriceAdjuster.Apply(etfRows, await _actions.GetByStockIdAsync(benchmarkId));
            var adjPrices = DcaBenchmark.FixUnadjustedSplits(adjusted.Where(r => r.ClosePrice is > 0).Select(r => (r.TradeDate, r.ClosePrice!.Value)));
            // 真實現金流：買進／期初庫存付出的錢、賣出／減資實收的錢 (配股沒有現金流；融資只算自備款與還款後的錢)
            var flows = cashFlows;
            var unit = DcaBenchmark.SimulateUnit(adjPrices, start, history.Dates, factor);
            var mirror = DcaBenchmark.SimulateMirror(adjPrices, flows, history.Dates, factor);
            return history with { Dca = unit, DcaStartDate = start, Mirror = mirror };
        }

        public async Task<List<HoldingOverviewRow>> GetOverviewAsync()
        {
            double factor = await _trades.GetFeeDiscountAsync();
            var all = HoldingPnl.ApplyFeeDiscount(await _trades.GetAllAsync(), factor).GroupBy(t => t.StockId).ToList();
            if (all.Count == 0) return new();
            var closes = await _latest.GetLatestClosesAsync(all.Select(g => g.Key));
            var list = new List<HoldingOverviewRow>();
            double marginRate = await _trades.GetMarginRateAsync(), marginRatio = await _trades.GetMarginRatioAsync();
            foreach (var g in all)
            {
                var policies = await _dividends.GetByStockIdAsync(g.Key);
                var overrides = await _trades.GetOverridesAsync(g.Key);
                var prices = closes.TryGetValue(g.Key, out var c) ? new[] { (c.Date, c.Close) } : Array.Empty<(string, double)>();
                // 總覽只取最新收盤，分割要看完整價格歷史才找得到
                var splits = await LoadSplitsAsync(g.Key, g.Select(t => t.TradeDate));
                var r = HoldingPnl.Calculate(g, policies, overrides, prices, marginRate, marginRatio, splits);
                list.Add(new HoldingOverviewRow(g.Key, r.Summary, r.Warnings.Count > 0));
            }
            // 持有中的在前 (依代號)，已全部賣出的在後
            return list.OrderBy(r => r.Summary.Shares > 0 ? 0 : 1).ThenBy(r => r.StockId, StringComparer.Ordinal).ToList();
        }
    }
}
