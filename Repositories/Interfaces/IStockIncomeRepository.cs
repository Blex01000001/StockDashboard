using StockDashboard.Models.Entities;

namespace StockDashboard.Repositories.Interfaces
{
    public interface IStockIncomeRepository
    {
        // 寫入 (同股票同年同季覆蓋)，回傳寫入筆數
        Task<int> UpsertAsync(IEnumerable<StockIncomeEntity> rows);

        // 單一股票全部單季損益 (依年、季由舊到新)
        Task<IEnumerable<StockIncomeEntity>> GetByStockIdAsync(string stockId);
    }
}
