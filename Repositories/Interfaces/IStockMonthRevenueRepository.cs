using StockDashboard.Models.Entities;

namespace StockDashboard.Repositories.Interfaces
{
    public interface IStockMonthRevenueRepository
    {
        // 寫入 (同股票同年月覆蓋)，回傳寫入筆數
        Task<int> UpsertAsync(IEnumerable<StockMonthRevenueEntity> rows);

        // 單一股票全部月營收 (由舊到新)
        Task<IEnumerable<StockMonthRevenueEntity>> GetByStockIdAsync(string stockId);
    }
}
