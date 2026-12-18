using StockDashboard.Models.Entities;

namespace StockDashboard.Repositories.Interfaces
{
    /// <summary>持股損益的交易紀錄與股利手動修正 (HoldingTrade、HoldingDividendOverride 表)</summary>
    public interface IHoldingTradeRepository
    {
        // 單一股票全部交易，依日期、同日序號、Id 由舊到新
        Task<IEnumerable<HoldingTradeEntity>> GetByStockIdAsync(string stockId);

        // 全部股票的交易 (持股總覽用)
        Task<IEnumerable<HoldingTradeEntity>> GetAllAsync();

        // 新增，回傳新交易的 Id；Seq 為 0 時自動排在當天最後
        Task<long> AddAsync(HoldingTradeEntity trade);

        // 刪除，回傳是否有刪到
        Task<bool> DeleteAsync(long id);

        /// <summary>券商手續費折數倍率 (0.37 = 3.7 折，預設 0.37)；只影響「自動計算」的手續費</summary>
        Task<double> GetFeeDiscountAsync();
        Task SetFeeDiscountAsync(double factor);

        /// <summary>融資年利率 (0.06 = 6%)，算融資借款利息用；沒設定時 4.5%</summary>
        Task<double> GetMarginRateAsync();
        Task SetMarginRateAsync(double rate);

        /// <summary>融資成數 (0.6 = 6 成)：融資買進的借款 = 成交金額 × 成數，自動計算；沒設定時 6 成</summary>
        Task<double> GetMarginRatioAsync();
        Task SetMarginRatioAsync(double ratio);

        /// <summary>修改一筆交易 (依 Id)；Seq 為 0 時排到該日最後，&gt;0 則沿用</summary>
        Task<bool> UpdateAsync(HoldingTradeEntity trade);

        /// <summary>清空全部交易與全部股利手動修正 (整批重來用)，回傳刪掉的交易筆數</summary>
        Task<int> ClearAllAsync();

        // 股利手動修正
        Task<IEnumerable<HoldingDividendOverrideEntity>> GetOverridesAsync(string stockId);
        Task SetOverrideAsync(HoldingDividendOverrideEntity row);
        Task DeleteOverrideAsync(string stockId, string exDate);
    }
}
