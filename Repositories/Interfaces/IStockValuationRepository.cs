using StockDashboard.Models.Entities;

namespace StockDashboard.Repositories.Interfaces
{
    public interface IStockValuationRepository
    {
        // 寫入 (同股票同日覆蓋)，回傳寫入筆數
        Task<int> UpsertAsync(IEnumerable<StockValuationDailyEntity> rows);

        // 單一股票全部每日本益比／殖利率／股價淨值比 (由舊到新)
        Task<IEnumerable<StockValuationDailyEntity>> GetByStockIdAsync(string stockId);
    }
}
