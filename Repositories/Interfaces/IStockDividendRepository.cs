using StockDashboard.Models.Entities;

namespace StockDashboard.Repositories.Interfaces
{
    public interface IStockDividendRepository
    {
        // 寫入 (同股票同期間覆蓋)，回傳寫入筆數
        Task<int> UpsertAsync(IEnumerable<StockDividendEntity> rows);

        // 單一股票全部股利 (依期間由舊到新)
        Task<IEnumerable<StockDividendEntity>> GetByStockIdAsync(string stockId);

        // 全部股票的股利 (潛力掃描一次載入用)
        Task<IEnumerable<StockDividendEntity>> GetAllAsync();
    }
}
